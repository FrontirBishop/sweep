using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security;
using System.Text;
using System.Text.Json;

namespace Sweep;

public abstract class Notify : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class Fmt
{
    public static string Bytes(long b) =>
        b >= 1L << 40 ? $"{b / (double)(1L << 40):0.00} TB" :
        b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} GB" :
        b >= 1L << 20 ? $"{b / (double)(1L << 20):0} MB" :
        b > 0 ? $"{Math.Max(1, b / 1024)} KB" : "0 MB";
}

/// <summary>Ticked items, kept in settings.json next to the exe (falls back to %LOCALAPPDATA%\Sweep).</summary>
public sealed class Settings
{
    public Dictionary<string, bool> Choices { get; set; } = new();
    public bool IsOn(CleanItem i) => Choices.TryGetValue(i.Id, out var v) ? v : i.DefaultOn;

    static string? dataDir;
    public static string DataDir => dataDir ??= PickDataDir();
    static string FilePath => Path.Combine(DataDir, "settings.json");

    static string PickDataDir()
    {
        var d = AppContext.BaseDirectory;
        try { var t = Path.Combine(d, ".write-test"); File.WriteAllText(t, ""); File.Delete(t); return d; }
        catch
        {
            var a = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sweep");
            Directory.CreateDirectory(a);
            return a;
        }
    }

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }
}

public static class Log
{
    public static void Write(string msg)
    {
        try
        {
            var path = Path.Combine(Settings.DataDir, "sweep.log");
            var fi = new FileInfo(path);
            if (fi.Exists && fi.Length > 512 * 1024)
            {
                var keep = File.ReadAllLines(path);
                File.WriteAllLines(path, keep.Skip(keep.Length / 2));
            }
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}\r\n");
        }
        catch { }
    }
}

/// <summary>Optional weekly clean through Task Scheduler. Runs Sweep.exe --auto with no window.</summary>
public static class Schedule
{
    public const string TaskName = "Sweep weekly clean";

    public static bool Exists() => Run($"/Query /TN \"{TaskName}\"").code == 0;

