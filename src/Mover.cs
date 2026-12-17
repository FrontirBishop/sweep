using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace Sweep;

public enum MoveKind { Game, AppData, Folder, App, UserFolder }

/// <summary>A folder that can live on another drive without breaking anything.</summary>
public sealed class MoveCandidate : Notify
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required MoveKind Kind { get; init; }
    public long Size { get; init; }
    public Guid? KnownFolder { get; init; }        // Documents, Downloads...: moved the Windows way
    public bool NeedsAdmin { get; init; }
    string? blocked;                                 // why it cannot be moved right now
    public string? Blocked { get => blocked; set { if (Set(ref blocked, value)) { Raise(nameof(BlockedVisibility)); Raise(nameof(ButtonEnabled)); } } }
    public System.Windows.Visibility BlockedVisibility => string.IsNullOrEmpty(blocked) ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
    public System.Windows.Visibility StatusVisibility => string.IsNullOrEmpty(status) ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
    public MoveRecord? Moved { get; init; }         // set when this row shows an earlier move

    public string KindText => Kind switch
    {
        MoveKind.Game => "Game", MoveKind.AppData => "App data", MoveKind.Folder => "Folder",
        MoveKind.App => "Program", _ => "Your folder",
    };
    public string SizeText => Fmt.Bytes(Moved?.Bytes ?? Size);
    string? status; public string? Status { get => status; set { if (Set(ref status, value)) Raise(nameof(StatusVisibility)); } }
    bool busy; public bool Busy { get => busy; set { if (Set(ref busy, value)) Raise(nameof(ButtonEnabled)); } }
    public bool ButtonEnabled => !busy && (Moved != null || Blocked == null);
    public string ButtonText => Moved != null ? "Move back" : "Move";
    public string Detail => Moved != null ? $"Now on {Moved.To}" : Path;
}

public sealed class MoveRecord
{
    public string Name { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string? KnownFolder { get; set; }
    public long Bytes { get; set; }
    public DateTime When { get; set; }
    public List<string> Shortcuts { get; set; } = [];
}

public sealed class MoveRequest
{
    public string Path { get; set; } = "";
    public string DestRoot { get; set; } = "";
    public string? KnownFolder { get; set; }
    public string Name { get; set; } = "";
    public bool Back { get; set; }
}

public sealed class MoveResult
{
    public string Path { get; set; } = "";
    public bool Ok { get; set; }
    public long Bytes { get; set; }
    public int Shortcuts { get; set; }
    public string Message { get; set; } = "";
}

/// <summary>Moves folders to another drive and leaves a link (junction) behind, so programs, shortcuts and settings keep working.</summary>
public static class Mover
{
    // ---- history ----------------------------------------------------------------------------

    static string HistoryPath => System.IO.Path.Combine(Settings.DataDir, "moves.json");
    static readonly object historyLock = new();

    public static List<MoveRecord> History()
    {
        lock (historyLock)
            try { return JsonSerializer.Deserialize<List<MoveRecord>>(File.ReadAllText(HistoryPath)) ?? []; }
            catch { return []; }
    }

