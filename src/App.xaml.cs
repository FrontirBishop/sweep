using System.Windows;

namespace Sweep;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, x) =>
        {
            Log.Write("Error: " + x.Exception);
            MessageBox.Show(x.Exception.Message, "Sweep hit a problem", MessageBoxButton.OK, MessageBoxImage.Warning);
            x.Handled = true;
        };

        var a = e.Args;
        int code = -1;
        try
        {
            if (a.Length >= 1 && a[0] == "--auto") code = Headless.Auto();
            else if (a.Length >= 3 && a[0] == "--clean") code = Headless.Clean(a[1], a[2], a.Contains("--close-apps"));
            else if (a.Length >= 3 && a[0] == "--task") code = Headless.ToggleTask(a);
            else if (a.Length >= 3 && a[0] == "--moves") code = Headless.Moves(a[1], a[2]);
            else if (a.Length >= 2 && a[0] == "--fix-shortcuts") code = Headless.FixShortcuts(a[1]);
            else if (a.Length >= 5 && a[0] == "--startup") code = Headless.Startup(a);
            else if (a.Length >= 2 && a[0] == "--selftest") code = Headless.SelfTest(a[1]);
            else if (a.Length >= 1 && a[0] == "--add-to-start") code = Headless.AddToStart();
            else if (a.Length >= 2 && a[0] == "--schedule") code = Schedule.Set(a[1] == "on") is { } err ? Fail(err) : 0;
        }
        catch (Exception ex)
        {
            Log.Write($"Error in {string.Join(' ', a)}: {ex}");
            code = 1;
        }
        if (code >= 0) { Shutdown(code); return; }

        // --snapshot renders each tab of this PC to PNG; --demo does the same with made-up example data (for the README).
        bool shots = a.Length >= 2 && a[0] is "--snapshot" or "--demo";
        Demo.On = shots && a[0] == "--demo";
        if (shots && a.Length >= 3) ThemeMode = a[2] == "light" ? ThemeMode.Light : ThemeMode.Dark;
        var w = new MainWindow(shots ? a[1] : null);
        MainWindow = w;
        w.Show();
    }

    static int Fail(string message) { Log.Write(message); return 1; }
}
