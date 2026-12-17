using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Sweep;

public sealed class StartupEntry : Notify
{
    public required string Name { get; init; }
    public required string ValueName { get; init; }   // value name under StartupApproved
    public required string Command { get; init; }
    public required string Source { get; init; }
    public required bool Machine { get; init; }
    public required string Kind { get; init; }        // Run, Run32 or StartupFolder
    public string? ExePath { get; init; }
    public string Publisher { get; init; } = "";

    bool enabled;
    public bool Enabled { get => enabled; set => Set(ref enabled, value); }

    ImageSource? icon; bool iconLoaded;
    public ImageSource? Icon { get { if (!iconLoaded) { iconLoaded = true; icon = StartupManager.IconFor(ExePath); } return icon; } }
    public Visibility IconFallbackVisibility => Icon == null ? Visibility.Visible : Visibility.Collapsed;

    public Visibility AdminVisibility => Machine && !Engine.IsAdmin ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>Reads and toggles startup programs the same way Task Manager does (StartupApproved values).</summary>
public static class StartupManager
{
    const string ApprovedBase = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static List<StartupEntry> Load()
    {
        var list = new List<StartupEntry>();
        AddRun(list, Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "Run", false, "Your account");
        AddRun(list, Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "Run", true, "All users");
        AddRun(list, Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32", true, "All users");
        AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), false, "Startup folder");
        AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), true, "Startup folder, all users");
        AddTasks(list);
        return list.OrderByDescending(e => e.Enabled).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static void AddRun(List<StartupEntry> list, RegistryKey hive, string path, string kind, bool machine, string source)
    {
        using var k = hive.OpenSubKey(path);
        if (k == null) return;
        foreach (var n in k.GetValueNames())
        {
            if (string.IsNullOrEmpty(n)) continue;
            var cmd = k.GetValue(n)?.ToString() ?? "";
            var exe = ExeFrom(cmd);
            var (desc, company) = Describe(exe);
            // Names like "app.musicpresence.desktop" or "GoogleUpdaterTaskUser160.0.8193.0": show the program's own name instead.
            bool cryptic = Cryptic(n) && desc.Length > 0;
            list.Add(new StartupEntry
            {
                Name = cryptic ? desc : n, ValueName = n, Command = cmd, Source = source, Machine = machine, Kind = kind,
                ExePath = exe, Publisher = Join(cryptic ? "" : desc, company), Enabled = ReadEnabled(machine, kind, n),
            });
        }
    }

    static void AddFolder(List<StartupEntry> list, string dir, bool machine, string source)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var f in Directory.GetFiles(dir))
        {
            var fn = Path.GetFileName(f);
            if (fn.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            string cmd = f, exe = f;
            if (f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && ShortcutTarget(f) is { } t)
            {
                exe = t.target;
                cmd = t.args.Length > 0 ? $"\"{t.target}\" {t.args}" : t.target;
            }
            list.Add(new StartupEntry
            {
                Name = Path.GetFileNameWithoutExtension(f), ValueName = fn, Command = cmd, Source = source, Machine = machine,
                Kind = "StartupFolder", ExePath = File.Exists(exe) ? exe : null, Publisher = Join(Describe(exe)), Enabled = ReadEnabled(machine, "StartupFolder", fn),
            });
        }
    }

    /// <summary>Names like "app.musicpresence.desktop", "GoogleUpdaterTaskUser160.0{GUID}" or a user SID read badly; the program's own name is better.</summary>
    static bool Cryptic(string n) =>
        !n.Contains(' ') && (n.Contains('.') || n.Contains('{')) || n.StartsWith("S-1-5-", StringComparison.Ordinal);

    public static bool ReadEnabled(bool machine, string kind, string name)
    {
        try
        {
            using var k = (machine ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(ApprovedBase + kind);
            if (k?.GetValue(name) is byte[] b && b.Length > 0) return (b[0] & 1) == 0; // 02/06 = on, 03/07 = off
        }
        catch { }
        return true;
    }

    public static bool ReadEnabled(StartupEntry e) => e.Kind == "Task" ? TaskEnabled(e.ValueName) : ReadEnabled(e.Machine, e.Kind, e.ValueName);

    // ---- Scheduled tasks that start programs at sign-in or boot (where many updaters hide) ----

    static dynamic TaskService()
    {
        dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        svc.Connect();
        return svc;
    }

    static void AddTasks(List<StartupEntry> list)
    {
        try { WalkTasks(TaskService().GetFolder("\\"), list); } catch { }
    }

    static void WalkTasks(dynamic folder, List<StartupEntry> list)
    {
        string folderPath = folder.Path;
        if (folderPath.StartsWith(@"\Microsoft", StringComparison.OrdinalIgnoreCase)) return;   // Windows' own tasks
        dynamic tasks = folder.GetTasks(1 /* include hidden */);
        for (int i = 1; i <= (int)tasks.Count; i++)
        {
            try
            {
                dynamic t = tasks.Item(i);
                dynamic def = t.Definition;
                string? when = null;
                dynamic triggers = def.Triggers;
                for (int j = 1; j <= (int)triggers.Count; j++)
                {
                    int type = triggers.Item(j).Type;
                    if (type == 9) when = "at sign-in";                     // TASK_TRIGGER_LOGON
                    else if (type == 8 && when == null) when = "at startup";  // TASK_TRIGGER_BOOT
                }
                if (when == null) continue;
                string exe = "", args = "";
                dynamic actions = def.Actions;
                for (int j = 1; j <= (int)actions.Count; j++)
                {
                    dynamic a = actions.Item(j);
                    if ((int)a.Type == 0) { exe = a.Path ?? ""; args = a.Arguments ?? ""; break; }   // TASK_ACTION_EXEC
                }
                var exePath = ExeFrom(exe.StartsWith('"') ? exe : $"\"{exe.Trim()}\"");
                string name = t.Name;
                var (desc, company) = Describe(exePath);
                bool useDesc = Cryptic(name) && desc.Length > 0;
                list.Add(new StartupEntry
                {
                    Name = useDesc ? desc : name, ValueName = t.Path, Command = $"{exe} {args}".Trim(), Source = $"Scheduled task, {when}",
                    Machine = false, Kind = "Task", ExePath = exePath, Publisher = Join(useDesc ? "" : desc, company), Enabled = t.Enabled,
                });
            }
            catch { }
        }
        dynamic folders = folder.GetFolders(0);
        for (int i = 1; i <= (int)folders.Count; i++) WalkTasks(folders.Item(i), list);
    }

    static bool TaskEnabled(string path)
    {
        try { return TaskService().GetFolder("\\").GetTask(path).Enabled; } catch { return true; }
    }

    /// <summary>Turns a scheduled task on or off. Throws when Windows needs admin rights for that task.</summary>
    public static void SetTask(string path, bool on)
    {
        dynamic task = TaskService().GetFolder("\\").GetTask(path);
        task.Enabled = on;
    }

    public static void Set(bool machine, string kind, string name, bool on)
    {
        using var k = (machine ? Registry.LocalMachine : Registry.CurrentUser).CreateSubKey(ApprovedBase + kind, true);
        var data = new byte[12];
        data[0] = on ? (byte)2 : (byte)3;
        if (!on) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
        k.SetValue(name, data, RegistryValueKind.Binary);
    }

    public static bool TrySet(StartupEntry e, bool on)
    {
        try
        {
            if (e.Kind == "Task") SetTask(e.ValueName, on);
            else Set(e.Machine, e.Kind, e.ValueName, on);
            return true;
        }
        catch { return false; }
    }

    static string? ExeFrom(string cmd)
    {
        var c = Environment.ExpandEnvironmentVariables(cmd).Trim();
        string path;
        if (c.StartsWith('"')) { int end = c.IndexOf('"', 1); path = end > 0 ? c[1..end] : c.Trim('"'); }
        else { int i = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); path = i > 0 ? c[..(i + 4)] : c.Split(' ')[0]; }
        return File.Exists(path) ? path : null;
    }

    static (string desc, string company) Describe(string? exe)
    {
        if (exe == null || !File.Exists(exe) || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return ("", "");
        try
        {
            var v = FileVersionInfo.GetVersionInfo(exe);
            return (v.FileDescription?.Trim() ?? "", v.CompanyName?.Trim() ?? "");
        }
        catch { return ("", ""); }
    }

    static string Join((string a, string b) p) => Join(p.a, p.b);
    static string Join(string a, string b) =>
        string.Join(". ", new[] { a, b }.Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));

    static (string target, string args)? ShortcutTarget(string lnk)
    {
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return null;
            dynamic sh = Activator.CreateInstance(t)!;
            dynamic sc = sh.CreateShortcut(lnk);
            string target = sc.TargetPath ?? "";
            string args = sc.Arguments ?? "";
            Marshal.FinalReleaseComObject(sc); Marshal.FinalReleaseComObject(sh);
            return target.Length == 0 ? null : (target, args);
        }
        catch { return null; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO
    {
        public IntPtr hIcon; public int iIcon; public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path, uint attr, ref SHFILEINFO info, uint size, uint flags);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr h);

    public static ImageSource? IconFor(string? path)
    {
        if (path == null || !File.Exists(path)) return null;
        var info = new SHFILEINFO();
        SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), 0x100 /* SHGFI_ICON | SHGFI_LARGEICON */);
        if (info.hIcon == IntPtr.Zero) return null;
        try
        {
            var src = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        catch { return null; }
        finally { DestroyIcon(info.hIcon); }
    }
}