    static void SaveHistory(Func<List<MoveRecord>, List<MoveRecord>> change)
    {
        lock (historyLock)
        {
            var list = change(History());
            File.WriteAllText(HistoryPath, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    // ---- finding what can move -----------------------------------------------------------------

    public static readonly (string Name, Guid Id)[] UserFolders =
    [
        ("Desktop", new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641")), ("Documents", new("FDD39AD0-238F-46AF-ADB4-6C85480369C7")),
        ("Downloads", new("374DE290-123F-4565-9164-39C4925E467B")), ("Music", new("4BD8D571-6D19-48D3-BE97-422220080E43")),
        ("Pictures", new("33E28130-4E1E-4676-835A-98395C3BC3BB")), ("Videos", new("18989B1D-99B5-455B-841C-AB7C74E4DDFC")),
    ];

    const long MinSize = 1L << 30;   // 1 GB: smaller folders are not worth a move

    static readonly string[] SkipProgramFiles = ["Windows", "Microsoft", "Common Files", "dotnet", "Reference Assemblies", "MSBuild", "Internet Explorer",
        "ModifiableWindowsApps", "WindowsApps", "PowerShell", "Uninstall Information", "Package Cache", "Steam", "Epic Games", "Windows Kits", "IIS"];
    static readonly string[] SkipLocal = ["Microsoft", "Packages", "Temp", "Comms", "ConnectedDevicesPlatform", "CrashDumps", "D3DSCache", "Programs",
        "Claude", "Claude-Data", "AnthropicClaude", "Docker", "lxss", "wsl", "Package Cache", "VirtualStore", "PlaceholderTileLogoFolder", "Publishers"];
    static readonly string[] SkipRoaming = ["Microsoft", "Claude"];
    static readonly string[] SkipProgramData = ["Microsoft", "Package Cache", "Packages", "regid", "ssh", "USOPrivate", "USOShared", "Windows", "Docker", "NVIDIA"];
    static readonly string[] SkipRoot = ["Windows", "Program Files", "Program Files (x86)", "ProgramData", "Users", "Recovery", "System Volume Information",
        "PerfLogs", "Boot", "Config.Msi", "OneDriveTemp", "XboxGames", "inetpub", "Intel", "AMD", "NVIDIA", "Documents and Settings", "$"];
    static readonly string[] SkipProfile = ["AppData", "OneDrive", ".claude", "Desktop", "Documents", "Downloads", "Music", "Pictures", "Videos",
        "Contacts", "Favorites", "Links", "Saved Games", "Searches", "3D Objects"];

    static bool Skip(string name, string[] list) => list.Any(s => name.StartsWith(s, StringComparison.OrdinalIgnoreCase));

    /// <summary>Lists folders on the source drive that can move. Sizes come from a finished Space scan of that drive.</summary>
    public static List<MoveCandidate> Discover(SpaceScan scan)
    {
        string root = scan.Root.Name;                       // e.g. C:\
        var found = new List<MoveCandidate>();
        void Add(string path, string name, MoveKind kind, long min = MinSize, Guid? known = null)
        {
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return;
            var node = Find(scan.Root, path);
            if (node == null || node.Size < min) return;
            if (found.Any(c => c.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) return;
            found.Add(new MoveCandidate { Name = name, Path = path, Kind = kind, Size = node.Size, KnownFolder = known, NeedsAdmin = !UnderProfile(path) });
        }

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string oneDrive = Environment.GetEnvironmentVariable("OneDrive") ?? "\0";

        // Your folders, moved the way Windows' own "Location" tab does it.
        foreach (var (name, id) in UserFolders)
        {
            var p = KnownFolderPath(id);
            if (p != null && !p.StartsWith(oneDrive, StringComparison.OrdinalIgnoreCase)) Add(p, name, MoveKind.UserFolder, 100L << 20, id);
        }

        // Games: Steam, Epic, Ubisoft libraries on this drive, one game at a time.
        foreach (var g in Games()) Add(g.Path, g.Name, MoveKind.Game);

        // Programs.
        foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
            foreach (var d in SafeDirs(pf).Where(d => !Skip(System.IO.Path.GetFileName(d), SkipProgramFiles)))
                Add(d, System.IO.Path.GetFileName(d), MoveKind.App);
        foreach (var d in SafeDirs(System.IO.Path.Combine(local, "Programs"))) Add(d, System.IO.Path.GetFileName(d), MoveKind.App);

        // App data and caches.
        foreach (var d in SafeDirs(local).Where(d => !Skip(System.IO.Path.GetFileName(d), SkipLocal))) Add(d, System.IO.Path.GetFileName(d), MoveKind.AppData);
        foreach (var d in SafeDirs(roaming).Where(d => !Skip(System.IO.Path.GetFileName(d), SkipRoaming))) Add(d, System.IO.Path.GetFileName(d), MoveKind.AppData);
        foreach (var d in SafeDirs(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)).Where(d => !Skip(System.IO.Path.GetFileName(d), SkipProgramData)))
            Add(d, System.IO.Path.GetFileName(d), MoveKind.AppData);

        // Other folders in your profile and at the top of the drive.
        foreach (var d in SafeDirs(profile).Where(d => !Skip(System.IO.Path.GetFileName(d), SkipProfile))) Add(d, System.IO.Path.GetFileName(d), MoveKind.Folder);
        foreach (var d in SafeDirs(root).Where(d => !Skip(System.IO.Path.GetFileName(d), SkipRoot))) Add(d, System.IO.Path.GetFileName(d), MoveKind.Folder);

        // Never offer a folder that contains another offered folder (the inner one is the better move).
        found.RemoveAll(a => found.Any(b => b != a && b.Path.StartsWith(a.Path + "\\", StringComparison.OrdinalIgnoreCase)));

        // Game libraries found as plain folders ("Epic Games", "Riot Games", "GOG Games") are games.
        for (int i = 0; i < found.Count; i++)
            if (found[i].Kind == MoveKind.Folder && found[i].Name.Contains("game", StringComparison.OrdinalIgnoreCase))
                found[i] = new MoveCandidate { Name = found[i].Name, Path = found[i].Path, Kind = MoveKind.Game, Size = found[i].Size, NeedsAdmin = found[i].NeedsAdmin };

        // Graphics drivers keep their shader caches open in every program that draws, Windows' own shell included.
        string[] alwaysOpen = [System.IO.Path.Combine(local, "NVIDIA"), System.IO.Path.Combine(local, "AMD"), System.IO.Path.Combine(local, "Intel"),
                               System.IO.Path.Combine(local, "D3DSCache"), System.IO.Path.Combine(profile, @"AppData\LocalLow\NVIDIA")];
        foreach (var c in found.Where(c => alwaysOpen.Any(p => p.Equals(c.Path, StringComparison.OrdinalIgnoreCase))))
            c.Blocked = "Graphics shader cache: Windows and every program that draws keep it open, so it cannot move while you are signed in. Clean old entries on the Clean tab instead.";

        // Folders that hold a Windows service or driver stay put; folders with a running program wait for it to close.
        var services = ServicePaths();
        var running = RunningExes();
        foreach (var c in found)
        {
            string prefix = c.Path.TrimEnd('\\') + "\\";
            if (services.FirstOrDefault(s => s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) is { } svc)
                c.Blocked = $"Holds a Windows service or driver ({System.IO.Path.GetFileName(svc)}), so it stays where it is.";
            else if (running.FirstOrDefault(r => r.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) is { } exe)
                c.Blocked = $"{System.IO.Path.GetFileNameWithoutExtension(exe)} is running from it. Close it, then check again.";
        }
        return found.OrderByDescending(c => c.Size).ToList();
    }

    public static DirNode? Find(DirNode root, string path)
    {
        var rest = path[root.Name.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var n = root;
        foreach (var part in rest)
        {
            n = n.Dirs.FirstOrDefault(d => d.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (n == null) return null;
        }
        return n;
    }

    static bool UnderProfile(string path) =>
        path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\", StringComparison.OrdinalIgnoreCase);

    static List<string> SafeDirs(string dir)
    {
        try { return new DirectoryInfo(dir).EnumerateDirectories().Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0).Select(d => d.FullName).ToList(); }
        catch { return []; }
    }

    static List<(string Name, string Path)> Games()
    {
        var list = new List<(string, string)>();
        try
        {
            // Steam: each game in the main library.
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (k?.GetValue("SteamPath") is string sp)
                foreach (var d in SafeDirs(System.IO.Path.Combine(System.IO.Path.GetFullPath(sp), @"steamapps\common")))
                    list.Add((System.IO.Path.GetFileName(d), d));
        }
        catch { }
        try
        {
            // Epic: install manifests.
            var manifests = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
            foreach (var f in Directory.GetFiles(manifests, "*.item"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(f));
                    var name = doc.RootElement.GetProperty("DisplayName").GetString();
                    var loc = doc.RootElement.GetProperty("InstallLocation").GetString();
                    if (name != null && loc != null) list.Add((name, System.IO.Path.GetFullPath(loc).TrimEnd('\\')));
                }
                catch { }
            }
        }
        catch { }
        try
        {
            // Ubisoft Connect.
            using var u = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs");
            foreach (var id in u?.GetSubKeyNames() ?? [])
            {
                using var g = u!.OpenSubKey(id);
                if (g?.GetValue("InstallDir") is string dir && dir.Length > 3)
                {
                    var full = System.IO.Path.GetFullPath(dir.Replace('/', '\\')).TrimEnd('\\');
                    list.Add((System.IO.Path.GetFileName(full), full));
                }
            }
        }
        catch { }
        return list;
    }

    /// <summary>Every service and driver binary path, from the registry.</summary>
    static List<string> ServicePaths()
    {
        var list = new List<string>();
        using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        foreach (var name in services?.GetSubKeyNames() ?? [])
        {
            try
            {
                using var s = services!.OpenSubKey(name);
                if (s?.GetValue("ImagePath") is not string img) continue;
                img = Environment.ExpandEnvironmentVariables(img.Trim());
                if (img.StartsWith(@"\??\")) img = img[4..];
                if (img.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) img = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + img[11..];
                if (img.StartsWith('"')) { int e = img.IndexOf('"', 1); img = e > 0 ? img[1..e] : img.Trim('"'); }
                else { int i = img.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); if (i > 0) img = img[..(i + 4)]; }
                list.Add(img);
            }
            catch { }
        }
        return list;
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, char[] name, ref uint size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    /// <summary>Paths of running programs, including ones started as admin.</summary>
    public static List<string> RunningExes()
    {
        var list = new List<string>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                var h = OpenProcess(0x1000 /* query limited information */, false, p.Id);
                if (h == IntPtr.Zero) continue;
                try
                {
                    var buf = new char[1024]; uint size = (uint)buf.Length;
                    if (QueryFullProcessImageNameW(h, 0, buf, ref size)) list.Add(new string(buf, 0, (int)size));
                }
                finally { CloseHandle(h); }
            }
        }
        return list;
    }

    // ---- moving -----------------------------------------------------------------------------

    public static string DestinationFor(string path, string destRoot) =>
        System.IO.Path.Combine(destRoot, $"Moved from {char.ToUpperInvariant(path[0])}", path[3..]);

    /// <summary>Runs a batch of moves (or moves back) in this process. Used directly, and by the admin helper.</summary>
    public static List<MoveResult> Run(IEnumerable<MoveRequest> requests, Action<string>? progress = null)
    {
        var results = new List<MoveResult>();
        foreach (var r in requests)
        {
            try { results.Add(r.Back ? MoveBack(r.Path, progress) : MoveOut(r, progress)); }
            catch (Exception ex) { results.Add(new MoveResult { Path = r.Path, Message = ex.Message }); }
        }
        return results;
    }

    static MoveResult MoveOut(MoveRequest r, Action<string>? progress)
    {
        string src = System.IO.Path.GetFullPath(r.Path).TrimEnd('\\');
        string dst = DestinationFor(src, r.DestRoot);
        string tmp = src + ".sweep-moving";
        var res = new MoveResult { Path = src };
        Guid? known = r.KnownFolder != null ? Guid.Parse(r.KnownFolder) : null;

        var info = new DirectoryInfo(src);
        if (!info.Exists) throw new InvalidOperationException("The folder is no longer there.");
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("It has already been moved.");
        if (Directory.Exists(tmp)) throw new InvalidOperationException($"An earlier move did not finish: {tmp} still exists.");
        if (Directory.Exists(dst) && Directory.EnumerateFileSystemEntries(dst).Any()) throw new InvalidOperationException($"{dst} already exists and is not empty.");
        if (RunningExes().FirstOrDefault(e => e.StartsWith(src + "\\", StringComparison.OrdinalIgnoreCase)) is { } exe)
            throw new InvalidOperationException($"{System.IO.Path.GetFileNameWithoutExtension(exe)} is running from this folder. Close it first.");
        var (files, bytes) = Measure(src);
        long free = new DriveInfo(r.DestRoot).AvailableFreeSpace;
        if (free < bytes + (2L << 30)) throw new InvalidOperationException($"{r.DestRoot} has {Fmt.Bytes(free)} free; this needs {Fmt.Bytes(bytes)} plus room to spare.");

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dst)!);
        bool knownSwitched = false, renamed = false, linked = false;
        try
        {
            if (known != null)
            {
                // Copy first, point Windows at the new place, then take the old folder out of use.
                progress?.Invoke($"Copying {r.Name}…");
                Copy(src, dst);
                SetKnownFolder(known.Value, dst); knownSwitched = true;
                RenameWithRetry(src, tmp); renamed = true;
                Copy(tmp, dst);   // anything that changed meanwhile
            }
            else
            {
                progress?.Invoke($"Checking nothing is using {r.Name}…");
                RenameWithRetry(src, tmp); renamed = true;   // fails while a program has files open in it
                progress?.Invoke($"Copying {r.Name} ({Fmt.Bytes(bytes)})…");
                Copy(tmp, dst);
            }
            var (dFiles, dBytes) = Measure(dst);
            if (dFiles < files || dBytes < bytes) throw new InvalidOperationException($"The copy on {r.DestRoot} came out short ({dFiles:N0} of {files:N0} files), so nothing was changed.");
            CreateJunction(src, dst); linked = true;
        }
        catch
        {
            if (linked) try { Directory.Delete(src); } catch { }
            if (renamed) try { Directory.Move(tmp, src); } catch { }
            if (knownSwitched) try { SetKnownFolder(known!.Value, src); } catch { }
            try { if (Directory.Exists(dst)) DeleteTree(dst); } catch { }
            throw;
        }

        progress?.Invoke($"Removing the old copy of {r.Name}…");
        string? leftover = null;
        try { DeleteTree(tmp); } catch { leftover = tmp; }
        var changed = Shortcuts.Redirect(src, dst);
        SaveHistory(h => { h.RemoveAll(x => x.From.Equals(src, StringComparison.OrdinalIgnoreCase)); h.Add(new MoveRecord { Name = r.Name, From = src, To = dst, KnownFolder = r.KnownFolder, Bytes = bytes, When = DateTime.Now, Shortcuts = changed }); return h; });
        Log.Write($"Moved {src} -> {dst} ({Fmt.Bytes(bytes)}, {changed.Count} shortcuts updated){(leftover != null ? ", old copy left at " + leftover : "")}");
        res.Ok = true; res.Bytes = bytes; res.Shortcuts = changed.Count;
        res.Message = $"Moved {Fmt.Bytes(bytes)} to {r.DestRoot.TrimEnd('\\')}." + (changed.Count > 0 ? $" {changed.Count} shortcut(s) updated." : "") +
                      (leftover != null ? $" Some old files could not be removed from {leftover}." : "");
        return res;
    }

    static MoveResult MoveBack(string path, Action<string>? progress)
    {
        var rec = History().FirstOrDefault(h => h.From.Equals(path, StringComparison.OrdinalIgnoreCase))
                  ?? throw new InvalidOperationException("Sweep has no record of moving this folder.");
        string src = rec.From, dst = rec.To, tmp = dst + ".sweep-moving";
        var res = new MoveResult { Path = src };
        if (!Directory.Exists(dst)) throw new InvalidOperationException($"{dst} is missing.");
        if (RunningExes().FirstOrDefault(e => e.StartsWith(dst + "\\", StringComparison.OrdinalIgnoreCase) || e.StartsWith(src + "\\", StringComparison.OrdinalIgnoreCase)) is { } exe)
            throw new InvalidOperationException($"{System.IO.Path.GetFileNameWithoutExtension(exe)} is running from this folder. Close it first.");
        var (files, bytes) = Measure(dst);
        string srcRoot = System.IO.Path.GetPathRoot(src)!;
        long free = new DriveInfo(srcRoot).AvailableFreeSpace;
        if (free < bytes + (2L << 30)) throw new InvalidOperationException($"{srcRoot} has {Fmt.Bytes(free)} free; moving back needs {Fmt.Bytes(bytes)} plus room to spare.");
        Guid? known = rec.KnownFolder != null ? Guid.Parse(rec.KnownFolder) : null;

        progress?.Invoke($"Checking nothing is using {rec.Name}…");
        RenameWithRetry(dst, tmp);
        bool linkRemoved = false, knownSwitched = false;
        try
        {
            if (IsJunction(src)) { Directory.Delete(src); linkRemoved = true; }
            progress?.Invoke($"Copying {rec.Name} back ({Fmt.Bytes(bytes)})…");
            Copy(tmp, src);
            var (sFiles, sBytes) = Measure(src);
            if (sFiles < files || sBytes < bytes) throw new InvalidOperationException("The copy came out short, so nothing was changed.");
            if (known != null) { SetKnownFolder(known.Value, src); knownSwitched = true; }
        }
        catch
        {
            try { if (Directory.Exists(src) && !IsJunction(src)) DeleteTree(src); } catch { }
            try { Directory.Move(tmp, dst); } catch { }
            if (linkRemoved) try { CreateJunction(src, dst); } catch { }
            if (knownSwitched) try { SetKnownFolder(known!.Value, dst); } catch { }
            throw;
        }
        string? leftover = null;
        try { DeleteTree(tmp); } catch { leftover = tmp; }
        // Tidy the now-empty "Moved from C\..." parents on the other drive.
        for (var p = System.IO.Path.GetDirectoryName(dst); p != null && System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(p) ?? "") != ""; p = System.IO.Path.GetDirectoryName(p))
        {
            try { if (Directory.EnumerateFileSystemEntries(p).Any()) break; Directory.Delete(p); } catch { break; }
        }
        int changed = Shortcuts.Redirect(dst, src).Count;
        SaveHistory(h => { h.RemoveAll(x => x.From.Equals(src, StringComparison.OrdinalIgnoreCase)); return h; });
        Log.Write($"Moved back {dst} -> {src} ({Fmt.Bytes(bytes)}, {changed} shortcuts updated)");
        res.Ok = true; res.Bytes = bytes; res.Shortcuts = changed;
        res.Message = $"Moved back to {srcRoot.TrimEnd('\\')}." + (leftover != null ? $" Some files could not be removed from {leftover}." : "");
        return res;
    }

    static void RenameWithRetry(string from, string to)
    {
        for (int i = 0; ; i++)
        {
            try { Directory.Move(from, to); return; }
            catch (IOException) when (i < 5) { Thread.Sleep(1000); }
            catch (IOException) { throw new InvalidOperationException("A program is using files in this folder. Close programs that use it, then try again."); }
            catch (UnauthorizedAccessException) { throw new InvalidOperationException("Windows would not let Sweep take this folder out of use (a program has it open, or it needs admin rights)."); }
        }
    }

    /// <summary>robocopy: keeps timestamps and attributes, copies links as links, retries briefly. No window.</summary>
    static void Copy(string from, string to)
    {
        string copy = Engine.IsAdmin ? "DATS" : "DAT";
        var (code, output) = Hidden.Run(System.IO.Path.Combine(Environment.SystemDirectory, "robocopy.exe"),
            $"\"{from}\" \"{to}\" /E /COPY:{copy} /DCOPY:DAT /SJ /SL /R:1 /W:1 /MT:16 /NP /NFL /NDL /NJH", 6 * 3600);
        if (code < 0 || code >= 8)
        {
            var err = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Contains("ERROR", StringComparison.OrdinalIgnoreCase)) ?? $"robocopy code {code}";
            throw new InvalidOperationException("Copying failed: " + err);
        }
    }

