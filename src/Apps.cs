using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Sweep;

public enum CloseStyle { None, Windows, WindowsThenKill, Kill, SteamShutdown }

/// <summary>How to start an app again after cleaning. Exe null = the app's own main exe.</summary>
public sealed record Reopen(string? Exe, string Args);

/// <summary>Closes an app so its cache can be cleaned, then starts it again. Synchronous: call it off the UI thread.</summary>
public static class AppCloser
{
    public sealed record Closed(string? Exe, bool HadWindows);

    public static bool IsRunning(CleanItem item) => item.CloseFirst.Any(n => { var p = Process.GetProcessesByName(n); bool r = p.Length > 0; foreach (var x in p) x.Dispose(); return r; });

    public static (Closed? closed, string? error) Close(CleanItem item)
    {
        string label = item.CloseFirstLabel ?? item.CloseFirst.FirstOrDefault() ?? "the app";
        var procs = item.CloseFirst.SelectMany(Process.GetProcessesByName).ToList();
        if (procs.Count == 0) return (new Closed(null, false), null);
        if (item.Close == CloseStyle.None) return (null, $"{label} is running. Close it to clean this.");

        string? exe = MainExe(item);
        var pids = procs.Select(p => p.Id).ToHashSet();
        foreach (var p in procs) p.Dispose();
        var windows = VisibleWindows(pids);
        bool hadWindows = windows.Count > 0;

        switch (item.Close)
        {
            case CloseStyle.SteamShutdown when exe != null:
                using (Process.Start(new ProcessStartInfo(exe, "-shutdown") { UseShellExecute = false })) { }
                break;
            case CloseStyle.Windows or CloseStyle.WindowsThenKill:
                foreach (var h in windows) PostMessage(h, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
                break;
        }
        WaitExit(item, item.Close switch { CloseStyle.SteamShutdown => 60, CloseStyle.Windows => 20, CloseStyle.WindowsThenKill => 15, _ => 0 });

        if (IsRunning(item))
        {
            if (item.Close == CloseStyle.Windows)
                return (null, $"{label} did not close (it may be asking to save something). Close it yourself, then scan again.");
            KillAll(item);
            WaitExit(item, 10);
        }
        return IsRunning(item) ? (null, $"Could not close {label}.") : (new Closed(exe, hadWindows), null);
    }

    /// <summary>Starts the app again if it had windows open, or always for tray apps such as Steam and Discord.</summary>
    public static bool ReopenApp(CleanItem item, Closed c)
    {
        if (item.ReopenWith == null || !(c.HadWindows || item.ReopenAlways)) return false;
        var exe = item.ReopenWith.Exe ?? c.Exe;
        if (exe == null || !File.Exists(exe)) return false;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, item.ReopenWith.Args) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
            return true;
        }
        catch { return false; }
    }

    /// <summary>Cleans items; for an app that is open, closes it once for all its items, cleans, then reopens it.</summary>
    public static List<CleanResult> CloseCleanReopen(IEnumerable<CleanItem> items)
    {
        var results = new List<CleanResult>();
        foreach (var g in items.GroupBy(i => i.CloseFirst.FirstOrDefault() ?? i.Id))
        {
            var first = g.First();
            if (first.Close == CloseStyle.None || !IsRunning(first)) { results.AddRange(g.Select(Engine.SafeClean)); continue; }
            var (closed, error) = Close(first);
            if (closed == null) { results.AddRange(g.Select(i => new CleanResult { Id = i.Id, Skipped = true, Note = error })); continue; }
            var rs = g.Select(Engine.SafeClean).ToList();
            if (ReopenApp(first, closed))
                foreach (var r in rs.Where(r => !r.Skipped))
                    r.Note = (r.Note ?? $"Freed {Fmt.Bytes(r.Freed)}.") + $" {first.CloseFirstLabel} was opened again.";
            results.AddRange(rs);
        }
        return results;
    }

    static string? MainExe(CleanItem item)
    {
        foreach (var name in item.CloseFirst)
            foreach (var p in Process.GetProcessesByName(name))
                using (p)
                    try { if (p.MainModule?.FileName is { } f) return f; } catch { }
        return null;
    }

    static void WaitExit(CleanItem item, int seconds)
    {
        for (int i = 0; i < seconds * 4 && IsRunning(item); i++) Thread.Sleep(250);
    }

    static void KillAll(CleanItem item)
    {
        foreach (var name in item.CloseFirst)
            foreach (var p in Process.GetProcessesByName(name))
                using (p) try { p.Kill(entireProcessTree: true); } catch { }
    }

    delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

    public static bool HasVisibleWindow(string processName)
    {
        var procs = Process.GetProcessesByName(processName);
        var pids = procs.Select(p => p.Id).ToHashSet();
        foreach (var p in procs) p.Dispose();
        return VisibleWindows(pids).Count > 0;
    }

    static List<IntPtr> VisibleWindows(HashSet<int> pids)
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            // Main windows: unowned, or owned by a hidden window (how WPF and many tray apps keep off the taskbar).
            var owner = GetWindow(h, 4 /* GW_OWNER */);
            if (IsWindowVisible(h) && (owner == IntPtr.Zero || !IsWindowVisible(owner)) && GetWindowTextLength(h) > 0)
            {
                GetWindowThreadProcessId(h, out int pid);
                if (pids.Contains(pid)) list.Add(h);
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }
}

/// <summary>Runs a console tool with no window and returns its exit code and output.</summary>
public static class Hidden
{
    public static (int code, string output) Run(string exe, string args, int timeoutSeconds)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutSeconds * 1000))
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            return (-1, "timed out");
        }
        return (p.ExitCode, o.Result + e.Result);
    }
}
