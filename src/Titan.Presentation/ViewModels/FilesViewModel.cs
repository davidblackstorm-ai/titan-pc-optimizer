using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VoltMachyne.Titan.Core.Duplicates;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.Presentation.ViewModels;

/// <summary>One copy inside a group of identical files: a row with its own «⋯» menu.</summary>
public sealed record DuplicateCopy(DuplicateFile File, bool IsKeep) : VoltMachyne.Titan.Core.Items.IItemPath
{
    public string ItemPath => File.Path;

    public string Path => File.Path;

    public string KeepText => IsKeep ? Loc.T("files.copy-kept") : string.Empty;
}

public sealed partial class DuplicateGroupRow : ObservableObject
{
    public DuplicateGroupRow(DuplicateGroup group)
    {
        Group = group;
        _keep = group.Files.OrderByDescending(f => f.LastWriteUtc).First().Path;
        RebuildCopies();
    }

    public DuplicateGroup Group { get; private set; }

    public ObservableCollection<DuplicateCopy> Copies { get; } = [];

    partial void OnKeepChanged(string value) => RebuildCopies();

    private void RebuildCopies()
    {
        Copies.Clear();
        foreach (var f in Group.Files)
        {
            Copies.Add(new DuplicateCopy(f, f.Path.Equals(Keep, StringComparison.OrdinalIgnoreCase)));
        }
    }

    /// <summary>Takes out the copies that really left the disk. False when fewer than two copies remain (the group is no longer a group).</summary>
    public bool Without(IReadOnlySet<string> gone)
    {
        var left = Group.Files.Where(f => !gone.Contains(f.Path)).ToList();
        if (left.Count == Group.Files.Count)
        {
            return true;
        }

        Group = Group with { Files = left };
        if (left.Count > 0 && !left.Any(f => f.Path.Equals(Keep, StringComparison.OrdinalIgnoreCase)))
        {
            Keep = left.OrderByDescending(f => f.LastWriteUtc).First().Path;
        }

        RebuildCopies();
        OnPropertyChanged(nameof(Paths));
        OnPropertyChanged(nameof(Header));
        return left.Count >= 2;
    }

    [ObservableProperty]
    private string _keep;

    [ObservableProperty]
    private bool _isSelected;

    public IEnumerable<string> Paths => Group.Files.Select(f => f.Path);

    public string Header => Loc.F("files.group-header", Group.Files.Count, Format.Bytes(Group.Size), Format.Bytes(Group.ReclaimableBytes), Group.ByteVerified ? Loc.T("files.byte-verified") : "SHA-256");
}

public sealed partial class FilesViewModel : PageViewModel
{
    public FilesViewModel(TitanServices services)
        : base(services, "files")
    {
        Folder = services.Locations.CurrentUserProfile;
    }

    [ObservableProperty]
    private string _folder;

    [ObservableProperty]
    private StorageReport? _report;

    [ObservableProperty]
    private long _minSizeKb = 1024;

    [ObservableProperty]
    private bool _verifyBytes;

    public ObservableCollection<FolderSize> Children { get; } = [];

    /// <summary>«Tieni la più recente / la più vecchia / il percorso più corto» for every group at once.</summary>
    [RelayCommand]
    public void ApplyKeepRule(string? rule)
    {
        if (!Enum.TryParse<KeepRule>(rule, out var r) || r == KeepRule.InFolder)
        {
            return;
        }

        var changed = _allGroups.Count(g => SetKeep(g, KeepRules.Pick(g.Group, r)));
        Status = Loc.F("files.keep-rule-done", changed, _allGroups.Count);
    }

    /// <summary>Reference folders: their files are kept in every group and are never removed, whatever is chosen.</summary>
    public ObservableCollection<string> ReferenceFolders { get; } = [];

    [RelayCommand]
    public void RemoveReferenceFolder(string? folder)
    {
        if (folder is not null && ReferenceFolders.Remove(folder))
        {
            Status = Loc.F("files.reference-removed", folder);
        }
    }