    static readonly EnumerationOptions All = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    public static (int files, long bytes) Measure(string dir)
    {
        int n = 0; long b = 0;
        foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", All)) { n++; b += f.Length; }
        return (n, b);
    }

    public static bool IsJunction(string path)
    {
        try { return (new DirectoryInfo(path).Attributes & FileAttributes.ReparsePoint) != 0; } catch { return false; }
    }

    static void CreateJunction(string link, string target)
    {
        var (code, output) = Hidden.Run("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"", 60);
        if (code != 0 || !IsJunction(link)) throw new InvalidOperationException("Could not create the link in the old place: " + output.Trim());
    }

    static void DeleteTree(string dir)
    {
        foreach (var d in new DirectoryInfo(dir).EnumerateDirectories("*", All).Concat([new DirectoryInfo(dir)]))
        {
            // Links inside are removed as links; their targets are never touched.
            foreach (var j in SafeEntries(d).Where(e => (e.Attributes & FileAttributes.ReparsePoint) != 0))
                try { if (j is DirectoryInfo) Directory.Delete(j.FullName); else File.Delete(j.FullName); } catch { }
        }
        // Windows marks customised folders (Music, Pictures, many program folders) read-only; that blocks deleting them.
        foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", All).Concat([new DirectoryInfo(dir)]))
            if ((e.Attributes & FileAttributes.ReadOnly) != 0) try { e.Attributes &= ~FileAttributes.ReadOnly; } catch { }
        Directory.Delete(dir, true);
    }

    static IEnumerable<FileSystemInfo> SafeEntries(DirectoryInfo d)
    {
        try { return d.EnumerateFileSystemInfos().ToList(); } catch { return []; }
    }

    // ---- known folders (Documents, Downloads...) ---------------------------------------------

    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
    [DllImport("shell32.dll")] static extern int SHSetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, [MarshalAs(UnmanagedType.LPWStr)] string path);
    [DllImport("shell32.dll")] static extern void SHChangeNotify(int eventId, uint flags, IntPtr a, IntPtr b);

    public static string? KnownFolderPath(Guid id)
    {
        if (SHGetKnownFolderPath(id, 0x00008000 /* KF_FLAG_DONT_VERIFY */, IntPtr.Zero, out var p) != 0) return null;
        try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
    }

    static void SetKnownFolder(Guid id, string path)
    {
        int hr = SHSetKnownFolderPath(id, 0, IntPtr.Zero, path);
        if (hr != 0) throw new InvalidOperationException($"Windows refused to change the folder location (0x{hr:X8}).");
        SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
    }
}
