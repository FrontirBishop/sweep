using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace Sweep;

/// <summary>A folder (or single file) to clean. MinAgeDays keeps anything newer than that.</summary>
/// <summary>CheckLinks: files that also live elsewhere through hard links (uv shares its cache with project environments) free nothing, so count them as 0.</summary>
public sealed record Target(string Path, double MinAgeDays = 0, string Pattern = "*", bool IsFile = false, bool DropRoot = false, bool KeepDirs = false, bool CheckLinks = false);

public sealed class CleanItem
{
    public required string Id { get; init; }
    public required string Group { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public bool NeedsAdmin { get; init; }
    public bool DefaultOn { get; init; } = true;
    public bool NoSpace { get; init; }                  // e.g. DNS cache: does something but frees nothing
    public string[] CloseFirst { get; init; } = [];     // process names that must not be running
    public string? CloseFirstLabel { get; init; }
    public List<Target> Targets { get; init; } = [];
    public Func<ScanResult>? CustomScan { get; init; }
    public Func<CleanResult>? CustomClean { get; init; }
    public Func<string?>? Blocker { get; init; }
    public CloseStyle Close { get; init; }              // how "Close and clean" shuts the app
    public Reopen? ReopenWith { get; init; }
    public bool ReopenAlways { get; init; }             // tray apps: start again even if no window was open
    public string? UnknownSizeNote { get; init; }       // shown when the size cannot be measured beforehand

    // Admin-only folders cannot even be seen without admin rights, so show those items anyway.
    public bool Present => CustomScan != null || Targets.Count > 0 && (NeedsAdmin && !Engine.IsAdmin
        || Targets.Any(t => t.IsFile ? File.Exists(t.Path) : Directory.Exists(t.Path)));
}

public sealed record ScanResult(long Bytes, int Files, bool Denied, string? Error = null);

public sealed class CleanResult
{
    public string Id { get; set; } = "";
    public long Freed { get; set; }
    public int Deleted { get; set; }
    public int Failed { get; set; }
    public bool Skipped { get; set; }
    public string? Note { get; set; }
}

public static class Engine
{
    static readonly EnumerationOptions Deep = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,   // never follow junctions or symlinks
        ReturnSpecialDirectories = false,
    };

