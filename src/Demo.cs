namespace Sweep;

/// <summary>A drive's size and free space. Real drives normally; the example drives in demo mode.</summary>
public sealed record DriveFacts(string Name, string VolumeLabel, long TotalSize, long AvailableFreeSpace)
{
    public static List<DriveFacts> Fixed() => Demo.On ? Demo.Drives
        : DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed).Select(From).ToList();

    public static DriveFacts Get(string root) => Demo.On
        ? Demo.Drives.First(d => d.Name.Equals(root, StringComparison.OrdinalIgnoreCase))
        : From(new DriveInfo(root));

    static DriveFacts From(DriveInfo d)
    {
        string label = "";
        try { label = d.VolumeLabel; } catch { }
        return new DriveFacts(d.Name, label, d.TotalSize, d.AvailableFreeSpace);
    }
}

/// <summary>
/// Made-up example data for screenshots (--demo). The window shows a pretend PC: nothing is read from this PC's folders,
/// startup list or winget, and nothing is cleaned or moved. The names, people and sizes are invented.
/// </summary>
public static class Demo
{
    public static bool On { get; set; }

    const long KB = 1L << 10, MB = 1L << 20, GB = 1L << 30;
    static long G(double gb) => (long)(gb * GB);
    static long M(double mb) => (long)(mb * MB);
    const string Home = @"C:\Users\Alex";

