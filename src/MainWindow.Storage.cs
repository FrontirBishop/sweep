using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Sweep;

public sealed class DriveCard
{
    public required string Title { get; init; }
    public required string Detail { get; init; }
    public double Percent { get; init; }
}

public sealed class PlanStep : Notify
{
    public required string Title { get; init; }
    public required string Detail { get; init; }
    public long Bytes { get; init; }
    public string SizeText => Fmt.Bytes(Bytes);
    public List<CleanRow>? CleanRows { get; init; }
    public MoveCandidate? Move { get; init; }
    bool isChecked = true; public bool IsChecked { get => isChecked; set => Set(ref isChecked, value); }
    bool done; public bool Done { get => done; set { if (Set(ref done, value)) Raise(nameof(CanTick)); } }
    public bool CanTick => !done;
    string? status; public string? Status { get => status; set { if (Set(ref status, value)) Raise(nameof(StatusVisibility)); } }
    public Visibility StatusVisibility => string.IsNullOrEmpty(status) ? Visibility.Collapsed : Visibility.Visible;
    Brush? statusBrush; public Brush? StatusBrush { get => statusBrush; set => Set(ref statusBrush, value); }
}

public partial class MainWindow
{
    bool storageOpened, storageBusy;
    List<MoveCandidate> moves = [];
    List<PlanStep> planSteps = [];
    List<BrokenShortcut> broken = [];
    Task? movesTask, shortcutsTask;

    static string SystemRoot => Path.GetPathRoot(Environment.SystemDirectory)!;
    string SourceRoot => (SourceBox.SelectedItem as ComboBoxItem)?.Tag as string ?? SystemRoot;
    string? TargetRoot => (TargetBox.SelectedItem as ComboBoxItem)?.Tag as string;

    static List<DriveFacts> FixedDrives() => DriveFacts.Fixed();

    bool IsBlocked(CleanRow r) => Demo.On ? Demo.IsOpen(r.Item) : Engine.Blocker(r.Item) != null;

