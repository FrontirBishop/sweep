using System.Runtime.InteropServices;

namespace Sweep;

public sealed class BrokenShortcut
{
    public required string Lnk { get; init; }
    public required string Target { get; init; }
    public string? Fix { get; init; }
    public string? Suggestion { get; set; }   // a file with the same name found elsewhere: offered, never applied on its own
    public string Name => Path.GetFileNameWithoutExtension(Lnk);
    public string Where => Path.GetDirectoryName(Lnk) ?? "";
    public System.Windows.Visibility SuggestionVisibility => Suggestion == null ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
}

/// <summary>Finds shortcuts (Start menu, desktop, taskbar, startup) and points them at moved files.</summary>
public static class Shortcuts
{
    static IEnumerable<string> Folders()
    {
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string[] dirs =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            Path.Combine(roaming, @"Microsoft\Internet Explorer\Quick Launch"),   // includes taskbar pins
        ];
        return dirs.Where(d => d.Length > 0 && Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    static readonly EnumerationOptions Deep = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    public static IEnumerable<string> AllShortcuts()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in Folders())
        {
            string[] files;
            try { files = Directory.GetFiles(d, "*.lnk", Deep); } catch { continue; }
            foreach (var f in files) if (seen.Add(f)) yield return f;
        }
    }

    static bool Under(string? path, string folder) =>
        !string.IsNullOrEmpty(path) && (path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase));

    static dynamic Shell() => Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;

    /// <summary>Points every shortcut that leads into <paramref name="from"/> at the same place under <paramref name="to"/>. Returns the shortcuts changed.</summary>
    public static List<string> Redirect(string from, string to)
    {
        var changed = new List<string>();
        dynamic sh = Shell();
        foreach (var lnk in AllShortcuts())
        {
            try
            {
                dynamic sc = sh.CreateShortcut(lnk);
                string target = sc.TargetPath ?? "", wd = sc.WorkingDirectory ?? "", icon = sc.IconLocation ?? "";
                bool hit = false;
                if (Under(target, from)) { sc.TargetPath = to + target[from.Length..]; hit = true; }
                if (Under(wd, from)) { sc.WorkingDirectory = to + wd[from.Length..]; hit = true; }
                if (Under(icon, from)) { sc.IconLocation = to + icon[from.Length..]; hit = true; }
                if (hit) { sc.Save(); changed.Add(lnk); }   // all-users shortcuts need admin; the old-place link keeps those working anyway
                Marshal.FinalReleaseComObject(sc);
            }
            catch { }
        }
        Marshal.FinalReleaseComObject(sh);
        return changed;
    }

    /// <summary>Shortcuts whose target is gone, with a fix where Sweep can find where it went.</summary>
    public static List<BrokenShortcut> FindBroken()
    {
        var moves = Mover.History();
        var fixed_ = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed).Select(d => d.Name).ToList();
        var list = new List<BrokenShortcut>();
        dynamic sh = Shell();
        foreach (var lnk in AllShortcuts())
        {
            try
            {
                dynamic sc = sh.CreateShortcut(lnk);
                string target = sc.TargetPath ?? "";
                Marshal.FinalReleaseComObject(sc);
                if (target.Length < 4 || target[1] != ':' || File.Exists(target) || Directory.Exists(target)) continue;
                var root = Path.GetPathRoot(target)!;
                if (!fixed_.Contains(root, StringComparer.OrdinalIgnoreCase)) continue;   // USB stick or network drive not plugged in: not broken
                list.Add(new BrokenShortcut { Lnk = lnk, Target = target, Fix = FindNewHome(target, moves, fixed_) });
            }
            catch { }
        }
        Marshal.FinalReleaseComObject(sh);
        return list;
    }

    static string? FindNewHome(string target, List<MoveRecord> moves, List<string> drives)
    {
        bool Exists(string p) => File.Exists(p) || Directory.Exists(p);
        foreach (var m in moves)
            if (Under(target, m.From) && Exists(m.To + target[m.From.Length..])) return m.To + target[m.From.Length..];
        string rest = target[3..];
        foreach (var d in drives)
        {
            if (Exists(d + rest)) return d + rest;                                                  // same path, other drive
            var moved = Path.Combine(d, $"Moved from {target[0]}", rest);
            if (Exists(moved)) return moved;                                                         // moved by Sweep earlier
        }
        foreach (var (a, b) in new[] { (@"\Program Files\", @"\Program Files (x86)\"), (@"\Program Files (x86)\", @"\Program Files\") })
            if (target.Contains(a, StringComparison.OrdinalIgnoreCase))
            {
                var alt = target.Replace(a, b, StringComparison.OrdinalIgnoreCase);
                if (Exists(alt)) return alt;
            }
        return null;
    }

    static readonly string[] NoSearch = ["node_modules", ".git", "$Recycle.Bin", "System Volume Information", "Windows", "WinSxS", "obj", "__pycache__"];

    /// <summary>For broken shortcuts Sweep cannot fix for certain, looks for a file with the same name in the usual places and suggests the best match.</summary>
    public static void Suggest(List<BrokenShortcut> broken)
    {
        var open = broken.Where(b => b.Fix == null).ToList();
        if (open.Count == 0) return;
        var names = open.Select(b => Path.GetFileName(b.Target)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var installLike = new[]
        {
            Path.Combine(home, "Downloads"), Path.Combine(home, "Desktop"), Path.Combine(home, "Documents"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        };
        var roots = installLike.Select(r => (r, preferred: true))
            .Concat(DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed).Select(d => (d.Name, preferred: false)));
        var hits = new List<(string path, bool preferred)>();
        foreach (var (root, preferred) in roots)
        {
            if (!Directory.Exists(root)) continue;
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, MaxRecursionDepth = 4 };
            var en = new System.IO.Enumeration.FileSystemEnumerable<string>(root, (ref System.IO.Enumeration.FileSystemEntry e) => e.ToFullPath(), opts)
            {
                ShouldIncludePredicate = (ref System.IO.Enumeration.FileSystemEntry e) => !e.IsDirectory && names.Contains(e.FileName.ToString()),
                ShouldRecursePredicate = (ref System.IO.Enumeration.FileSystemEntry e) =>
                {
                    var dir = e.FileName.ToString();
                    return !NoSearch.Any(n => dir.Equals(n, StringComparison.OrdinalIgnoreCase));
                },
            };
            try { foreach (var p in en) hits.Add((p, preferred)); } catch { }
        }
        foreach (var b in open)
        {
            string name = Path.GetFileName(b.Target), oldParent = Path.GetFileName(Path.GetDirectoryName(b.Target) ?? "");
            b.Suggestion = hits.Where(h => Path.GetFileName(h.path).Equals(name, StringComparison.OrdinalIgnoreCase))
                .GroupBy(h => h.path, StringComparer.OrdinalIgnoreCase).Select(g => (path: g.Key, preferred: g.Any(x => x.preferred)))
                .OrderByDescending(h => Path.GetFileName(Path.GetDirectoryName(h.path) ?? "").Equals(oldParent, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(h => h.preferred)
                .ThenByDescending(h => File.GetLastWriteTimeUtc(h.path))
                .Select(h => h.path).FirstOrDefault();
        }
    }

    /// <summary>Applies the fixes found. Returns how many shortcuts now work.</summary>
    public static int Repair(IEnumerable<BrokenShortcut> broken)
    {
        int n = 0;
        dynamic sh = Shell();
        foreach (var b in broken.Where(b => b.Fix != null))
        {
            try
            {
                dynamic sc = sh.CreateShortcut(b.Lnk);
                string oldDir = Path.GetDirectoryName(b.Target) ?? "", newDir = Path.GetDirectoryName(b.Fix!) ?? "";
                sc.TargetPath = b.Fix;
                string wd = sc.WorkingDirectory ?? "";
                if (Under(wd, oldDir)) sc.WorkingDirectory = newDir + wd[oldDir.Length..];
                string icon = sc.IconLocation ?? "";
                if (Under(icon, oldDir)) sc.IconLocation = newDir + icon[oldDir.Length..];
                sc.Save();
                Marshal.FinalReleaseComObject(sc);
                n++;
            }
            catch { }
        }
        Marshal.FinalReleaseComObject(sh);
        if (n > 0) Log.Write($"Shortcuts: pointed {n} broken shortcut(s) at where their files went");
        return n;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT { public IntPtr hwnd; public uint wFunc; public string pFrom; public string? pTo; public ushort fFlags; public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string? lpszProgressTitle; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperationW(ref SHFILEOPSTRUCT op);

    /// <summary>Sends shortcuts that lead nowhere to the Recycle Bin (they can be restored from there).</summary>
    public static int Recycle(IEnumerable<BrokenShortcut> broken)
    {
        int n = 0;
        foreach (var b in broken.Where(b => b.Fix == null))
        {
            var op = new SHFILEOPSTRUCT { wFunc = 3 /* FO_DELETE */, pFrom = b.Lnk + "\0\0", fFlags = 0x0040 | 0x0010 | 0x0004 | 0x0400 /* undo, no confirm, silent, no error UI */ };
            if (SHFileOperationW(ref op) == 0 && !File.Exists(b.Lnk)) n++;
        }
        if (n > 0) Log.Write($"Shortcuts: moved {n} broken shortcut(s) to the Recycle Bin");
        return n;
    }
}