    public static readonly List<DriveFacts> Drives =
    [
        new(@"C:\", "", G(476.3), G(14.6)),
        new(@"D:\", "Data", G(1863), G(1104)),
    ];

    // ---- Clean tab ---------------------------------------------------------------------------

    static readonly Dictionary<string, long> CleanSizes = new()
    {
        ["win.temp"] = G(1.8), ["win.systemtemp"] = M(412), ["win.recycle"] = G(3.1), ["win.dumps"] = M(640), ["win.sysdumps"] = G(1.2),
        ["win.update"] = G(2.4), ["win.delivery"] = M(980), ["win.logs"] = M(220), ["win.prefetch"] = M(38), ["win.dns"] = 0, ["win.components"] = 0,
        ["br.chrome"] = G(1.4), ["br.edge"] = M(310), ["app.steam"] = M(860), ["app.discord"] = M(540), ["app.vscode"] = G(1.1),
        ["dev.npm"] = G(2.6), ["dev.pip"] = M(480), ["dev.nuget"] = G(1.3), ["gpu.shaders"] = G(1.9),
        ["br.chrome.history"] = M(34), ["br.chrome.cookies"] = M(6), ["br.edge.history"] = M(3), ["br.edge.cookies"] = M(1), ["win.recent"] = 420 * KB,
    };

    public static bool Shows(CleanItem i) => CleanSizes.ContainsKey(i.Id);

    /// <summary>Chrome is "open" in the example, so its rows offer Close and clean.</summary>
    public static bool IsOpen(CleanItem i) => i.Id.StartsWith("br.chrome", StringComparison.Ordinal);

    public static ScanResult Scan(CleanItem i) => new(CleanSizes.GetValueOrDefault(i.Id), 1, Denied: i.Id == "win.components");

    // ---- Space tab ---------------------------------------------------------------------------

    sealed record Spec(string Name, double Gb, int Files, params Spec[] Kids);

    static Spec S(string name, double gb, int files, params Spec[] kids) => new(name, gb, files, kids);

    static readonly Spec Tree = S(@"C:\", 0, 0,
        S("Users", 0, 0,
            S("Alex", 0, 0,
                S("AppData", 0, 0,
                    S("Local", 0, 0,
                        S("NVIDIA", 11.2, 2_140), S("Microsoft", 9.8, 61_200), S("Google", 6.4, 18_900), S("Packages", 4.1, 33_400),
                        S("npm-cache", 2.6, 88_000), S("Temp", 1.8, 9_300), S("Discord", 1.2, 410), S("Docker", 3.4, 1_200)),
                    S("Roaming", 0, 0, S("Spotify", 8.8, 3_900), S("Adobe", 4.2, 12_300), S("Code", 3.1, 21_800), S("discord", 0.9, 2_600)),
                    S("LocalLow", 1.1, 4_800)),
                S("Videos", 62.0, 214), S("Downloads", 38.4, 1_930), S("Documents", 21.3, 15_400), S("Pictures", 14.2, 9_870),
                S("Music", 6.5, 1_240), S("Projects", 18.5, 96_000), S(".cache", 6.2, 14_000), S(".nuget", 4.8, 41_000), S("Desktop", 3.2, 96)),
            S("Public", 1.9, 320)),
        S("Program Files (x86)", 0, 0,
            S("Steam", 0, 0,
                S("steamapps", 0, 0,
                    S("common", 0, 0, S("Ashfall", 62.4, 4_310), S("Skyline Racers", 22.6, 2_050), S("Hollow Pines", 6.7, 880))),
                S("appcache", 0.9, 1_400)),
            S("Microsoft", 3.1, 9_100), S("Common Files", 1.6, 2_900)),
        S("Program Files", 0, 0,
            S("Epic Games", 0, 0, S("StarfallArena", 21.5, 3_900)), S("Adobe", 12.1, 38_000), S("Microsoft Office", 4.6, 11_200), S("Docker", 4.1, 3_300), S("NVIDIA Corporation", 2.3, 1_900),
            S("Blender Foundation", 1.2, 9_800), S("OBS Studio", 0.6, 2_100), S("WindowsApps", 7.9, 52_000)),
        S("Windows", 38.6, 212_000),
        S("ProgramData", 12.3, 41_000),
        S("$Recycle.Bin", 3.1, 260));

    static readonly (string Path, double Gb)[] RootFiles = [(@"C:\hiberfil.sys", 6.3), (@"C:\pagefile.sys", 4.0), (@"C:\swapfile.sys", 0.3)];

    static readonly (string Path, double Gb)[] BigFiles =
    [
        (@"C:\Program Files (x86)\Steam\steamapps\common\Ashfall\Content\Paks\pakchunk0-Windows.pak", 21.4),
        (@"C:\Program Files (x86)\Steam\steamapps\common\Ashfall\Content\Paks\pakchunk1-Windows.pak", 14.8),
        (@"C:\Users\Alex\Videos\Captures\Ashfall 2026-11-02 19-04-33.mp4", 9.6),
        (@"C:\Program Files (x86)\Steam\steamapps\common\Skyline Racers\data\tracks.pak", 8.1),
        (@"C:\Users\Alex\Videos\Captures\Skyline Racers 2026-12-01 21-40-12.mp4", 7.3),
        (@"C:\Users\Alex\Downloads\Win11_English_x64.iso", 5.8),
        (@"C:\Users\Alex\Videos\Holiday 2025\GX010245.MP4", 4.2),
        (@"C:\Users\Alex\Downloads\ubuntu-24.04-desktop-amd64.iso", 5.7),
        (@"C:\Users\Alex\AppData\Local\Docker\wsl\disk\docker_data.vhdx", 3.4),
        (@"C:\Users\Alex\Documents\Backups\phone-backup-2026-10.zip", 3.1),
        (@"C:\Users\Alex\Videos\Holiday 2025\GX010251.MP4", 2.9),
        (@"C:\Users\Alex\Downloads\DaVinci_Resolve_Setup.zip", 2.6),
    ];

    public static SpaceScan Space(string root, out Task task)
    {
        task = Task.CompletedTask;
        if (!root.Equals(@"C:\", StringComparison.OrdinalIgnoreCase))
            return new SpaceScan { Root = new DirNode { Name = root }, Files = 0 };
        var node = Build(Tree, null);
        foreach (var (p, gb) in RootFiles) node.TopFiles.Add((Path.GetFileName(p), G(gb)));
        long rootFiles = RootFiles.Sum(f => G(f.Gb));
        node.FilesSize += rootFiles; node.FileCount += RootFiles.Length; node.Size += rootFiles; node.TotalFiles += RootFiles.Length;
        var scan = new SpaceScan { Root = node, Files = (int)node.TotalFiles };
        scan.Largest.AddRange(RootFiles.Concat(BigFiles).Select(f => (f.Path, G(f.Gb))).OrderByDescending(f => f.Item2));
        return scan;
    }

    static DirNode Build(Spec s, DirNode? parent)
    {
        var n = new DirNode { Name = s.Name, Parent = parent };
        foreach (var k in s.Kids) n.Dirs.Add(Build(k, n));
        n.FilesSize = G(s.Gb); n.FileCount = s.Files;
        n.Size = n.FilesSize + n.Dirs.Sum(d => d.Size);
        n.TotalFiles = n.FileCount + n.Dirs.Sum(d => d.TotalFiles);
        return n;
    }

    // ---- Storage tab -------------------------------------------------------------------------

    public static List<MoveCandidate> Moves() => new List<MoveCandidate>
    {
        Move("Ashfall", @"C:\Program Files (x86)\Steam\steamapps\common\Ashfall", MoveKind.Game, 62.4, admin: true),
        Move("Videos", Home + @"\Videos", MoveKind.UserFolder, 62.0, known: "18989b1d-99b5-455b-841c-ab7c74e4ddfc"),
        Move("Downloads", Home + @"\Downloads", MoveKind.UserFolder, 38.4, known: "374de290-123f-4565-9164-39c4925e467b"),
        Move("Starfall Arena", @"C:\Program Files\Epic Games\StarfallArena", MoveKind.Game, 21.5, admin: true),
        Move("Skyline Racers", @"C:\Program Files (x86)\Steam\steamapps\common\Skyline Racers", MoveKind.Game, 22.6, admin: true),
        Move("Documents", Home + @"\Documents", MoveKind.UserFolder, 21.3, known: "fdd39ad0-238f-46af-adb4-6c85480369c7"),
        Move("Pictures", Home + @"\Pictures", MoveKind.UserFolder, 14.2, known: "33e28130-4e1e-4676-835a-98395c3bc3bb"),
        Move("Adobe", @"C:\Program Files\Adobe", MoveKind.App, 12.1, admin: true),
        Move("NVIDIA", Home + @"\AppData\Local\NVIDIA", MoveKind.AppData, 11.2,
             blocked: "Graphics shader cache: Windows and every program that draws keep it open, so it cannot move while you are signed in. Clean old entries on the Clean tab instead."),
        Move("Spotify", Home + @"\AppData\Roaming\Spotify", MoveKind.AppData, 8.8, blocked: "Spotify.exe is running from it. Close it, then check again."),
        Move("Hollow Pines", @"C:\Program Files (x86)\Steam\steamapps\common\Hollow Pines", MoveKind.Game, 6.7, admin: true),
        Move("Music", Home + @"\Music", MoveKind.UserFolder, 6.5, known: "4bd8d571-6d19-48d3-be97-422220080e43"),
        Move("Projects", Home + @"\Projects", MoveKind.Folder, 18.5),
        Move(".cache", Home + @"\.cache", MoveKind.Folder, 6.2),
        Move(".nuget", Home + @"\.nuget", MoveKind.Folder, 4.8),
        Move("Microsoft Office", @"C:\Program Files\Microsoft Office", MoveKind.App, 4.6, admin: true,
             blocked: "Holds a Windows service or driver (ClickToRunSvc), so it stays where it is."),
        Move("Adobe", Home + @"\AppData\Roaming\Adobe", MoveKind.AppData, 4.2),
        Move("Docker", @"C:\Program Files\Docker", MoveKind.App, 4.1, admin: true,
             blocked: "Holds a Windows service or driver (com.docker.service), so it stays where it is."),
        Move("Desktop", Home + @"\Desktop", MoveKind.UserFolder, 3.2, known: "b4bfcc3a-db2c-424c-b029-7fe99a87c641"),
        Move("Blender Foundation", @"C:\Program Files\Blender Foundation", MoveKind.App, 1.2, admin: true),
        Move("OBS Studio", @"C:\Program Files\OBS Studio", MoveKind.App, 0.6, admin: true),
    }.OrderByDescending(m => m.Size).ToList();

    static MoveCandidate Move(string name, string path, MoveKind kind, double gb, bool admin = false, string? known = null, string? blocked = null) =>
        new() { Name = name, Path = path, Kind = kind, Size = G(gb), NeedsAdmin = admin, KnownFolder = known == null ? null : Guid.Parse(known), Blocked = blocked };

    public static (int total, List<BrokenShortcut> left, int fixedCount) Shortcuts() =>
    (214,
    [
        new() { Lnk = Home + @"\Desktop\Hollow Pines.lnk", Target = @"C:\Games\Hollow Pines\HollowPines.exe",
                Suggestion = @"D:\SteamLibrary\steamapps\common\Hollow Pines\HollowPines.exe" },
        new() { Lnk = @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\PhotoTool 3.lnk", Target = @"C:\Program Files\PhotoTool 3\phototool.exe" },
    ], 3);

    // ---- Startup and Updates tabs ------------------------------------------------------------

    public static List<StartupEntry> Startup() =>
    [
        Entry("Discord", "Your account", "Discord Inc.", true, @"""C:\Users\Alex\AppData\Local\Discord\Update.exe"" --processStart Discord.exe"),
        Entry("OneDrive", "Your account", "Microsoft Corporation", true, @"""C:\Program Files\Microsoft OneDrive\OneDrive.exe"" /background"),
        Entry("Security notification icon", "All users", "Microsoft Corporation", true, @"%windir%\system32\SecurityHealthSystray.exe", machine: true),
        Entry("Steam", "Your account", "Valve Corporation", true, @"""C:\Program Files (x86)\Steam\steam.exe"" -silent"),
        Entry("Adobe Updater", "Scheduled task, at sign-in", "Adobe Inc.", false, @"C:\Program Files (x86)\Common Files\Adobe\ARM\1.0\AdobeARM.exe", kind: "Task"),
        Entry("Spotify", "Your account", "Spotify AB", false, @"""C:\Users\Alex\AppData\Roaming\Spotify\Spotify.exe"" --autostart --minimized"),
        Entry("Teams", "Your account", "Microsoft Corporation", false, @"""C:\Users\Alex\AppData\Local\Microsoft\Teams\Update.exe"" --processStart Teams.exe"),
        Entry("Game launcher helper", "All users", "Example Games Ltd.", false, @"""C:\Program Files\Example Games\Launcher\helper.exe"" --tray", machine: true),
    ];

    static StartupEntry Entry(string name, string source, string publisher, bool on, string cmd, bool machine = false, string kind = "Run") =>
        new() { Name = name, ValueName = name, Command = cmd, Source = source, Machine = machine, Kind = kind, Publisher = publisher, Enabled = on };

    public static List<UpdateRow> Updates() =>
    [
        Update("7-Zip", "7zip.7zip", "24.08", "24.09"),
        Update("Git", "Git.Git", "2.47.0", "2.47.1"),
        Update("Google Chrome", "Google.Chrome", "131.0.6778.86", "131.0.6778.140"),
        Update("Microsoft Visual C++ 2015-2022 Redistributable (x64)", "Microsoft.VCRedist.2015+.x64", "14.40.33810.0", "14.42.34433.0"),
        Update("Notepad++", "Notepad++.Notepad++", "8.7.1", "8.7.4"),
        Update("OBS Studio", "OBSProject.OBSStudio", "30.2.3", "31.0.0"),
        Update("VLC media player", "VideoLAN.VLC", "3.0.20", "3.0.21"),
    ];

    static UpdateRow Update(string name, string id, string current, string available) =>
        new() { Name = name, Id = id, Current = current, Available = available, Source = "winget" };
}