    public static bool IsAdmin { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>Reason this item cannot be cleaned right now, or null.</summary>
    public static string? Blocker(CleanItem item)
    {
        foreach (var name in item.CloseFirst)
        {
            var procs = Process.GetProcessesByName(name);
            bool running = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            if (running) return $"{item.CloseFirstLabel ?? name} is running. Close it to clean this.";
        }
        return item.Blocker?.Invoke();
    }

    static bool OldEnough(FileSystemInfo f, double minAgeDays, DateTime nowUtc)
    {
        if (minAgeDays <= 0) return true;
        var last = f.LastWriteTimeUtc > f.CreationTimeUtc ? f.LastWriteTimeUtc : f.CreationTimeUtc;
        return (nowUtc - last).TotalDays >= minAgeDays;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetCompressedFileSizeW(string path, out uint high);

    /// <summary>Space the file really takes. Sparse or compressed files (e.g. Delivery Optimization) report far more than they use.</summary>
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    [StructLayout(LayoutKind.Sequential)]
    struct FileInfoByHandle { public uint Attr, C1, C2, A1, A2, W1, W2, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow; }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, out FileInfoByHandle info);

    static bool HasOtherLinks(string path)
    {
        using var h = CreateFileW(path, 0x80 /* read attributes */, 7 /* share all */, IntPtr.Zero, 3 /* open existing */, 0, IntPtr.Zero);
        return !h.IsInvalid && GetFileInformationByHandle(h, out var info) && info.Links > 1;
    }

    static long DiskSize(FileInfo f, bool checkLinks)
    {
        if (checkLinks && HasOtherLinks(f.FullName)) return 0;
        return DiskSize(f);
    }

    static long DiskSize(FileInfo f)
    {
        if ((f.Attributes & (FileAttributes.SparseFile | FileAttributes.Compressed)) == 0) return f.Length;
        uint low = GetCompressedFileSizeW(f.FullName, out uint high);
        if (low == uint.MaxValue && Marshal.GetLastWin32Error() != 0) return f.Length;
        return ((long)high << 32) | low;
    }

    static bool CanList(string dir)
    {
        try { using var e = Directory.EnumerateFileSystemEntries(dir).GetEnumerator(); e.MoveNext(); return true; }
        catch (UnauthorizedAccessException) { return false; }
        catch { return true; }
    }

    static IEnumerable<FileInfo> Files(Target t)
    {
        if (t.IsFile)
        {
            var fi = new FileInfo(t.Path);
            if (fi.Exists && (fi.Attributes & FileAttributes.ReparsePoint) == 0) yield return fi;
            yield break;
        }
        if (!Directory.Exists(t.Path)) yield break;
        IEnumerator<FileInfo> en;
        try { en = new DirectoryInfo(t.Path).EnumerateFiles(t.Pattern, Deep).GetEnumerator(); }
        catch { yield break; }
        using (en)
        {
            while (true)
            {
                FileInfo cur;
                try { if (!en.MoveNext()) break; cur = en.Current; }
                catch { break; }
                yield return cur;
            }
        }
    }

    public static ScanResult Scan(CleanItem item)
    {
        if (item.CustomScan != null) return item.CustomScan();
        long bytes = 0; int files = 0; bool denied = false;
        var now = DateTime.UtcNow;
        foreach (var t in item.Targets)
        {
            if (!t.IsFile && Directory.Exists(t.Path) && !CanList(t.Path)) { denied = true; continue; }
            if (!t.IsFile && item.NeedsAdmin && !Engine.IsAdmin && !Directory.Exists(t.Path)) { denied = true; continue; } // parent is admin-only
            foreach (var f in Files(t))
                if (OldEnough(f, t.MinAgeDays, now)) { bytes += DiskSize(f, t.CheckLinks); files++; }
        }
        return new ScanResult(bytes, files, denied);
    }

    /// <summary>How much of this item sits on one drive (cleaning a cache on P: frees nothing on C:).</summary>
    public static long BytesOn(CleanItem item, string root)
    {
        bool onRoot(string p) => p.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        if (item.CustomScan != null && item.Targets.Count == 0)
            return onRoot(Path.GetPathRoot(Environment.SystemDirectory)!) ? item.CustomScan().Bytes : 0;   // e.g. Recycle Bin: counted on the Windows drive
        var part = new CleanItem { Id = item.Id, Group = "", Name = "", Description = "", NeedsAdmin = item.NeedsAdmin, Targets = item.Targets.Where(t => onRoot(t.Path)).ToList() };
        return part.Targets.Count == 0 ? 0 : Scan(part).Bytes;
    }

    public static CleanResult SafeClean(CleanItem item)
    {
        try { return Clean(item); }
        catch (Exception ex) { return new CleanResult { Id = item.Id, Skipped = true, Note = "Error: " + ex.Message }; }
    }

    public static CleanResult Clean(CleanItem item)
    {
        var r = new CleanResult { Id = item.Id };
        var block = Blocker(item);
        if (block != null) { r.Skipped = true; r.Note = block; return r; }
        if (item.CustomClean != null) { var c = item.CustomClean(); c.Id = item.Id; return c; }

        var now = DateTime.UtcNow;
        foreach (var t in item.Targets)
        {
            if (!t.IsFile && Directory.Exists(t.Path) && !CanList(t.Path)) { r.Skipped = true; r.Note = "No permission to open this folder."; continue; }
            foreach (var f in Files(t).ToList())
            {
                if (!OldEnough(f, t.MinAgeDays, now)) continue;
                long len = DiskSize(f, t.CheckLinks);
                try
                {
                    if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly;
                    f.Delete();
                    r.Freed += len; r.Deleted++;
                }
                catch { r.Failed++; }
            }
            if (!t.IsFile && !t.KeepDirs) RemoveEmptyDirs(t, now);
        }
        if (r.Skipped && r.Deleted > 0) r.Skipped = false;
        return r;
    }

    static void RemoveEmptyDirs(Target t, DateTime now)
    {
        List<DirectoryInfo> dirs;
        try { dirs = new DirectoryInfo(t.Path).EnumerateDirectories("*", Deep).ToList(); }
        catch { return; }
        if (t.DropRoot) dirs.Add(new DirectoryInfo(t.Path));
        foreach (var d in dirs.OrderByDescending(d => d.FullName.Length))
        {
            try
            {
                d.Refresh();
                // Folders: creation time only. Deleting the files inside just updated their write time.
                if (!d.Exists || t.MinAgeDays > 0 && (now - d.CreationTimeUtc).TotalDays < t.MinAgeDays) continue;
                if (Directory.EnumerateFileSystemEntries(d.FullName).Any()) continue;
                d.Delete(false);
            }
            catch { /* in use or no permission: leave it */ }
        }
    }

    // ---- native helpers -------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint flags);

    [DllImport("dnsapi.dll")]
    static extern bool DnsFlushResolverCache();

    public static ScanResult RecycleBinSize()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBin(null, ref info) == 0
            ? new ScanResult(info.i64Size, (int)Math.Min(int.MaxValue, info.i64NumItems), false)
            : new ScanResult(0, 0, false);
    }

