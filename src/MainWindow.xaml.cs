using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Sweep;

public enum Tone { Neutral, Good, Warn, Bad }

public sealed class CleanRow(CleanItem item, bool on) : Notify
{
    public CleanItem Item { get; } = item;
    public string Name => Item.Name;
    public string Description => Item.Description;
    public Visibility AdminVisibility => Item.NeedsAdmin && !Engine.IsAdmin ? Visibility.Visible : Visibility.Collapsed;

    bool isChecked = on; public bool IsChecked { get => isChecked; set => Set(ref isChecked, value); }
    long bytes; public long Bytes { get => bytes; set => Set(ref bytes, value); }
    string sizeText = "…"; public string SizeText { get => sizeText; set => Set(ref sizeText, value); }
    string? status; public string? Status { get => status; set { if (Set(ref status, value)) Raise(nameof(StatusVisibility)); } }
    public Visibility StatusVisibility => string.IsNullOrEmpty(status) ? Visibility.Collapsed : Visibility.Visible;
    Brush? statusBrush; public Brush? StatusBrush { get => statusBrush; set => Set(ref statusBrush, value); }
    string? closeText; public string? CloseText { get => closeText; set { if (Set(ref closeText, value)) Raise(nameof(CloseVisibility)); } }
    public Visibility CloseVisibility => string.IsNullOrEmpty(closeText) ? Visibility.Collapsed : Visibility.Visible;
}

public sealed class CleanGroup
{
    public required string Name { get; init; }
    public ObservableCollection<CleanRow> Rows { get; } = [];
}

public partial class MainWindow : Window
{
    readonly ObservableCollection<CleanGroup> groups = [];
    readonly List<CleanRow> rows = [];
    readonly ObservableCollection<StartupEntry> startup = [];
    readonly ObservableCollection<UpdateRow> updates = [];
    readonly Settings settings = Demo.On ? new() : Settings.Load();
    readonly string? snapshotDir;
    Task? updatesTask;
    string? updatesError;
    bool busy, updating;
    string? doneNote;
    long sessionFreed;