    public static string? Set(bool on)
    {
        if (!on)
        {
            var d = Run($"/Delete /TN \"{TaskName}\" /F");
            return d.code == 0 || !Exists() ? null : "Could not remove the weekly clean: " + d.output.Trim();
        }
        var exe = SecurityElement.Escape(Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Sweep.exe"));
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Sweep: cleans the items ticked in the app, quietly, once a week.</Description></RegistrationInfo>
              <Triggers>
                <CalendarTrigger>
                  <StartBoundary>2026-01-04T12:00:00</StartBoundary>
                  <Enabled>true</Enabled>
                  <ScheduleByWeek><DaysOfWeek><Sunday /></DaysOfWeek><WeeksInterval>1</WeeksInterval></ScheduleByWeek>
                </CalendarTrigger>
              </Triggers>
              <Principals><Principal id="Author"><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <StartWhenAvailable>true</StartWhenAvailable>
                <ExecutionTimeLimit>PT1H</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>"{exe}"</Command><Arguments>--auto</Arguments></Exec></Actions>
            </Task>
            """;
        var tmp = Path.Combine(Path.GetTempPath(), $"sweep-task-{Guid.NewGuid():N}.xml");
        File.WriteAllText(tmp, xml, Encoding.Unicode);
        var r = Run($"/Create /TN \"{TaskName}\" /XML \"{tmp}\" /F");
        try { File.Delete(tmp); } catch { }
        return r.code == 0 ? null : "Could not set up the weekly clean: " + r.output.Trim();
    }

    static (int code, string output) Run(string args)
    {
        var psi = new ProcessStartInfo("schtasks.exe", args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        return (p.ExitCode, o.Result + e.Result);
    }
}

/// <summary>Runs a second copy of Sweep with admin rights for the parts that need it (one UAC prompt).</summary>
public static class Elevated
{
    static Task<int?> RunAsync(string args) => Task.Run(() =>
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        try
        {
            using var p = Process.Start(psi);
            if (p == null) return (int?)null;
            p.WaitForExit();
            return p.ExitCode;
        }
        catch (Win32Exception) { return null; }   // UAC declined
    });

    public static async Task<List<CleanResult>?> CleanAsync(IList<string> ids)
    {
        var outFile = Path.Combine(Path.GetTempPath(), $"sweep-{Guid.NewGuid():N}.json");
        var code = await RunAsync($"--clean {string.Join(',', ids)} \"{outFile}\"");
        if (code == null) return null;
        try { return JsonSerializer.Deserialize<List<CleanResult>>(File.ReadAllText(outFile)); }
        catch { return []; }
        finally { try { File.Delete(outFile); } catch { } }
    }

    public static async Task<List<MoveResult>?> MovesAsync(List<MoveRequest> requests)
    {
        var inFile = Path.Combine(Path.GetTempPath(), $"sweep-moves-{Guid.NewGuid():N}.json");
        var outFile = Path.ChangeExtension(inFile, ".out.json");
        File.WriteAllText(inFile, JsonSerializer.Serialize(requests));
        try
        {
            if (await RunAsync($"--moves \"{inFile}\" \"{outFile}\"") == null) return null;
            return JsonSerializer.Deserialize<List<MoveResult>>(File.ReadAllText(outFile));
        }
        catch { return []; }
        finally { try { File.Delete(inFile); File.Delete(outFile); } catch { } }
    }

    public static async Task<bool> TaskAsync(StartupEntry e, bool on) =>
        await RunAsync($"--task {Convert.ToBase64String(Encoding.UTF8.GetBytes(e.ValueName))} {(on ? 1 : 0)}") == 0;

    public static async Task<bool> StartupAsync(StartupEntry e, bool on)
    {
        var name = Convert.ToBase64String(Encoding.UTF8.GetBytes(e.ValueName));
        return await RunAsync($"--startup {(e.Machine ? 1 : 0)} {e.Kind} {name} {(on ? 1 : 0)}") == 0;
    }
}

/// <summary>Command-line modes. None of them opens a window.</summary>
public static class Headless
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, IntPtr inBuf, uint inSize, IntPtr outBuf, uint outSize, out uint returned, IntPtr overlapped);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string newLink, string existing, IntPtr sa);

    public static int Auto()
    {
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        var s = Settings.Load();
        var items = Catalog.Build().Where(i => i.Present && s.IsOn(i) && (!i.NeedsAdmin || Engine.IsAdmin)).ToList();
        var results = items.Select(Engine.SafeClean).ToList();
        Log.Write($"Weekly clean: freed {Fmt.Bytes(results.Sum(r => r.Freed))}. " +
                  string.Join("; ", results.Select(r => $"{r.Id} {(r.Skipped ? "skipped (" + r.Note + ")" : Fmt.Bytes(r.Freed))}")));
        return 0;
    }

    public static int Clean(string ids, string outFile, bool closeApps)
    {
        var set = ids.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var items = Catalog.Build().Where(i => set.Contains(i.Id)).ToList();
        var results = closeApps ? AppCloser.CloseCleanReopen(items) : items.Select(Engine.SafeClean).ToList();
        File.WriteAllText(outFile, JsonSerializer.Serialize(results));
        Log.Write((Engine.IsAdmin ? "Admin clean: " : "Clean (command line): ") + string.Join("; ", results.Select(r => $"{r.Id} {(r.Skipped ? "skipped (" + r.Note + ")" : Fmt.Bytes(r.Freed))}")));
        return 0;
    }

    /// <summary>Creates (or refreshes) the Start menu shortcut for this exe.</summary>
    public static int AddToStart()
    {
        var lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Sweep.lnk");
        var exe = Environment.ProcessPath!;
        dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        dynamic sc = sh.CreateShortcut(lnk);
        sc.TargetPath = exe;
        sc.WorkingDirectory = Path.GetDirectoryName(exe);
        sc.IconLocation = exe + ",0";
        sc.Description = "Clean junk, manage startup programs, update apps";
        sc.Save();
        System.Runtime.InteropServices.Marshal.FinalReleaseComObject(sc);
        System.Runtime.InteropServices.Marshal.FinalReleaseComObject(sh);
        Log.Write("Start menu shortcut written: " + lnk);
        return 0;
    }

    /// <summary>Runs a batch of folder moves from a JSON file (the Storage tab's admin helper, also usable from scripts).</summary>
    public static int Moves(string inFile, string outFile)
    {
        var requests = JsonSerializer.Deserialize<List<MoveRequest>>(File.ReadAllText(inFile)) ?? [];
        var results = Mover.Run(requests);
        File.WriteAllText(outFile, JsonSerializer.Serialize(results));
        return results.All(r => r.Ok) ? 0 : 1;
    }

    /// <summary>Checks shortcuts, applies sure fixes, and writes what is still broken (with suggestions) to a JSON file.</summary>
    public static int FixShortcuts(string outFile)
    {
        var found = Shortcuts.FindBroken();
        int fixedCount = Shortcuts.Repair(found);
        var left = fixedCount > 0 ? Shortcuts.FindBroken() : found;
        Shortcuts.Suggest(left);
        File.WriteAllText(outFile, JsonSerializer.Serialize(new { Fixed = fixedCount, Broken = left.Select(b => new { b.Lnk, b.Target, b.Fix, b.Suggestion }) }));
        return 0;
    }

    public static int ToggleTask(string[] a)
    {
        StartupManager.SetTask(Encoding.UTF8.GetString(Convert.FromBase64String(a[1])), a[2] == "1");
        return 0;
    }

    public static int Startup(string[] a)
    {
        bool machine = a[1] == "1";
        string kind = a[2] is "Run" or "Run32" or "StartupFolder" ? a[2] : throw new ArgumentException("bad kind");
        string name = Encoding.UTF8.GetString(Convert.FromBase64String(a[3]));
        StartupManager.Set(machine, kind, name, a[4] == "1");
        return 0;
    }

    /// <summary>Checks the cleaner's safety rules on a throwaway folder. Writes selftest.txt there.</summary>
    public static int SelfTest(string dir)
    {
        dir = Path.GetFullPath(dir);
        if (!Path.GetFileName(dir.TrimEnd('\\')).EndsWith("sweep-selftest", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Self-test folder name must end with 'sweep-selftest'.");
        if (Directory.Exists(dir))
        {
            var oldLink = Path.Combine(dir, "root", "link");
            if (Directory.Exists(oldLink)) Directory.Delete(oldLink);   // removes the junction only
            foreach (var p in Process.GetProcessesByName("SweepDummy")) using (p) try { p.Kill(); p.WaitForExit(5000); } catch { }
            Directory.Delete(dir, true);
        }
        var sb = new StringBuilder();
        bool ok = true;
        void Check(string what, bool cond) { sb.AppendLine($"{(cond ? "PASS" : "FAIL")}  {what}"); ok &= cond; }

        var root = Path.Combine(dir, "root"); var outside = Path.Combine(dir, "outside");
        var sub = Path.Combine(root, "sub"); var emptyOld = Path.Combine(root, "emptyold"); var emptyNew = Path.Combine(root, "emptynew");
        foreach (var d in new[] { sub, emptyOld, emptyNew, outside }) Directory.CreateDirectory(d);
        var old = DateTime.Now.AddDays(-3);
        void Make(string p, int size, bool aged)
        {
            File.WriteAllBytes(p, new byte[size]);
            if (aged) { File.SetCreationTime(p, old); File.SetLastWriteTime(p, old); }
        }
        string oldTxt = Path.Combine(root, "old.txt"), newTxt = Path.Combine(root, "new.txt"), oldRo = Path.Combine(sub, "old-readonly.bin");
        string locked = Path.Combine(root, "locked.txt"), keep = Path.Combine(outside, "keep.txt");
        Make(oldTxt, 1000, true); Make(newTxt, 2000, false); Make(oldRo, 3000, true); Make(locked, 500, true); Make(keep, 4000, true);
        File.SetAttributes(oldRo, FileAttributes.ReadOnly);
        Directory.SetCreationTime(emptyOld, old); Directory.SetLastWriteTime(emptyOld, old);
        Directory.SetCreationTime(sub, old);

        var link = Path.Combine(root, "link");
        using (var mk = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!)
            mk.WaitForExit();
        Check("junction to an outside folder created", Directory.Exists(link) && new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint));

        var item = new CleanItem { Id = "selftest", Group = "t", Name = "t", Description = "t", Targets = [new(root, 1)] };
        CleanResult res;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var scan = Engine.Scan(item);
            Check($"scan counts only old files and skips the junction (got {scan.Bytes} bytes in {scan.Files} files, want 4500 in 3)", scan.Bytes == 4500 && scan.Files == 3);
            res = Engine.Clean(item);
        }
        Check("old file deleted", !File.Exists(oldTxt));
        Check("new file kept", File.Exists(newTxt));
        Check("old read-only file deleted", !File.Exists(oldRo));
        Check($"file in use left alone and counted (failed={res.Failed})", res.Failed == 1 && File.Exists(locked));
        Check($"freed bytes counted (got {res.Freed}, want 4000)", res.Freed == 4000);
        Check("file behind the junction kept", File.Exists(keep));
        Check("junction itself kept", Directory.Exists(link));
        Check("old empty folder removed", !Directory.Exists(emptyOld));
        Check("emptied old subfolder removed", !Directory.Exists(sub));
        Check("new empty folder kept", Directory.Exists(emptyNew));
        Check("root folder kept", Directory.Exists(root));

        var blocked = new CleanItem { Id = "selftest2", Group = "t", Name = "t", Description = "t", CloseFirst = ["explorer"], CloseFirstLabel = "Explorer", Targets = [new(root)] };
        var br = Engine.Clean(blocked);
        Check($"open app blocks its clean ({br.Note})", br.Skipped && File.Exists(newTxt));

        // A 64 MB sparse file with 4 KB of real data must count as ~4 KB, not 64 MB.
        var sparseDir = Path.Combine(dir, "sparse"); Directory.CreateDirectory(sparseDir);
        using (var fs = new FileStream(Path.Combine(sparseDir, "big.bin"), FileMode.Create, FileAccess.ReadWrite))
        {
            DeviceIoControl(fs.SafeFileHandle, 0x900C4 /* FSCTL_SET_SPARSE */, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
            fs.SetLength(64L << 20);
            fs.Write(new byte[4096]);
            fs.Flush(true);   // make NTFS allocate the written range before measuring
        }
        var sparse = Engine.Scan(new CleanItem { Id = "selftest3", Group = "t", Name = "t", Description = "t", Targets = [new(sparseDir)] });
        Check($"sparse 64 MB file counted by real disk use (got {Fmt.Bytes(sparse.Bytes)})", sparse.Bytes > 0 && sparse.Bytes < 1 << 20);

        // A file that is also hard-linked elsewhere frees nothing when deleted (uv cache case).
        var linkDir = Path.Combine(dir, "links"); Directory.CreateDirectory(linkDir);
        var linked = Path.Combine(linkDir, "shared.bin"); var single = Path.Combine(linkDir, "single.bin");
        File.WriteAllBytes(linked, new byte[200_000]); File.WriteAllBytes(single, new byte[50_000]);
        CreateHardLinkW(Path.Combine(outside, "shared-link.bin"), linked, IntPtr.Zero);
        var links = Engine.Scan(new CleanItem { Id = "selftest4", Group = "t", Name = "t", Description = "t", Targets = [new(linkDir, CheckLinks: true)] });
        Check($"hard-linked file counted as 0, single file counted (got {links.Bytes}, want 50000)", links.Bytes == 50_000);

        // Close and clean: close a real windowed app (a renamed copy of Sweep showing its window off screen), clean, reopen it.
        var dummy = Path.Combine(dir, "SweepDummy.exe");
        File.Copy(Environment.ProcessPath!, dummy, true);
        using (Process.Start(new ProcessStartInfo(dummy, $"--snapshot \"{Path.Combine(dir, "dummy-snap")}\"") { UseShellExecute = false })) { }
        bool windowUp = false;
        for (int i = 0; i < 80 && !windowUp; i++) { Thread.Sleep(250); windowUp = AppCloser.HasVisibleWindow("SweepDummy"); }
        var cacheDir = Path.Combine(dir, "dummy-cache"); Directory.CreateDirectory(cacheDir);
        File.WriteAllBytes(Path.Combine(cacheDir, "cached.bin"), new byte[10_000]);
        var marker = Path.Combine(dir, "reopened.json");
        var app = new CleanItem
        {
            Id = "selftest5", Group = "t", Name = "t", Description = "t", Targets = [new(cacheDir)],
            CloseFirst = ["SweepDummy"], CloseFirstLabel = "Dummy", Close = CloseStyle.Windows,
            ReopenWith = new(dummy, $"--clean none \"{marker}\""),
        };
        var cr = AppCloser.CloseCleanReopen([app]).Single();
        Thread.Sleep(3000);
        Check($"windowed app closed, its cache cleaned, app opened again (window seen={windowUp}, freed={cr.Freed}, note='{cr.Note}')",
              windowUp && cr.Freed == 10_000 && File.Exists(marker) && !AppCloser.HasVisibleWindow("SweepDummy"));

        sb.AppendLine(ok ? "ALL PASSED" : "SOME FAILED");
        File.WriteAllText(Path.Combine(dir, "selftest.txt"), sb.ToString());
        return ok ? 0 : 1;
    }
}