    public static CleanResult EmptyRecycleBin()
    {
        var before = RecycleBinSize();
        int hr = SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4); // no confirm, no progress, no sound
        var after = RecycleBinSize();
        return new CleanResult
        {
            Freed = Math.Max(0, before.Bytes - after.Bytes),
            Deleted = Math.Max(0, before.Files - after.Files),
            Note = hr == 0 || before.Files == 0 ? null : $"Windows could not empty everything (code 0x{hr:X8}).",
        };
    }

    public static CleanResult FlushDns() =>
        DnsFlushResolverCache() ? new CleanResult { Note = "DNS cache cleared." } : new CleanResult { Skipped = true, Note = "Windows refused to clear the DNS cache." };

    /// <summary>uv keeps its own cache index, so let uv do the work. While uv is in use only unused entries go.</summary>
    public static CleanResult UvClean(string cacheDir)
    {
        var cache = new CleanItem { Id = "", Group = "", Name = "", Description = "", Targets = [new(cacheDir, CheckLinks: true)] };
        long before = Scan(cache).Bytes;
        bool busy = Process.GetProcessesByName("uv").Length > 0;
        string? uv = FindUv();
        if (uv == null)
        {
            if (busy) return new CleanResult { Skipped = true, Note = "uv is running and uv.exe could not be found. Close uv tools, then clean this." };
            return Clean(cache);
        }
        var (code, output) = Hidden.Run(uv, $"cache {(busy ? "prune" : "clean")} --cache-dir \"{cacheDir}\"", 300);
        long after = Scan(cache).Bytes;
        var r = new CleanResult { Freed = Math.Max(0, before - after) };
        if (code != 0) { r.Skipped = r.Freed == 0; r.Note = "uv reported a problem: " + output.Trim().Split('\n').Last().Trim(); }
        else if (busy) r.Note = $"Freed {Fmt.Bytes(r.Freed)}. uv is in use, so only entries nothing needs were removed.";
        return r;
    }

    static string? FindUv()
    {
        foreach (var p in Process.GetProcessesByName("uv"))
            using (p) try { if (p.MainModule?.FileName is { } f) return f; } catch { }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Concat([Path.Combine(home, @".local\bin"), Path.Combine(home, @".cargo\bin"), Path.Combine(local, @"Microsoft\WinGet\Links")]);
        foreach (var dir in candidates)
        {
            try { var f = Path.Combine(dir.Trim(), "uv.exe"); if (File.Exists(f)) return f; } catch { }
        }
        return null;
    }

    /// <summary>Windows' own "Windows Update Cleanup": DISM removes superseded components. Freed space is measured on the drive.</summary>
    public static CleanResult ComponentCleanup()
    {
        if (!IsAdmin) return new CleanResult { Skipped = true, Note = "Needs admin rights." };
        var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        long before = drive.AvailableFreeSpace;
        var (code, output) = Hidden.Run(Path.Combine(Environment.SystemDirectory, "dism.exe"), "/Online /Cleanup-Image /StartComponentCleanup", 3600);
        drive = new DriveInfo(drive.Name);
        var r = new CleanResult { Freed = Math.Max(0, drive.AvailableFreeSpace - before) };
        if (code != 0)
        {
            var line = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("Error", StringComparison.OrdinalIgnoreCase)) ?? $"exit code 0x{code:X8}";
            r.Skipped = r.Freed == 0;
            r.Note = "Windows' cleanup tool stopped: " + line;
        }
        return r;
    }

    public static string? RebootPending()
    {
        using var a = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        using var b = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        return a != null || b != null ? "An update is waiting for a restart. Restart Windows, then clean this." : null;
    }
}

public static class Catalog
{
    static readonly string[] ChromiumCacheDirs = ["Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache"];