    /// <summary>Asks for a reference folder and keeps, in every group, the copy inside it. Groups with none there stay as they were.</summary>
    [RelayCommand]
    public void KeepInFolder()
    {
        var folder = S.Dialogs.PickFolder(Loc.T("files.keep-in-folder"));
        if (folder is null)
        {
            return;
        }

        var c = WindowsPath.Canonicalize(folder);
        if (!c.Allowed || c.CanonicalPath is null)
        {
            Status = Format.Reason(c.ReasonCode);
            return;
        }

        var changed = _allGroups.Count(g => SetKeep(g, KeepRules.Pick(g.Group, KeepRule.InFolder, c.CanonicalPath)));
        if (!ReferenceFolders.Contains(c.CanonicalPath, StringComparer.OrdinalIgnoreCase))
        {
            ReferenceFolders.Add(c.CanonicalPath);
        }

        Status = Loc.F("files.keep-rule-done", changed, _allGroups.Count) + " " + Loc.F("files.reference-added", c.CanonicalPath);
    }

    private static bool SetKeep(DuplicateGroupRow g, string? keep)
    {
        if (keep is null || keep.Equals(g.Keep, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        g.Keep = keep;
        return true;
    }

    /// <summary>Folders the user zoomed into from the disk map, to go back «Su di un livello».</summary>
    private readonly Stack<string> _zoomStack = new();

    public bool CanZoomOut => _zoomStack.Count > 0;

    /// <summary>True for a folder of the map that TITAN never changes (Windows, programs, other profiles…): shown «Non toccare».</summary>
    public bool IsProtectedFolder(FolderSize? f) =>
        f is not null && f.Path.Contains('\\', StringComparison.Ordinal) && !S.Policy.CheckProtected(f.Path).Allowed;

    /// <summary>The same test as a delegate, for the disk map control.</summary>
    public Func<FolderSize, bool> ProtectedTest => IsProtectedFolder;

    /// <summary>Disk map click: analyses that folder (a real folder only, not the «(files)» bucket).</summary>
    [RelayCommand]
    public async Task ZoomIntoAsync(FolderSize? f)
    {
        if (f is null || IsBusy || !f.Path.Contains('\\', StringComparison.Ordinal) || _analyzedRoot is null)
        {
            return;
        }

        _zoomStack.Push(_analyzedRoot);
        Folder = f.Path;
        await AnalyzeAsync();
        OnPropertyChanged(nameof(CanZoomOut));
    }

    [RelayCommand]
    public async Task ZoomOutAsync()
    {
        if (IsBusy || _zoomStack.Count == 0)
        {
            return;
        }

        Folder = _zoomStack.Pop();
        await AnalyzeAsync();
        OnPropertyChanged(nameof(CanZoomOut));
    }

    public ObservableCollection<LargeFile> Largest { get; } = [];

    private List<LargeFile> _allLargest = [];

    /// <summary>Filter on the largest files: part of the name or path, case ignored. Empty: all.</summary>
    [ObservableProperty]
    private string _largestFilter = string.Empty;

    partial void OnLargestFilterChanged(string value) => ApplyLargestFilter();

    /// <summary>«12 di 25 file» while a filter is on; empty otherwise.</summary>
    public string LargestCountText => string.IsNullOrWhiteSpace(LargestFilter) ? string.Empty : Loc.F("files.filter-count", Largest.Count, _allLargest.Count);

    private void ApplyLargestFilter()
    {
        var f = LargestFilter?.Trim() ?? string.Empty;
        PerformanceViewModel.Fill(Largest, f.Length == 0 ? _allLargest : _allLargest.Where(x => x.Path.Contains(f, StringComparison.OrdinalIgnoreCase)));
        OnPropertyChanged(nameof(LargestCountText));
    }

    public ObservableCollection<CategorySize> Categories { get; } = [];

    /// <summary>Space by type of file («Per tipo»), with the translated name and the share of the folder.</summary>
    public ObservableCollection<CategoryRow> CategoryRows { get; } = [];

    /// <summary>How many of the largest files the analysis keeps.</summary>
    public const int LargestCount = 100;

    /// <summary>Live progress of the analysis or of the duplicate search (at most a few updates a second).</summary>
    [ObservableProperty]
    private string _progressText = string.Empty;

    /// <summary>Groups shown on screen, 50 at a time: a long list would make the window heavy on a weak PC.</summary>
    public ObservableCollection<DuplicateGroupRow> Groups { get; } = [];

    public const int GroupsPageSize = 50;

    private List<DuplicateGroupRow> _allGroups = [];

    public bool HasMoreGroups => Groups.Count < _allGroups.Count;

    [RelayCommand]
    public void ShowMoreGroups()
    {
        foreach (var g in _allGroups.Skip(Groups.Count).Take(GroupsPageSize).ToList())
        {
            Groups.Add(g);
        }

        OnPropertyChanged(nameof(HasMoreGroups));
    }

    public string ReportText => Report is null ? Loc.T("files.no-report")
        : Loc.F("files.report-summary", Format.Bytes(Report.TotalBytes), Report.TotalFiles, Report.SkippedReparsePoints)
          + (Report.CloudFiles > 0 ? " · " + Loc.F("files.report-cloud", Format.Bytes(Report.CloudBytes), Report.CloudFiles) : string.Empty)
          + (_movedSinceReport > 0 ? "\n" + Loc.F("files.report-stale", _movedSinceReport) : string.Empty);

    // Files moved from the lists since the analysis: the totals, the map and the categories still count them until
    // the next «Analizza», and the summary says so instead of showing them as if they were still there.
    private int _movedSinceReport;

    public string DuplicatesText => _allGroups.Count == 0 ? Loc.T("files.no-duplicates")
        : Loc.F("files.duplicates-summary", _allGroups.Count, Format.Bytes(_allGroups.Sum(g => g.Group.ReclaimableBytes)))
            + (HasMoreGroups ? " " + Loc.F("files.groups-shown", Groups.Count) : string.Empty);

    [RelayCommand]
    public void PickFolder()
    {
        var f = S.Dialogs.PickFolder(Loc.T("files.pick-folder"));
        if (f is not null)
        {
            _zoomStack.Clear();
            OnPropertyChanged(nameof(CanZoomOut));
            Folder = f;
        }
    }

    private string? _analyzedRoot;

    /// <summary>Per-row quarantine stays inside the folder that was analysed.</summary>
    protected override string? ItemScope => _analyzedRoot;

    private string? _duplicatesRoot;

    protected override string? ItemScopeFor(IReadOnlyList<string> paths) =>
        _duplicatesRoot is { } d && paths.Count > 0 && paths.All(p => WindowsPath.IsSameOrUnder(p, d)) ? d : _analyzedRoot;

    /// <summary>
    /// Duplicates: the row menu never takes away the last copy of a file. Asking to move every remaining copy of a group
    /// (one by one or together) is refused before any confirmation, with the reason in words.
    /// </summary>
    protected override string? RefuseQuarantine(IReadOnlyList<string> paths)
    {
        var set = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _allGroups.Any(g => g.Group.Files.Count > 0 && g.Group.Files.All(f => set.Contains(f.Path))) ? Loc.T("files.last-copy") : null;
    }

    /// <summary>
    /// Counted on the disk, not on the list (off the window's thread, by the caller): a copy deleted outside TITAN since
    /// the analysis is not a copy that stays.
    /// </summary>
    protected override IReadOnlyList<IReadOnlyList<string>> CopiesThatMustStay(IReadOnlyList<string> paths)
    {
        var set = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _allGroups.Where(g => g.Group.Files.Any(f => set.Contains(f.Path)))
            .Select(g => (IReadOnlyList<string>)g.Group.Files.Select(f => f.Path).Where(p => !set.Contains(p)).ToList())
            .ToList();
    }

    protected override void OnItemsRemoved(IReadOnlyCollection<string> paths)
    {
        var gone = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _allLargest.RemoveAll(f => gone.Contains(f.Path));
        ApplyLargestFilter();
        foreach (var g in _allGroups.ToList())
        {
            if (!g.Without(gone))
            {
                _allGroups.Remove(g);
                Groups.Remove(g);
            }
        }

        OnPropertyChanged(nameof(DuplicatesText));
        OnPropertyChanged(nameof(HasMoreGroups));
        if (Report is not null && _analyzedRoot is { } root && gone.Any(p => WindowsPath.IsSameOrUnder(p, root)))
        {
            _movedSinceReport += gone.Count(p => WindowsPath.IsSameOrUnder(p, root));
            OnPropertyChanged(nameof(ReportText));
        }

        Status = Loc.F("items.moved", gone.Count);
    }

    private string? CanonicalFolder()
    {
        var c = WindowsPath.Canonicalize(Folder);
        if (!c.Allowed)
        {
            Status = Format.Reason(c.ReasonCode);
            return null;
        }

        return c.CanonicalPath;
    }

    [RelayCommand]
    public async Task AnalyzeAsync()
    {
        var root = CanonicalFolder();
        if (root is null)
        {
            return;
        }

        if (!TryStartBusy())
        {
            return;
        }
        Status = Loc.T("files.analyzing");
        try
        {
            var analyzer = new StorageAnalyzer(S.FileSystem, S.Governor, S.Locations.AppDataRoot);
            var token = BeginWork();
            var progress = new ThrottledProgress<long>(n => ProgressText = Loc.F("files.analyze-progress", n.ToString("N0", Loc.Instance.Culture)));
            var r = await S.Sentinel.RunAsync("files.analyzer", ct => Task.Run(() => analyzer.AnalyzeAsync(root, LargestCount, progress, ct), ct), TimeSpan.FromMinutes(30), token, pausable: true);
            Report = r.Value;
            _movedSinceReport = 0;
            _analyzedRoot = r.Ok ? root : null;
            PerformanceViewModel.Fill(Children, r.Value?.Children.Take(30) ?? []);
            _allLargest = [.. r.Value?.LargestFiles ?? []];
            ApplyLargestFilter();
            PerformanceViewModel.Fill(Categories, r.Value?.Categories ?? []);
            var total = Math.Max(1, r.Value?.TotalBytes ?? 1);
            PerformanceViewModel.Fill(CategoryRows, (r.Value?.Categories ?? []).OrderByDescending(c => c.Bytes).Select(c => new CategoryRow(
                Loc.Has(Loc.Instance.Language, "files.type." + c.Category) ? Loc.T("files.type." + c.Category) : c.Category, c.Bytes, c.Files, Math.Round(100.0 * c.Bytes / total, 1))));
            Status = r.Ok ? string.Empty : Format.Reason(r.Code);
            OnPropertyChanged(nameof(ReportText));
        }
        finally
        {
            ProgressText = string.Empty;
            EndWork();
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task FindDuplicatesAsync()
    {
        var root = CanonicalFolder();
        if (root is null)
        {
            return;
        }

        if (!TryStartBusy())
        {
            return;
        }
        Status = Loc.T("files.searching-duplicates");
        try
        {
            var finder = new DuplicateFinder(S.FileSystem, S.Policy, S.Governor);
            var token = BeginWork();
            var progress = new ThrottledProgress<string>(p => ProgressText = Loc.F("files.duplicates-progress", p));
            var r = await S.Sentinel.RunAsync("files.duplicates", ct => Task.Run(() => finder.ScanAsync(root, Math.Max(1, MinSizeKb) * 1024, VerifyBytes, progress, ct), ct), TimeSpan.FromMinutes(60), token, pausable: true);
            _allGroups = (r.Value?.Groups ?? []).Select(g => new DuplicateGroupRow(g)).ToList();
            _duplicatesRoot = r.Ok ? root : null;
            PerformanceViewModel.Fill(Groups, _allGroups.Take(GroupsPageSize));
            OnPropertyChanged(nameof(HasMoreGroups));
            Status = r.Ok ? string.Empty : Format.Reason(r.Code);
            OnPropertyChanged(nameof(DuplicatesText));
        }
        finally
        {
            ProgressText = string.Empty;
            EndWork();
            IsBusy = false;
        }
    }

    /// <summary>Moves the non-kept copies of the selected groups to TITAN's quarantine (restorable from «Quarantena» and «Cronologia»).</summary>
    [RelayCommand]
    public Task QuarantineSelectedGroupsAsync()
    {
        var chosen = Groups.Where(g => g.IsSelected).ToList();
        if (_duplicatesRoot is null || chosen.Count == 0)
        {
            Status = Loc.T("files.select-groups");
            return Task.CompletedTask;
        }

        // The kept copy is never in the list; the «always one copy» guard of the quarantine path checks the disk again.
        var paths = chosen.SelectMany(g => g.Group.Files.Select(f => f.Path).Where(p => !p.Equals(g.Keep, StringComparison.OrdinalIgnoreCase) && !DuplicateFinder.InReference(p, ReferenceFolders))).ToList();
        if (paths.Count == 0)
        {
            Status = Loc.T("files.all-in-reference");
            return Task.CompletedTask;
        }

        return QuarantineItemAsync(paths);
    }

    /// <summary>Sends the non-kept copies of the selected groups to the Recycle Bin (restorable from there).</summary>
    [RelayCommand]
    public async Task RecycleSelected()
    {
        // The folder that was searched, not the one the disk map shows now (zooming keeps the duplicate groups).
        var root = _duplicatesRoot;
        var chosen = Groups.Where(g => g.IsSelected).ToList();
        if (root is null || chosen.Count == 0)
        {
            Status = Loc.T("files.select-groups");
            return;
        }

        var plan = DuplicateFinder.CreatePlan(root, chosen.Select(g => (g.Group, g.Keep)), S.Clock.Now, ReferenceFolders.ToList());
        if (plan.Actions.Count == 0)
        {
            Status = Loc.T("files.all-in-reference");
            return;
        }

        var report = await ConfirmAndExecuteAsync(plan, "files.confirm-recycle");
        if (report is { Executed: true })
        {
            // Only groups whose copies really went to the Recycle Bin leave the list; the others stay, with the reason in the status.
            // A copy found missing (deleted outside TITAN meanwhile) is gone as well: it never stays listed as a copy.
            var done = report.Outcomes.Where(o => o.Status == ActionStatus.Succeeded || o.ReasonCode == ReasonCodes.NotFound).Select(o => o.ActionId).ToHashSet(StringComparer.Ordinal);
            var targetsDone = plan.Actions.Where(a => done.Contains(a.Id)).Select(a => a.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var g in chosen)
            {
                // Every copy that went is taken out, also from a group only partly done: the list (and the «always keep one
                // copy» guard) never counts a copy that is no longer on the disk.
                var allGone = g.Group.Files.Where(f => !f.Path.Equals(g.Keep, StringComparison.OrdinalIgnoreCase) && !DuplicateFinder.InReference(f.Path, ReferenceFolders)).All(f => targetsDone.Contains(f.Path));
                if (!g.Without(targetsDone) || allGone)
                {
                    Groups.Remove(g);
                    _allGroups.Remove(g);
                }
            }

            OnPropertyChanged(nameof(DuplicatesText));
            OnPropertyChanged(nameof(HasMoreGroups));
        }
    }
}

/// <summary>One row of «Per tipo»: the translated type, its size, how many files and the share of the analysed folder.</summary>
public sealed record CategoryRow(string Name, long Bytes, int Files, double Percent)
{
    public string PercentText => Percent.ToString("0.#", Loc.Instance.Culture) + " %";
}

/// <summary>
/// Progress that reaches the window at most every 250 ms (the last value always wins): a scan of a million files never
/// floods the window's thread with updates.
/// </summary>
public sealed class ThrottledProgress<T> : IProgress<T>
{
    private readonly Action<T> _show;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly long _intervalTicks;
    private long _lastTicks;
    private readonly object _gate = new();
    private T? _latest;
    private int _posted;

    public ThrottledProgress(Action<T> show, TimeSpan? interval = null)
    {
        _show = show;
        _intervalTicks = (long)((interval ?? TimeSpan.FromMilliseconds(250)).TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
        _lastTicks = System.Diagnostics.Stopwatch.GetTimestamp() - _intervalTicks;
    }

    public void Report(T value)
    {
        lock (_gate)
        {
            _latest = value;
        }

        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (now - Interlocked.Read(ref _lastTicks) < _intervalTicks || Interlocked.Exchange(ref _posted, 1) == 1)
        {
            return;
        }

        Interlocked.Exchange(ref _lastTicks, now);
        void Show(object? _)
        {
            Interlocked.Exchange(ref _posted, 0);
            T v;
            lock (_gate)
            {
                v = _latest!;
            }

            _show(v);
        }

        if (_ui is null)
        {
            Show(null);
        }
        else
        {
            _ui.Post(Show, null);
        }
    }
}