    public MainWindow(string? snapshotDir = null)
    {
        this.snapshotDir = snapshotDir;
        InitializeComponent();
        if (snapshotDir != null)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -30000; Top = -30000; ShowActivated = false; ShowInTaskbar = false;
        }
        CleanGroups.ItemsSource = groups;
        StartupList.ItemsSource = startup;
        UpdateList.ItemsSource = updates;
        BuildCleanRows();
        Loaded += OnLoaded;
        Closing += (_, _) => { if (snapshotDir == null) settings.Save(); };
    }

    async void OnLoaded(object sender, RoutedEventArgs e)
    {
        RefreshDrive();
        WeeklyBox.IsChecked = !Demo.On && Schedule.Exists();
        LoadStartup();
        await ScanAsync(clearStatus: true);
        if (snapshotDir != null) await SnapshotAsync(snapshotDir);
    }

    Brush ToneBrush(Tone t) => TryFindResource(t switch
    {
        Tone.Good => "SystemFillColorSuccessBrush",
        Tone.Warn => "SystemFillColorCautionBrush",
        Tone.Bad => "SystemFillColorCriticalBrush",
        _ => "TextFillColorSecondaryBrush",
    }) as Brush ?? Brushes.Gray;

    void SetStatus(CleanRow r, string? text, Tone t = Tone.Neutral) { r.Status = text; r.StatusBrush = ToneBrush(t); }

    void RefreshDrive()
    {
        try
        {
            var d = DriveFacts.Get(Path.GetPathRoot(Environment.SystemDirectory)!);
            DriveText.Text = $"{d.Name.TrimEnd('\\')}  {Fmt.Bytes(d.AvailableFreeSpace)} free of {Fmt.Bytes(d.TotalSize)}";
            DriveBar.Value = 100.0 * (d.TotalSize - d.AvailableFreeSpace) / d.TotalSize;
        }
        catch { DriveText.Text = ""; }
    }

    void SetBusy(bool on)
    {
        busy = on;
        CleanButton.IsEnabled = !on && rows.Any(r => r.IsChecked);
        ScanButton.IsEnabled = !on;
    }

    // ---- Clean ----------------------------------------------------------------------------

    void BuildCleanRows()
    {
        foreach (var item in Catalog.Build().Where(i => Demo.On ? Demo.Shows(i) : i.Present))
        {
            var row = new CleanRow(item, settings.IsOn(item));
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(CleanRow.IsChecked)) return;
                settings.Choices[row.Item.Id] = row.IsChecked;
                UpdateCleanSummary();
            };
            rows.Add(row);
            var g = groups.FirstOrDefault(x => x.Name == item.Group);
            if (g == null) { g = new CleanGroup { Name = item.Group }; groups.Add(g); }
            g.Rows.Add(row);
        }
    }

    async Task ScanAsync(bool clearStatus)
    {
        SetBusy(true);
        CleanSummary.Text = "Looking for things to clean…";
        foreach (var r in rows) { r.SizeText = "…"; if (clearStatus) SetStatus(r, null); }
        if (Demo.On)
            foreach (var r in rows) ApplyScan(r, Demo.Scan(r.Item), Demo.IsOpen(r.Item) ? "open" : null, clearStatus, Demo.IsOpen(r.Item));
        else await Task.Run(() => Parallel.ForEach(rows, new ParallelOptions { MaxDegreeOfParallelism = 4 }, r =>
        {
            ScanResult res;
            try { res = Engine.Scan(r.Item); } catch (Exception ex) { res = new ScanResult(0, 0, false, ex.Message); }
            var block = Engine.Blocker(r.Item);
            Dispatcher.Invoke(() => ApplyScan(r, res, block, clearStatus));
        }));
        SetBusy(false);
        UpdateCleanSummary();
    }

    void ApplyScan(CleanRow r, ScanResult res, string? block, bool setStatus, bool? appIsOpen = null)
    {
        r.Bytes = res.Bytes;
        r.SizeText = r.Item.NoSpace ? "—" : res.Denied && res.Bytes == 0 ? "?" : Fmt.Bytes(res.Bytes);
        bool appOpen = appIsOpen ?? (block != null && r.Item.Close != CloseStyle.None && AppCloser.IsRunning(r.Item));
        r.CloseText = appOpen ? $"Close {r.Item.CloseFirstLabel} and clean" : null;
        if (!setStatus) return;
        if (res.Error != null) SetStatus(r, "Could not check: " + res.Error, Tone.Bad);
        else if (block != null) SetStatus(r, appOpen ? $"{r.Item.CloseFirstLabel} is open, so this is skipped. Sweep can close it, clean, and open it again." : block, Tone.Warn);
        else if (res.Denied && res.Bytes == 0 && r.Item.UnknownSizeNote != null) SetStatus(r, r.Item.UnknownSizeNote);
        else if (res.Denied && r.Item.NeedsAdmin && !Engine.IsAdmin)
            SetStatus(r, res.Bytes == 0 ? "Windows only lets admins look inside, so the size shows after cleaning."
                                         : "Part of this is admin-only, so the real size may be larger.");
    }

    void UpdateCleanSummary()
    {
        if (busy) return;
        var on = rows.Where(r => r.IsChecked).ToList();
        string ready = on.Count == 0
            ? "Tick what you want cleaned."
            : $"Ready to free about {Fmt.Bytes(on.Sum(r => r.Bytes))}." +
              (!Engine.IsAdmin && on.Any(r => r.Item.NeedsAdmin) ? " Windows will ask once for admin permission." : "");
        CleanSummary.Text = doneNote == null ? ready : $"{doneNote} {ready}";
        CleanButton.IsEnabled = on.Count > 0;
    }

    async void Scan_Click(object sender, RoutedEventArgs e)
    {
        doneNote = null;
        RefreshDrive();
        await ScanAsync(clearStatus: true);
    }

    async void Clean_Click(object sender, RoutedEventArgs e)
    {
        var chosen = rows.Where(r => r.IsChecked).ToList();
        if (chosen.Count == 0 || busy) return;
        await CleanRowsAsync(chosen);
        await ScanAsync(clearStatus: false);
    }

    /// <summary>Cleans the given rows (admin ones through one UAC prompt). Returns bytes freed.</summary>
    async Task<long> CleanRowsAsync(List<CleanRow> chosen)
    {
        if (snapshotDir == null) settings.Save();
        SetBusy(true);
        CleanSummary.Text = "Cleaning…";
        foreach (var r in chosen) SetStatus(r, "Waiting…");

        var here = chosen.Where(r => !r.Item.NeedsAdmin || Engine.IsAdmin).ToList();
        var admin = chosen.Except(here).ToList();
        var results = new List<CleanResult>();

        await Task.Run(() =>
        {
            foreach (var r in here)
            {
                Dispatcher.Invoke(() => SetStatus(r, "Cleaning…"));
                var res = Engine.SafeClean(r.Item);
                lock (results) results.Add(res);
                Dispatcher.Invoke(() => ApplyClean(r, res));
            }
        });

        if (admin.Count > 0)
        {
            foreach (var r in admin) SetStatus(r, "Waiting for admin permission…");
            var list = await Elevated.CleanAsync(admin.Select(r => r.Item.Id).ToList());
            foreach (var r in admin)
            {
                var res = list?.FirstOrDefault(x => x.Id == r.Item.Id) ?? new CleanResult
                {
                    Id = r.Item.Id, Skipped = true,
                    Note = list == null ? "Skipped: admin permission was not given." : "Skipped: the admin helper did not report back.",
                };
                results.Add(res);
                ApplyClean(r, res);
            }
        }

        long freed = results.Sum(x => x.Freed);
        int skipped = results.Count(x => x.Skipped);
        sessionFreed += freed;
        FreedText.Text = sessionFreed > 0 ? $"+{Fmt.Bytes(sessionFreed)} freed" : "";
        doneNote = $"Freed {Fmt.Bytes(freed)}." + (skipped > 0 ? $" {skipped} skipped (see the notes)." : "");
        Log.Write($"Clean: freed {Fmt.Bytes(freed)}. " + string.Join("; ", results.Select(x => $"{x.Id} {(x.Skipped ? "skipped (" + x.Note + ")" : Fmt.Bytes(x.Freed))}")));
        RefreshDrive();
        SetBusy(false);
        return freed;
    }

    /// <summary>Closes the app this row is waiting on, cleans every ticked row for that app (plus this one), then reopens it.</summary>
    async void CloseAndClean_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CleanRow row || busy) return;
        string app = row.Item.CloseFirst.FirstOrDefault() ?? "";
        var group = rows.Where(r => r == row || r.IsChecked && r.Item.CloseFirst.FirstOrDefault() == app).ToList();
        SetBusy(true);
        foreach (var r in group) { r.CloseText = null; SetStatus(r, $"Closing {row.Item.CloseFirstLabel}…"); }
        var results = await Task.Run(() => AppCloser.CloseCleanReopen(group.Select(r => r.Item)));
        foreach (var r in group) if (results.FirstOrDefault(x => x.Id == r.Item.Id) is { } res) ApplyClean(r, res);
        long freed = results.Sum(x => x.Freed);
        sessionFreed += freed;
        FreedText.Text = sessionFreed > 0 ? $"+{Fmt.Bytes(sessionFreed)} freed" : "";
        doneNote = $"Freed {Fmt.Bytes(freed)}.";
        Log.Write($"Close and clean ({row.Item.CloseFirstLabel}): " + string.Join("; ", results.Select(x => $"{x.Id} {(x.Skipped ? "skipped (" + x.Note + ")" : Fmt.Bytes(x.Freed))}")));
        RefreshDrive();
        SetBusy(false);
        await ScanAsync(clearStatus: false);
    }

    void ApplyClean(CleanRow r, CleanResult res)
    {
        if (res.Skipped) SetStatus(r, res.Note, Tone.Warn);
        else if (r.Item.NoSpace) SetStatus(r, res.Note ?? "Done.", Tone.Good);
        else if (res.Failed > 0) SetStatus(r, $"Freed {Fmt.Bytes(res.Freed)}. {res.Failed:N0} file(s) in use were left alone.", Tone.Good);
        else SetStatus(r, res.Note ?? $"Freed {Fmt.Bytes(res.Freed)}.", Tone.Good);
    }

    void WeeklyBox_Click(object sender, RoutedEventArgs e)
    {
        settings.Save();
        var err = Schedule.Set(WeeklyBox.IsChecked == true);
        WeeklyBox.IsChecked = Schedule.Exists();
        if (err != null) CleanSummary.Text = err;
        Log.Write($"Weekly clean {(WeeklyBox.IsChecked == true ? "on" : "off")}{(err != null ? ": " + err : "")}");
    }

    // ---- Startup --------------------------------------------------------------------------

    void LoadStartup()
    {
        startup.Clear();
        foreach (var en in Demo.On ? Demo.Startup() : StartupManager.Load()) startup.Add(en);
        UpdateStartupSummary();
    }

    void UpdateStartupSummary()
    {
        int on = startup.Count(x => x.Enabled);
        StartupSummary.Text = $"{on} of {startup.Count} programs start with Windows. Switching one off only stops it starting; nothing is uninstalled. Task Manager shows the same switches.";
    }

    async void StartupSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox cb || cb.DataContext is not StartupEntry en) return;
        bool want = cb.IsChecked == true;
        cb.IsEnabled = false;
        bool ok = en.Kind == "Task"
            ? StartupManager.TrySet(en, want) || await Elevated.TaskAsync(en, want)   // tasks made by installers need admin
            : en.Machine && !Engine.IsAdmin ? await Elevated.StartupAsync(en, want) : StartupManager.TrySet(en, want);
        en.Enabled = StartupManager.ReadEnabled(en);          // the registry is the truth
        cb.SetCurrentValue(ToggleButton.IsCheckedProperty, en.Enabled);
        cb.IsEnabled = true;
        UpdateStartupSummary();
        Log.Write($"Startup: {en.Name} ({en.Source}) is now {(en.Enabled ? "on" : "off")}{(ok ? "" : ", change was not applied")}");
    }

    void Uninstall_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true })?.Dispose();

    // ---- Updates --------------------------------------------------------------------------

    void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != Tabs) return;
        if (Tabs.SelectedItem == UpdatesTab && updatesTask == null) updatesTask = CheckUpdatesAsync();
        if (Tabs.SelectedItem == SpaceTab && spaceTask == null) StartSpaceScan();
        if (Tabs.SelectedItem == StorageTab && !storageOpened) OpenStorage();
    }

    // ---- Space: what is using the disk ---------------------------------------------------

    SpaceScan? space;
    Task? spaceTask;
    CancellationTokenSource? spaceCts;
    DirNode? current;
    bool drivesLoaded;

    void LoadDrives()
    {
        if (drivesLoaded) return;
        drivesLoaded = true;
        var sys = Path.GetPathRoot(Environment.SystemDirectory)!;
        foreach (var d in DriveFacts.Fixed())
            DriveBox.Items.Add(new ComboBoxItem { Content = $"{d.Name.TrimEnd('\\')}  {Fmt.Bytes(d.TotalSize - d.AvailableFreeSpace)} used", Tag = d.Name });
        DriveBox.SelectedItem = DriveBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == sys) ?? DriveBox.Items.Cast<ComboBoxItem>().FirstOrDefault();
    }

    bool suppressDriveBox;

    void DriveBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (spaceTask != null && !suppressDriveBox) StartSpaceScan();   // only once the tab has been opened
    }

    void SpaceScan_Click(object sender, RoutedEventArgs e) => StartSpaceScan();

    /// <summary>Scans a drive (the one picked on the Space tab, or <paramref name="rootOverride"/>). Space and Storage share the result.</summary>
    void StartSpaceScan(string? rootOverride = null)
    {
        LoadDrives();
        if (rootOverride != null)
        {
            suppressDriveBox = true;
            DriveBox.SelectedItem = DriveBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => ((string)i.Tag).Equals(rootOverride, StringComparison.OrdinalIgnoreCase)) ?? DriveBox.SelectedItem;
            suppressDriveBox = false;
        }
        if (DriveBox.SelectedItem is not ComboBoxItem { Tag: string root }) return;
        if (storageOpened) MoveSummary.Text = $"Measuring {root.TrimEnd('\\')} to find what can move (needed once, about a minute)…";
        spaceCts?.Cancel();
        spaceCts = new CancellationTokenSource();
        var cts = spaceCts;
        var scan = Demo.On ? Demo.Space(root, out var task) : SpaceScan.Start(root, cts.Token, out task);
        space = scan; current = null;
        SpaceList.ItemsSource = null;
        SpacePath.Text = root;
        UpButton.IsEnabled = false;
        var sw = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) => SpaceSummary.Text = $"Reading {root.TrimEnd('\\')}… {scan.Files:N0} files, {Fmt.Bytes(scan.Progress)} so far";
        timer.Start();
        spaceTask = task.ContinueWith(t =>
        {
            timer.Stop();
            if (cts.IsCancellationRequested || space != scan) return;
            var d = DriveFacts.Get(root);
            long used = d.TotalSize - d.AvailableFreeSpace;
            long hidden = used - scan.Scanned;
            SpaceSummary.Text = $"{Fmt.Bytes(used)} used. Read {scan.Files:N0} files in {(Demo.On ? 41 : sw.Elapsed.TotalSeconds):0} s." +
                (hidden > (1L << 30) ? $" About {Fmt.Bytes(hidden)} sits where only Windows can look (restore points, system folders)." : "");
            ShowNode(scan.Root);
            if (storageOpened) _ = RefreshMovesAsync();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    void ShowNode(DirNode node)
    {
        current = node;
        FoldersView.IsChecked = true;
        SpacePath.Text = node.FullPath;
        UpButton.IsEnabled = node.Parent != null;
        double total = Math.Max(1, node.Size);
        var list = node.Dirs.Select(d => new SpaceRow
        {
            Name = d.Name, FullPath = d.FullPath, Size = d.Size, Percent = 100.0 * d.Size / total, IsDir = true, Node = d,
            Detail = d.Unreadable ? "Windows would not let Sweep look inside" : $"{d.TotalFiles:N0} files",
        }).ToList();
        list.AddRange(node.TopFiles.Select(f => new SpaceRow { Name = f.Name, FullPath = Path.Combine(node.FullPath, f.Name), Size = f.Size, Percent = 100.0 * f.Size / total }));
        long rest = node.FilesSize - node.TopFiles.Sum(f => f.Size);
        int restCount = node.FileCount - node.TopFiles.Count;
        if (restCount > 0)
            list.Add(new SpaceRow { Name = restCount == 1 ? "1 smaller file in this folder" : $"{restCount:N0} smaller files in this folder", FullPath = node.FullPath, Size = rest, Percent = 100.0 * rest / total, IsAggregate = true });
        SpaceList.ItemsSource = list.OrderByDescending(r => r.Size).ToList();
    }

    void ShowLargest()
    {
        if (space == null) return;
        SpacePath.Text = $"Largest files on {space.Root.Name.TrimEnd('\\')}";
        UpButton.IsEnabled = false;
        double total = Math.Max(1, space.Root.Size);
        List<(string Path, long Size)> files;
        lock (space.Largest) files = space.Largest.ToList();
        SpaceList.ItemsSource = files.Select(f => new SpaceRow
        {
            Name = Path.GetFileName(f.Path), FullPath = f.Path, Size = f.Size, Percent = 100.0 * f.Size / total,
            Detail = Path.GetDirectoryName(f.Path) ?? "",
        }).ToList();
    }

    void SpaceView_Checked(object sender, RoutedEventArgs e)
    {
        if (space == null || spaceTask is not { IsCompleted: true }) return;
        if (FilesView.IsChecked == true) ShowLargest();
        else if (current != null && sender == FoldersView) ShowNode(current);
    }

    void Up_Click(object sender, RoutedEventArgs e) { if (current?.Parent is { } p) ShowNode(p); }

    void Drill_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SpaceRow { Node: { } n }) ShowNode(n);
    }

    void SpaceList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (SpaceList.SelectedItem is SpaceRow { Node: { } n }) ShowNode(n);
    }

    void SpaceList_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter && SpaceList.SelectedItem is SpaceRow { Node: { } n }) ShowNode(n);
        else if (e.Key == System.Windows.Input.Key.Back && current?.Parent is { } p) ShowNode(p);
    }

    void ShowInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SpaceRow r) return;
        var args = r.IsDir ? $"\"{r.FullPath}\"" : $"/select,\"{r.FullPath}\"";
        Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true })?.Dispose();
    }

    async Task CheckUpdatesAsync()
    {
        CheckUpdatesButton.IsEnabled = UpdateButton.IsEnabled = SelectAllButton.IsEnabled = false;
        UpdatesSummary.Text = "Asking winget which apps have newer versions…";
        updates.Clear();
        var (list, error) = Demo.On ? (Demo.Updates(), null) : await Winget.ListAsync();
        updatesError = error;
        foreach (var u in list)
        {
            u.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(UpdateRow.IsChecked)) UpdateUpdatesSummary(); };
            updates.Add(u);
        }
        CheckUpdatesButton.IsEnabled = true;
        SelectAllButton.IsEnabled = updates.Count > 0;
        UpdateUpdatesSummary();
    }

    void UpdateUpdatesSummary()
    {
        if (updatesError != null) { UpdatesSummary.Text = updatesError; UpdateButton.IsEnabled = false; return; }
        int left = updates.Count(u => !u.Done);
        int ticked = updates.Count(u => u.IsChecked && !u.Done);
        UpdatesSummary.Text = updating ? "Updating… installers may ask for admin permission."
            : left == 0 ? "Everything is up to date."
            : $"{left} apps have newer versions. " + (ticked == 0 ? "Tick the ones you want, then press Update ticked." : $"{ticked} ticked.");
        UpdateButton.IsEnabled = ticked > 0 && !updating;
    }

    void CheckUpdates_Click(object sender, RoutedEventArgs e) => updatesTask = CheckUpdatesAsync();

    void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        var open = updates.Where(u => !u.Done).ToList();
        bool all = open.All(u => u.IsChecked);
        foreach (var u in open) u.IsChecked = !all;
    }

    async void UpdateSelected_Click(object sender, RoutedEventArgs e)
    {
        var chosen = updates.Where(u => u.IsChecked && !u.Done).ToList();
        if (chosen.Count == 0 || updating) return;
        updating = true;
        CheckUpdatesButton.IsEnabled = SelectAllButton.IsEnabled = false;
        UpdateUpdatesSummary();
        foreach (var u in chosen) { u.Status = "Waiting…"; u.StatusBrush = ToneBrush(Tone.Neutral); }
        foreach (var u in chosen)
        {
            u.Status = "Updating…";
            var (code, msg) = await Winget.UpgradeAsync(u);
            if (code == 0) { u.Done = true; u.IsChecked = false; u.Status = $"Updated to {u.Available}."; u.StatusBrush = ToneBrush(Tone.Good); }
            else { u.Status = msg; u.StatusBrush = ToneBrush(Tone.Bad); }
            Log.Write($"Update {u.Id}: {(code == 0 ? "ok" : msg)}");
        }
        updating = false;
        CheckUpdatesButton.IsEnabled = SelectAllButton.IsEnabled = true;
        UpdateUpdatesSummary();
    }

    // ---- Diagnostics: render each tab off screen ---------------------------------------------

    async Task SnapshotAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        Root.Background = TryFindResource("ApplicationBackgroundBrush") as Brush
                          ?? TryFindResource("SolidBackgroundFillColorBaseBrush") as Brush
                          ?? new SolidColorBrush(Color.FromRgb(32, 32, 32));
        string[] keys = ["ApplicationBackgroundBrush", "SolidBackgroundFillColorBaseBrush", "CardBackgroundFillColorDefaultBrush", "CardStrokeColorDefaultBrush",
                         "TextFillColorSecondaryBrush", "AccentFillColorDefaultBrush", "TextOnAccentFillColorPrimaryBrush", "SystemFillColorSuccessBrush",
                         "SystemFillColorCautionBrush", "SystemFillColorCriticalBrush", "DividerStrokeColorDefaultBrush", "ControlStrongStrokeColorDefaultBrush",
                         "ControlAltFillColorSecondaryBrush", "AccentButtonStyle"];
        var sb = new StringBuilder();
        sb.AppendLine($"admin={Engine.IsAdmin}  missing theme keys: {string.Join(", ", keys.Where(k => TryFindResource(k) == null))}");
        await Shot(CleanTab, "1-clean.png");
        CleanScroll.ScrollToVerticalOffset(900);
        await Shot(CleanTab, "1b-clean-apps.png");
        CleanScroll.ScrollToTop();
        Tabs.SelectedItem = SpaceTab;
        for (int i = 0; i < 1200 && spaceTask is not { IsCompleted: true }; i++) await Task.Delay(250);
        await Shot(SpaceTab, "5-space.png");
        var biggest = (SpaceList.ItemsSource as IEnumerable<SpaceRow>)?.FirstOrDefault(r => r.Node != null);
        if (biggest?.Node != null) { ShowNode(biggest.Node); await Shot(SpaceTab, "6-space-drill.png"); }
        FilesView.IsChecked = true;
        await Shot(SpaceTab, "7-space-largest.png");
        sb.AppendLine($"space: {SpaceSummary.Text}");
        if (space != null) foreach (var d in space.Root.Dirs.OrderByDescending(d => d.Size).Take(12)) sb.AppendLine($"  {Fmt.Bytes(d.Size),10}  {d.FullPath}");
        // Storage: open it, wait for the move list and the shortcut check, make a 20 GB plan (nothing is moved).
        Tabs.SelectedItem = StorageTab;
        for (int i = 0; i < 1200 && (movesTask is not { IsCompleted: true } || shortcutsTask is not { IsCompleted: true }); i++) await Task.Delay(250);
        GoalBox.Text = Demo.On ? "40" : "20";
        await MakePlanAsync();
        await Shot(StorageTab, "8-storage.png");
        StorageScroll.UpdateLayout();
        var moveTop = MoveList.TranslatePoint(new Point(0, 0), (UIElement)StorageScroll.Content).Y;
        StorageScroll.ScrollToVerticalOffset(moveTop - 60);
        await Shot(StorageTab, "9-storage-moves.png");
        StorageScroll.ScrollToEnd();
        await Shot(StorageTab, "10-storage-shortcuts.png");
        sb.AppendLine($"plan: {PlanSummary.Text}");
        foreach (var s in planSteps) sb.AppendLine($"  {s.SizeText,10}  {s.Title} | {s.Detail}");
        sb.AppendLine($"moves: {MoveSummary.Text}");
        foreach (var m in moves) sb.AppendLine($"  {m.SizeText,10}  [{m.KindText}] {m.Name} | {m.Path} | {m.Blocked}");
        sb.AppendLine($"shortcuts: {ShortcutSummary.Text}");
        foreach (var b in broken) sb.AppendLine($"  {b.Lnk} -> {b.Target} | fix: {b.Fix} | suggestion: {b.Suggestion}");
        if (Demo.On) { await DemoShotsAsync(sb); return; }
        if (Environment.GetCommandLineArgs().ElementAtOrDefault(4) is { } moveTest && Directory.Exists(moveTest))
        {
            // Diagnostic: move a test folder out and back through the same code the Move buttons use.
            var c = new MoveCandidate { Name = "UI move test", Path = moveTest, Kind = MoveKind.Folder, Size = Mover.Measure(moveTest).bytes };
            await RunMovesAsync([(c, null)], back: false);
            sb.AppendLine($"ui move: {c.Status} | old place is a link: {Mover.IsJunction(moveTest)}");
            var back = new MoveCandidate { Name = "UI move test", Path = moveTest, Kind = MoveKind.Folder, Moved = Mover.History().FirstOrDefault(h => h.From.Equals(moveTest, StringComparison.OrdinalIgnoreCase)) };
            if (back.Moved != null) await RunMovesAsync([(back, null)], back: true);
            sb.AppendLine($"ui move back: {back.Status} | old place is a link: {Mover.IsJunction(moveTest)}");
        }
        Tabs.SelectedItem = CleanTab;

        // Press Clean with only the DNS cache ticked (deletes nothing), to exercise the button path.
        foreach (var r in rows) r.IsChecked = r.Item.Id == "win.dns";
        CleanButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        for (int i = 0; i < 300 && (busy || CleanSummary.Text == "Cleaning…"); i++) await Task.Delay(200);
        await Task.Delay(500);
        var dns = rows.FirstOrDefault(r => r.Item.Id == "win.dns");
        sb.AppendLine($"after Clean button: summary='{CleanSummary.Text}' dns-status='{dns?.Status}' freed-label='{FreedText.Text}'");
        await Shot(CleanTab, "4-after-clean.png");

        await Shot(StartupTab, "2-startup.png");
        Tabs.SelectedItem = UpdatesTab;
        if (updatesTask != null) await Task.WhenAny(updatesTask, Task.Delay(TimeSpan.FromMinutes(3)));
        await Shot(UpdatesTab, "3-updates.png");
        sb.AppendLine($"clean: {CleanSummary.Text}");
        foreach (var r in rows) sb.AppendLine($"  [{(r.IsChecked ? "x" : " ")}] {r.Item.Group} | {r.Name} | {r.SizeText} | {r.Status}");
        sb.AppendLine($"startup: {StartupSummary.Text}");
        foreach (var s in startup) sb.AppendLine($"  [{(s.Enabled ? "on" : "off")}] {s.Name} | {s.Source} | {s.Publisher} | {s.Command}");
        sb.AppendLine($"updates: {UpdatesSummary.Text}");
        foreach (var u in updates) sb.AppendLine($"  {u.Name} | {u.Id} | {u.Current} -> {u.Available} | {u.Source}");
        File.WriteAllText(Path.Combine(dir, "summary.txt"), sb.ToString());
        Close();
    }

    /// <summary>The rest of the demo pictures. Nothing is cleaned in demo mode.</summary>
    async Task DemoShotsAsync(StringBuilder sb)
    {
        Tabs.SelectedItem = CleanTab;
        await Shot(StartupTab, "2-startup.png");
        Tabs.SelectedItem = UpdatesTab;
        if (updatesTask != null) await updatesTask;
        foreach (var u in updates.Take(3)) u.IsChecked = true;
        await Shot(UpdatesTab, "3-updates.png");
        sb.AppendLine($"clean: {CleanSummary.Text}");
        foreach (var r in rows) sb.AppendLine($"  [{(r.IsChecked ? "x" : " ")}] {r.Item.Group} | {r.Name} | {r.SizeText} | {r.Status}");
        sb.AppendLine($"startup: {StartupSummary.Text}");
        sb.AppendLine($"updates: {UpdatesSummary.Text}");
        File.WriteAllText(Path.Combine(snapshotDir!, "summary.txt"), sb.ToString());
        Close();
    }

    async Task Shot(TabItem tab, string file)
    {
        Tabs.SelectedItem = tab;
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(600);
        Root.UpdateLayout();
        var rtb = new RenderTargetBitmap((int)Root.ActualWidth, (int)Root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(Root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(Path.Combine(snapshotDir!, file));
        enc.Save(fs);
    }
}