    void OpenStorage()
    {
        storageOpened = true;
        foreach (var d in FixedDrives()) SourceBox.Items.Add(new ComboBoxItem { Content = d.Name.TrimEnd('\\'), Tag = d.Name });
        SourceBox.SelectedItem = SourceBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == SystemRoot);
        FillTargets();
        RefreshDriveCards();
        shortcutsTask = CheckShortcutsAsync(autoFix: snapshotDir == null);
        if (space != null && space.Root.Name.Equals(SourceRoot, StringComparison.OrdinalIgnoreCase) && spaceTask is { IsCompleted: true })
            movesTask = RefreshMovesAsync();
        else StartSpaceScan(SourceRoot);
    }

    void FillTargets()
    {
        TargetBox.Items.Clear();
        var others = FixedDrives().Where(d => !d.Name.Equals(SourceRoot, StringComparison.OrdinalIgnoreCase)).OrderByDescending(d => d.AvailableFreeSpace).ToList();
        foreach (var d in others) TargetBox.Items.Add(new ComboBoxItem { Content = $"{d.Name.TrimEnd('\\')}  ({Fmt.Bytes(d.AvailableFreeSpace)} free)", Tag = d.Name });
        TargetBox.SelectedIndex = others.Count > 0 ? 0 : -1;
        if (others.Count == 0) PlanSummary.Text = "Only one drive is connected, so Sweep can clean but has nowhere to move things.";
    }

    void SourceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!storageOpened || SourceBox.SelectedItem == null) return;
        FillTargets();
        PlanList.ItemsSource = null; planSteps = []; DoPlanButton.Visibility = Visibility.Collapsed; PlanSummary.Text = "";
        StartSpaceScan(SourceRoot);
    }

    void RefreshDriveCards()
    {
        DriveCards.ItemsSource = FixedDrives().Select(d => new DriveCard
        {
            Title = $"{d.Name.TrimEnd('\\')}  {d.VolumeLabel}".Trim(),
            Detail = $"{Fmt.Bytes(d.AvailableFreeSpace)} free of {Fmt.Bytes(d.TotalSize)}",
            Percent = 100.0 * (d.TotalSize - d.AvailableFreeSpace) / d.TotalSize,
        }).ToList();
    }

    Task RefreshMovesAsync() => movesTask = RefreshMovesCoreAsync();

    async Task RefreshMovesCoreAsync()
    {
        if (space == null) return;
        var scan = space;
        MoveSummary.Text = "Looking for folders that can move…";
        var found = Demo.On ? Demo.Moves() : await Task.Run(() => Mover.Discover(scan));
        if (space != scan) return;
        var history = (Demo.On ? [] : Mover.History()).Where(h => h.From.StartsWith(scan.Root.Name, StringComparison.OrdinalIgnoreCase))
            .Select(h => new MoveCandidate
            {
                Name = h.Name, Path = h.From, Kind = h.KnownFolder != null ? MoveKind.UserFolder : MoveKind.Folder, Moved = h,
                NeedsAdmin = !h.From.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\", StringComparison.OrdinalIgnoreCase),
            }).ToList();
        moves = history.Concat(found.Where(f => !history.Any(h => h.Path.Equals(f.Path, StringComparison.OrdinalIgnoreCase)))).ToList();
        MoveList.ItemsSource = moves;
        var ready = found.Where(f => f.Blocked == null).ToList();
        MoveSummary.Text = $"{ready.Count} folders on {scan.Root.Name.TrimEnd('\\')} can move ({Fmt.Bytes(ready.Sum(f => f.Size))}). " +
            "Sweep copies the folder, checks the copy, leaves a link in the old place and updates shortcuts, so programs and games keep working. " +
            "Move back any time. Keep the other drive connected: moved folders live there." +
            (history.Count > 0 ? $" {history.Count} already moved." : "");
    }

    // ---- free up a set amount ----------------------------------------------------------------

    async void Plan_Click(object sender, RoutedEventArgs e) => await MakePlanAsync();

    async Task MakePlanAsync()
    {
        if (!double.TryParse(GoalBox.Text.Trim().TrimEnd('G', 'g', 'B', 'b').Trim(), out var gb) || gb <= 0)
        { PlanSummary.Text = "Type how many GB you want back, for example 20."; return; }
        if (space == null || movesTask is not { IsCompleted: true })
        { PlanSummary.Text = "Still measuring the drive. Try again in a moment."; return; }

        string src = SourceRoot;
        long goal = (long)(gb * (1L << 30)), remaining = goal;
        var steps = new List<PlanStep>();

        // 1. Junk first, counting only what sits on this drive.
        PlanSummary.Text = "Working out a plan…";
        var candidates = rows.Where(r => r.IsChecked && !r.Item.NoSpace && r.Bytes > 0 && !IsBlocked(r)).ToList();
        var sized = await Task.Run(() => candidates.Select(r => (r, bytes: Demo.On ? r.Bytes : Engine.BytesOn(r.Item, src))).Where(x => x.bytes > 0).ToList());
        if (sized.Count > 0)
        {
            long clean = sized.Sum(x => x.bytes);
            steps.Add(new PlanStep
            {
                Title = "Clean junk", Bytes = clean, CleanRows = sized.Select(x => x.r).ToList(),
                Detail = $"{sized.Count} items ticked on the Clean tab: " + string.Join(", ", sized.OrderByDescending(x => x.bytes).Take(4).Select(x => x.r.Name)),
            });
            remaining -= clean;
        }

        // 2. Then moves: games first (self-contained, launchers follow the link), then app data and folders, then programs and your folders.
        //    Within a group, one folder that covers the rest beats several.
        if (TargetRoot is { } target && remaining > 0)
        {
            long room = DriveFacts.Get(target).AvailableFreeSpace - (5L << 30);
            var pool = moves.Where(m => m.Moved == null && m.Blocked == null && m.Size > 0).ToList();
            foreach (var tier in new[] { new[] { MoveKind.Game }, new[] { MoveKind.AppData, MoveKind.Folder }, new[] { MoveKind.App, MoveKind.UserFolder } })
            {
                var avail = pool.Where(m => tier.Contains(m.Kind)).ToList();
                while (remaining > 0)
                {
                    var fit = avail.Where(m => m.Size <= room).ToList();
                    if (fit.Count == 0) break;
                    var pick = fit.Where(m => m.Size >= remaining).OrderBy(m => m.Size).FirstOrDefault() ?? fit.OrderByDescending(m => m.Size).First();
                    steps.Add(new PlanStep { Title = $"Move {pick.Name} to {target.TrimEnd('\\')}", Detail = $"{pick.KindText}, {pick.Path}", Bytes = pick.Size, Move = pick });
                    remaining -= pick.Size; room -= pick.Size; avail.Remove(pick); pool.Remove(pick);
                }
            }
        }

        planSteps = steps;
        PlanList.ItemsSource = steps;
        long total = steps.Sum(s => s.Bytes);
        PlanSummary.Text = steps.Count == 0 ? "Nothing on this drive can be cleaned or moved right now."
            : remaining <= 0 ? $"This plan frees about {Fmt.Bytes(total)} on {src.TrimEnd('\\')}, covering the {gb:0.#} GB you asked for. Untick anything you want to keep, then press Do it."
            : $"Sweep can free about {Fmt.Bytes(total)} on {src.TrimEnd('\\')}, {Fmt.Bytes(remaining)} short of {gb:0.#} GB. For the rest, uninstall programs you no longer use (Startup tab, Uninstall apps) or delete big files shown on the Space tab.";
        DoPlanButton.Visibility = steps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DoPlanButton.IsEnabled = true;
    }

    async void DoPlan_Click(object sender, RoutedEventArgs e)
    {
        if (storageBusy) return;
        storageBusy = true; DoPlanButton.IsEnabled = PlanButton.IsEnabled = false;
        string src = SourceRoot;
        long before = new DriveInfo(src).AvailableFreeSpace;
        foreach (var s in planSteps.Where(s => s.IsChecked && !s.Done && s.CleanRows != null))
        {
            s.Status = "Cleaning…"; s.StatusBrush = ToneBrush(Tone.Neutral);
            long freed = await CleanRowsAsync(s.CleanRows!);
            s.Done = true; s.Status = $"Freed {Fmt.Bytes(freed)}."; s.StatusBrush = ToneBrush(Tone.Good);
        }
        await RunMovesAsync(planSteps.Where(s => s.IsChecked && !s.Done && s.Move != null).Select(s => (s.Move!, (PlanStep?)s)).ToList(), back: false);
        long gained = new DriveInfo(src).AvailableFreeSpace - before;
        PlanSummary.Text = $"Done. {src.TrimEnd('\\')} now has {Fmt.Bytes(Math.Max(0, gained))} more free space than before.";
        storageBusy = false; PlanButton.IsEnabled = true;
        AfterStorageChange();
    }

    async void MoveRow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not MoveCandidate c || storageBusy) return;
        storageBusy = true;
        await RunMovesAsync([(c, null)], back: c.Moved != null);
        storageBusy = false;
        AfterStorageChange();
    }

    void AfterStorageChange()
    {
        RefreshDriveCards(); RefreshDrive(); FillTargets();
        StartSpaceScan(SourceRoot);   // sizes and the move list change after a move
    }

    /// <summary>Moves (or moves back) folders. Ones that need admin go through one UAC prompt together.</summary>
    async Task RunMovesAsync(List<(MoveCandidate c, PlanStep? s)> items, bool back)
    {
        if (items.Count == 0) return;
        if (!back && TargetRoot == null) { MoveSummary.Text = "There is no other drive to move to."; return; }
        void Say((MoveCandidate c, PlanStep? s) i, string text, Tone t = Tone.Neutral)
        {
            i.c.Status = text;
            if (i.s != null) { i.s.Status = text; i.s.StatusBrush = ToneBrush(t); }
        }
        var reqs = items.Select(i => (i, req: new MoveRequest
        {
            Path = back ? i.c.Moved!.From : i.c.Path, DestRoot = TargetRoot ?? "", KnownFolder = i.c.KnownFolder?.ToString(), Name = i.c.Name, Back = back,
        })).ToList();

        // Progress: watch the free space of the drive being written to.
        string writeDrive = back ? Path.GetPathRoot(items[0].c.Path)! : TargetRoot!;
        long startFree = new DriveInfo(writeDrive).AvailableFreeSpace;
        (MoveCandidate c, PlanStep? s)? active = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            long written = startFree - new DriveInfo(writeDrive).AvailableFreeSpace;
            if (active is { } a && written > (64L << 20)) Say(a, $"Copying… {Fmt.Bytes(written)} written to {writeDrive.TrimEnd('\\')} so far");
        };
        timer.Start();
        foreach (var i in items) { i.c.Busy = true; Say(i, "Waiting…"); }

        var here = reqs.Where(r => Engine.IsAdmin || !r.i.c.NeedsAdmin).ToList();
        var admin = reqs.Except(here).ToList();
        foreach (var (i, req) in here)
        {
            active = i;
            startFree = new DriveInfo(writeDrive).AvailableFreeSpace;
            var res = await Task.Run(() => Mover.Run([req], msg => Dispatcher.Invoke(() => Say(i, msg))).Single());
            Say(i, res.Message, res.Ok ? Tone.Good : Tone.Bad);
            if (i.s != null) i.s.Done = res.Ok;
        }
        if (admin.Count > 0)
        {
            foreach (var (i, _) in admin) Say(i, "Waiting for admin permission…");
            active = admin[0].i;
            startFree = new DriveInfo(writeDrive).AvailableFreeSpace;
            var results = await Elevated.MovesAsync(admin.Select(a => a.req).ToList());
            foreach (var (i, req) in admin)
            {
                var res = results?.FirstOrDefault(r => r.Path.Equals(Path.GetFullPath(req.Path).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
                if (res == null) Say(i, results == null ? "Skipped: admin permission was not given." : "Skipped: the admin helper did not report back.", Tone.Warn);
                else { Say(i, res.Message, res.Ok ? Tone.Good : Tone.Bad); if (i.s != null) i.s.Done = res.Ok; }
            }
        }
        timer.Stop();
        foreach (var i in items) i.c.Busy = false;
    }

    // ---- shortcuts --------------------------------------------------------------------------

    async Task CheckShortcutsAsync(bool autoFix)
    {
        ShortcutSummary.Text = "Checking shortcuts…";
        CheckShortcutsButton.IsEnabled = false;
        var (total, left, fixedCount) = Demo.On ? Demo.Shortcuts() : await Task.Run(() =>
        {
            int all = Shortcuts.AllShortcuts().Count();
            var found = Shortcuts.FindBroken();
            int f = autoFix ? Shortcuts.Repair(found) : 0;   // only sure fixes: Sweep moved it, or the same path exists on another drive
            var left = f > 0 ? Shortcuts.FindBroken() : found;
            Shortcuts.Suggest(left);
            return (all, left, f);
        });
        broken = left;
        BrokenList.ItemsSource = broken;
        ShortcutSummary.Text = $"Checked {total} shortcuts on the Start menu, desktop, taskbar and startup folders." +
            (fixedCount > 0 ? $" Pointed {fixedCount} at where their programs went." : "") +
            (broken.Count == 0 ? " None are broken." : $" {broken.Count} lead nowhere:");
        RecycleBrokenButton.Visibility = broken.Any(b => b.Fix == null) ? Visibility.Visible : Visibility.Collapsed;
        CheckShortcutsButton.IsEnabled = true;
    }

    void CheckShortcuts_Click(object sender, RoutedEventArgs e) => shortcutsTask = CheckShortcutsAsync(autoFix: true);

    async void PointHere_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not BrokenShortcut { Suggestion: { } s } b) return;
        int n = await Task.Run(() => Shortcuts.Repair([new BrokenShortcut { Lnk = b.Lnk, Target = b.Target, Fix = s }]));
        await CheckShortcutsAsync(autoFix: false);
        if (n == 1) ShortcutSummary.Text = $"{b.Name} now opens {s}. " + ShortcutSummary.Text;
    }

    async void RecycleBroken_Click(object sender, RoutedEventArgs e)
    {
        var list = broken.ToList();
        int n = await Task.Run(() => Shortcuts.Recycle(list));
        await CheckShortcutsAsync(autoFix: false);
        ShortcutSummary.Text = $"Moved {n} broken shortcut(s) to the Recycle Bin. " + ShortcutSummary.Text;
    }
}