    public static List<CleanItem> Build()
    {
        string L = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string R = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string U = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string W = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string PD = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string LL = Path.Combine(U, "AppData", "LocalLow");
        string temp = Path.GetTempPath();
        string sysRoot = Path.GetPathRoot(W) ?? @"C:\";
        var items = new List<CleanItem>();

        // ---- Windows ----
        const string Win = "Windows";
        items.Add(new CleanItem
        {
            Id = "win.temp", Group = Win, Name = "Temporary files",
            Description = "Leftovers in your temp folders. Anything from the last 24 hours is kept, so running installs are safe.",
            Targets = [new(temp, 1), new(Path.Combine(L, @"Microsoft\Windows\INetCache"), 1)],
        });
        items.Add(new CleanItem
        {
            Id = "win.systemtemp", Group = Win, Name = "Windows temporary files", NeedsAdmin = true,
            Description = "Windows' own temp folder. Same 24-hour rule.",
            Targets = [new(Path.Combine(W, "Temp"), 1)],
        });
        items.Add(new CleanItem
        {
            Id = "win.recycle", Group = Win, Name = "Recycle Bin",
            Description = "Empties the Recycle Bin on every drive. This is permanent.",
            CustomScan = Engine.RecycleBinSize, CustomClean = Engine.EmptyRecycleBin,
        });
        items.Add(new CleanItem
        {
            Id = "win.dumps", Group = Win, Name = "Program crash dumps",
            Description = "Memory dumps saved when programs crashed. The last 7 days are kept for troubleshooting.",
            Targets = [new(Path.Combine(L, "CrashDumps"), 7), new(Path.Combine(L, @"Microsoft\Windows\WER"), 7)],
        });
        items.Add(new CleanItem
        {
            Id = "win.sysdumps", Group = Win, Name = "Windows error reports", NeedsAdmin = true,
            Description = "System crash dumps and error reports. The last 7 days are kept.",
            Targets = [new(Path.Combine(PD, @"Microsoft\Windows\WER"), 7), new(Path.Combine(W, "Minidump"), 7),
                       new(Path.Combine(W, "MEMORY.DMP"), 7, IsFile: true), new(Path.Combine(W, "LiveKernelReports"), 7)],
        });
        items.Add(new CleanItem
        {
            Id = "win.update", Group = Win, Name = "Windows Update downloads", NeedsAdmin = true,
            Description = "Update files Windows has already used. Windows downloads again anything it still needs. Skipped while an update waits for a restart.",
            Targets = [new(Path.Combine(W, @"SoftwareDistribution\Download"), 1)],
            Blocker = Engine.RebootPending,
        });
        items.Add(new CleanItem
        {
            Id = "win.delivery", Group = Win, Name = "Delivery Optimization cache", NeedsAdmin = true,
            Description = "Update pieces Windows keeps to share with other PCs.",
            Targets = [new(Path.Combine(W, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"))],
        });
        items.Add(new CleanItem
        {
            Id = "win.logs", Group = Win, Name = "Windows log files", NeedsAdmin = true,
            Description = "Setup and update logs older than 14 days.",
            Targets = [new(Path.Combine(W, "Logs"), 14)],
        });
        items.Add(new CleanItem
        {
            Id = "win.prefetch", Group = Win, Name = "Old prefetch data", NeedsAdmin = true,
            Description = "Launch hints for programs you have not opened in 30 days.",
            Targets = [new(Path.Combine(W, "Prefetch"), 30, "*.pf")],
        });
        var chk = new List<Target>();
        try
        {
            foreach (var d in Directory.GetDirectories(sysRoot, "FOUND.*")) chk.Add(new(d, DropRoot: true));
            foreach (var f in Directory.GetFiles(sysRoot, "*.chk")) chk.Add(new(f, IsFile: true));
        }
        catch { }
        items.Add(new CleanItem
        {
            Id = "win.chkdsk", Group = Win, Name = "Disk check fragments", NeedsAdmin = true,
            Description = "FOUND.000 folders and .chk files left behind by disk repairs.",
            Targets = chk,
        });
        items.Add(new CleanItem
        {
            Id = "win.dns", Group = Win, Name = "DNS cache", NoSpace = true,
            Description = "Forgets saved web addresses so stale ones are looked up fresh. Frees no space.",
            CustomScan = () => new ScanResult(0, 0, false), CustomClean = Engine.FlushDns,
        });
        items.Add(new CleanItem
        {
            Id = "win.components", Group = Win, Name = "Old Windows Update components", NeedsAdmin = true, DefaultOn = false,
            Description = "System files replaced by newer updates (Disk Cleanup calls this \"Windows Update Cleanup\"). Uses Windows' own DISM tool and can take 5 to 15 minutes.",
            UnknownSizeNote = "Windows can only say how much this frees after it runs.",
            CustomScan = () => new ScanResult(0, 0, true), CustomClean = Engine.ComponentCleanup, Blocker = Engine.RebootPending,
        });

        // ---- Browsers (cache only) ----
        const string Br = "Browsers";
        const string Pv = "Privacy (off unless you tick them)";
        const string BrDesc = "Cached pages and images only. Cookies, passwords and history are not touched, so you stay signed in.";
        const string HistDesc = "Sites you visited and what you typed in the address bar. Bookmarks, passwords and open tabs stay.";
        const string CookieDesc = "What websites store to remember you. This signs you out of every website.";
        var privacy = new List<CleanItem>();
        (string id, string name, string dir, string proc)[] chromium =
        [
            ("br.chrome", "Chrome", Path.Combine(L, @"Google\Chrome\User Data"), "chrome"),
            ("br.edge", "Edge", Path.Combine(L, @"Microsoft\Edge\User Data"), "msedge"),
            ("br.brave", "Brave", Path.Combine(L, @"BraveSoftware\Brave-Browser\User Data"), "brave"),
            ("br.vivaldi", "Vivaldi", Path.Combine(L, @"Vivaldi\User Data"), "vivaldi"),
        ];
        foreach (var (id, name, dir, proc) in chromium)
        {
            if (!Directory.Exists(dir)) continue;
            var profiles = SafeDirs(dir).Where(p => File.Exists(Path.Combine(p, "Preferences"))).ToList();
            var t = new List<Target>();
            foreach (var profile in profiles)
                t.AddRange(ChromiumCacheDirs.Select(c => new Target(Path.Combine(profile, c))));
            t.AddRange(new[] { "ShaderCache", "GrShaderCache", "GraphiteDawnCache" }.Select(c => new Target(Path.Combine(dir, c))));
            Reopen browserReopen = new(null, "--restore-last-session");
            items.Add(new CleanItem
            {
                Id = id, Group = Br, Name = $"{name} cache", Description = BrDesc, CloseFirst = [proc], CloseFirstLabel = name, Targets = t,
                Close = CloseStyle.WindowsThenKill, ReopenWith = browserReopen,
            });
            privacy.Add(new CleanItem
            {
                Id = id + ".history", Group = Pv, Name = $"{name} history", Description = HistDesc, DefaultOn = false,
                CloseFirst = [proc], CloseFirstLabel = name, Close = CloseStyle.WindowsThenKill, ReopenWith = browserReopen,
                Targets = profiles.SelectMany(p => new[] { "History", "History-journal", "Visited Links", "Top Sites", "Top Sites-journal", "Shortcuts", "Shortcuts-journal" }
                    .Select(f => new Target(Path.Combine(p, f), IsFile: true))).ToList(),
            });
            privacy.Add(new CleanItem
            {
                Id = id + ".cookies", Group = Pv, Name = $"{name} cookies", Description = CookieDesc, DefaultOn = false,
                CloseFirst = [proc], CloseFirstLabel = name, Close = CloseStyle.WindowsThenKill, ReopenWith = browserReopen,
                Targets = profiles.SelectMany(p => new[] { @"Network\Cookies", @"Network\Cookies-journal", "Cookies", "Cookies-journal" }
                    .Select(f => new Target(Path.Combine(p, f), IsFile: true))).ToList(),
            });
        }
        var ff = Path.Combine(L, @"Mozilla\Firefox\Profiles");
        var ffRoaming = Path.Combine(R, @"Mozilla\Firefox\Profiles");
        if (Directory.Exists(ff))
            items.Add(new CleanItem
            {
                Id = "br.firefox", Group = Br, Name = "Firefox cache", Description = BrDesc, CloseFirst = ["firefox"], CloseFirstLabel = "Firefox",
                Close = CloseStyle.WindowsThenKill, ReopenWith = new(null, ""),
                Targets = SafeDirs(ff).SelectMany(p => new[] { "cache2", "startupCache", "thumbnails" }.Select(c => new Target(Path.Combine(p, c)))).ToList(),
            });
        if (Directory.Exists(ffRoaming))
            privacy.Add(new CleanItem
            {
                // Firefox history shares places.sqlite with bookmarks, so only cookies are offered.
                Id = "br.firefox.cookies", Group = Pv, Name = "Firefox cookies", Description = CookieDesc, DefaultOn = false,
                CloseFirst = ["firefox"], CloseFirstLabel = "Firefox", Close = CloseStyle.WindowsThenKill, ReopenWith = new(null, ""),
                Targets = SafeDirs(ffRoaming).SelectMany(p => new[] { "cookies.sqlite", "cookies.sqlite-wal", "cookies.sqlite-shm" }
                    .Select(f => new Target(Path.Combine(p, f), IsFile: true))).ToList(),
            });
        privacy.Add(new CleanItem
        {
            Id = "win.recent", Group = Pv, Name = "Recent files list", DefaultOn = false,
            Description = "The list of files you opened lately, shown in Quick access and Start. The files themselves and pinned items stay.",
            Targets = [new(Path.Combine(R, @"Microsoft\Windows\Recent"), Pattern: "*.lnk", KeepDirs: true)],
        });

        // ---- Apps and games ----
        const string Apps = "Apps and games";
        string steam = SteamPath();
        items.Add(new CleanItem
        {
            Id = "app.steam", Group = Apps, Name = "Steam web cache and logs",
            Description = "Store and community page cache, plus Steam logs and crash dumps older than 14 days. Games are not touched.",
            CloseFirst = ["steam", "steamwebhelper"], CloseFirstLabel = "Steam",
            Close = CloseStyle.SteamShutdown, ReopenWith = new(null, "-silent"), ReopenAlways = true,
            Targets = [new(Path.Combine(L, @"Steam\htmlcache")), new(Path.Combine(steam, @"appcache\httpcache")),
                       new(Path.Combine(steam, "logs"), 14), new(Path.Combine(steam, "dumps"), 14)],
        });
        (string id, string name, string dir, string proc, string label, bool editor)[] electron =
        [
            ("app.discord", "Discord cache", Path.Combine(R, "discord"), "Discord", "Discord", false),
            ("app.vscode", "VS Code caches", Path.Combine(R, "Code"), "Code", "VS Code", true),
            ("app.antigravity", "Antigravity caches", Path.Combine(R, "Antigravity"), "Antigravity", "Antigravity", true),
            ("app.cursor", "Cursor caches", Path.Combine(R, "Cursor"), "Cursor", "Cursor", true),
            ("app.slack", "Slack cache", Path.Combine(R, "Slack"), "slack", "Slack", false),
        ];
        foreach (var (id, name, dir, proc, label, editor) in electron)
        {
            var t = ChromiumCacheDirs.Select(c => new Target(Path.Combine(dir, c))).ToList();
            if (editor)
            {
                t.Add(new(Path.Combine(dir, "CachedData")));
                t.Add(new(Path.Combine(dir, "CachedExtensionVSIXs")));
                t.Add(new(Path.Combine(dir, "logs"), 7));
            }
            items.Add(new CleanItem
            {
                Id = id, Group = Apps, Name = name, CloseFirst = [proc], CloseFirstLabel = label, Targets = t,
                // Editors get a normal close so they can save their state; chat apps live in the tray and are restarted minimized.
                Close = editor ? CloseStyle.Windows : CloseStyle.Kill,
                ReopenWith = id == "app.discord" ? new(Path.Combine(L, @"Discord\Update.exe"), "--processStart Discord.exe --process-start-args \"--start-minimized\"") : new(null, ""),
                ReopenAlways = !editor,
                Description = editor
                    ? "Downloaded extension installers, compiled-code cache and logs older than 7 days. Settings and extensions stay."
                    : "Cached images and web data. Your account and settings stay.",
            });
        }
        var epicSaved = Path.Combine(L, @"EpicGamesLauncher\Saved");
        if (Directory.Exists(epicSaved))
            items.Add(new CleanItem
            {
                Id = "app.epic", Group = Apps, Name = "Epic Games Launcher web cache", Description = "Store page cache. Games are not touched.",
                CloseFirst = ["EpicGamesLauncher"], CloseFirstLabel = "Epic Games Launcher",
                Close = CloseStyle.Kill, ReopenWith = new(null, "-silent"), ReopenAlways = true,
                Targets = SafeDirs(epicSaved).Where(d => Path.GetFileName(d).StartsWith("webcache", StringComparison.OrdinalIgnoreCase)).Select(d => new Target(d)).ToList(),
            });
        items.Add(new CleanItem
        {
            Id = "app.java", Group = Apps, Name = "Java cache", Description = "Downloaded applets and web-start files.",
            Targets = [new(Path.Combine(LL, @"Sun\Java\Deployment\cache"))],
        });

        // ---- Developer caches ----
        const string Dev = "Developer caches";
        const string DevDesc = "Downloaded packages. They are fetched again the next time a project needs them.";
        // Default cache folders, plus wherever environment variables point them (e.g. a cache moved to another drive).
        List<Target> Cache(string defaultDir, params string[] envVars) =>
            envVars.Select(v => Environment.GetEnvironmentVariable(v)).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!)
                .Prepend(defaultDir).Distinct(StringComparer.OrdinalIgnoreCase).Select(p => new Target(p)).ToList();
        items.Add(new CleanItem { Id = "dev.npm", Group = Dev, Name = "npm cache", Description = DevDesc, Targets = Cache(Path.Combine(L, "npm-cache"), "npm_config_cache") });
        items.Add(new CleanItem { Id = "dev.pip", Group = Dev, Name = "pip cache", Description = DevDesc, Targets = Cache(Path.Combine(L, @"pip\cache"), "PIP_CACHE_DIR") });
        var uvDirs = Cache(Path.Combine(L, @"uv\cache"), "UV_CACHE_DIR").Select(t => t.Path).ToList();
        items.Add(new CleanItem
        {
            Id = "dev.uv", Group = Dev, Name = "uv cache", Targets = uvDirs.Select(d => new Target(d, CheckLinks: true)).ToList(),
            CustomClean = () =>
            {
                var parts = uvDirs.Where(Directory.Exists).Select(Engine.UvClean).ToList();
                long freed = parts.Sum(p => p.Freed);
                bool busy = Process.GetProcessesByName("uv").Length > 0;
                var problem = parts.Select(p => p.Note).FirstOrDefault(n => n != null && n.StartsWith("uv reported", StringComparison.Ordinal));
                return new CleanResult
                {
                    Freed = freed, Skipped = parts.Count > 0 && parts.All(p => p.Skipped),
                    Note = problem ?? (busy ? $"Freed {Fmt.Bytes(freed)}. uv is in use, so only entries nothing needs were removed." : null),
                };
            },
            Description = DevDesc + " If a uv tool is running, only entries nothing uses are removed.",
        });
        items.Add(new CleanItem
        {
            Id = "dev.nuget", Group = Dev, Name = "NuGet download cache", Description = DevDesc,
            Targets = [.. Cache(Path.Combine(L, @"NuGet\v3-cache"), "NUGET_HTTP_CACHE_PATH"), new(Path.Combine(L, @"NuGet\plugins-cache"))],
        });
        items.Add(new CleanItem { Id = "dev.yarn", Group = Dev, Name = "Yarn cache", Description = DevDesc, Targets = [new(Path.Combine(L, @"Yarn\Cache"))] });

        // ---- Graphics ----
        items.Add(new CleanItem
        {
            Id = "gpu.shaders", Group = "Graphics", Name = "Unused shader caches",
            Description = "Compiled graphics shaders not updated in 30 days, mostly from old drivers and games you stopped playing. A game may stutter briefly the first time it rebuilds one.",
            Targets = [new(Path.Combine(L, @"NVIDIA\DXCache"), 30), new(Path.Combine(L, @"NVIDIA\GLCache"), 30),
                       new(Path.Combine(LL, @"NVIDIA\DXCache"), 30), new(Path.Combine(LL, @"NVIDIA\PerDriverVersion"), 30),
                       new(Path.Combine(L, "D3DSCache"), 30), new(Path.Combine(L, @"AMD\DxCache"), 30), new(Path.Combine(L, @"AMD\DxcCache"), 30),
                       new(Path.Combine(L, @"AMD\GLCache"), 30), new(Path.Combine(LL, @"Intel\ShaderCache"), 30)],
        });

        items.AddRange(privacy);
        return items;
    }

    static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); } catch { return []; }
    }

    static string SteamPath()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (k?.GetValue("SteamPath") is string s && s.Length > 0) return Path.GetFullPath(s);
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
    }
}
