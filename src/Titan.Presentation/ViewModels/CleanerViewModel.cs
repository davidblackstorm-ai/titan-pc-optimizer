using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VoltMachyne.Titan.Core.Cleaning;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Core.Utilities;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.Presentation.ViewModels;

public sealed partial class CleanerRowViewModel : ObservableObject
{
    public CleanerRowViewModel(CleanerRule rule) => Rule = rule;

    public CleanerRule Rule { get; }

    [ObservableProperty]
    private CleanerFinding? _finding;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private long? _extraBytes;

    public string Name => Rule.Name.Get(Loc.Instance.Language);

    public string Description => Rule.Kind == CleanerRuleKind.Informational && Rule.NotActionableReason is not null
        ? Rule.Description.Get(Loc.Instance.Language) + " " + Rule.NotActionableReason.Get(Loc.Instance.Language)
        : Rule.Description.Get(Loc.Instance.Language);

    public RiskLevel Risk => Rule.Risk;

    public string RiskText => Format.Risk(Rule.Risk);

    /// <summary>Card badge: «Sicuro» (green) for safe and low-risk categories, «Controlla» (amber) for anything else.</summary>
    public bool IsSafeBadge => Rule.Risk <= RiskLevel.Low;

    public string BadgeText => Loc.T(IsSafeBadge ? "cleaner.badge-safe" : "cleaner.badge-check");

    public string Glyph => Rule.Category switch
    {
        "temp" => "\uE81C",
        "dumps" => "\uE7BA",
        "logs" => "\uE9F9",
        "recyclebin" => "\uE74D",
        "browser" => "\uE774",
        _ => "\uE90F",
    };

    /// <summary>Size for the card: «—» before the analysis, the amount found after it.</summary>
    public string CardSizeText => Finding is null && ExtraBytes is null ? Loc.T("cleaner.card-not-scanned") : Format.Bytes(Bytes);

    public bool IsSelectable => Rule.Kind == CleanerRuleKind.Files && Finding?.IsActionable == true;

    /// <summary>Why the check box is grey: not analysed yet, nothing found, information only, or a Windows tool.</summary>
    public string NotSelectableReason => IsSelectable ? string.Empty : Rule.Kind switch
    {
        CleanerRuleKind.Informational => Loc.T("cleaner.why-info"),
        CleanerRuleKind.LaunchTool => Loc.T("cleaner.why-tool"),
        CleanerRuleKind.RecycleBin => Loc.T("cleaner.why-recyclebin"),
        _ when Finding is null => Loc.T("cleaner.why-not-scanned"),
        _ when Finding.StatusCode != ReasonCodes.Ok => Format.Reason(Finding.StatusCode),
        _ => Loc.T("cleaner.why-nothing"),
    };

    // The Recycle Bin's size is what Windows says is in it now (read again after emptying), never a scan's number.
    public long Bytes => Rule.Kind == CleanerRuleKind.RecycleBin ? ExtraBytes ?? 0 : Finding?.TotalBytes ?? ExtraBytes ?? 0;

    public string SizeText => Rule.Kind switch
    {
        CleanerRuleKind.Informational => Loc.T("cleaner.not-touched"),
        CleanerRuleKind.LaunchTool => Loc.T("cleaner.official-tool"),
        CleanerRuleKind.RecycleBin => ExtraBytes is null ? "—" : Format.Bytes(ExtraBytes.Value),
        _ when Finding is null => "—",
        _ when Finding.StatusCode != ReasonCodes.Ok => Format.Reason(Finding.StatusCode),
        _ => Loc.F("cleaner.size-items", Format.Bytes(Finding.TotalBytes), Finding.Items.Count),
    };

    public string SkippedText => Finding is null || Finding.SkippedByReason.Count == 0
        ? string.Empty
        : Loc.F("cleaner.skipped", string.Join(", ", Finding.SkippedByReason.Select(kv => $"{Format.Reason(kv.Key)}: {kv.Value}")));

    partial void OnFindingChanged(CleanerFinding? value) => RefreshTexts();

    partial void OnExtraBytesChanged(long? value) => RefreshTexts();

    public void RefreshTexts() => OnPropertyChanged(string.Empty);
}

public sealed partial class CleanerViewModel : PageViewModel
{
    private OperationPlan? _plan;

    public CleanerViewModel(TitanServices services)
        : base(services, "cleaning")
    {
        foreach (var r in services.Rules.Rules)
        {
            Rows.Add(new CleanerRowViewModel(r));
        }

        foreach (var row in Rows)
        {
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(CleanerRowViewModel.IsSelected))
                {
                    _plan = null;
                    PreviewItems.Clear();
                    OnPropertyChanged(nameof(TotalText));
                    OnPropertyChanged(nameof(FreeUpText));
                    OnPropertyChanged(nameof(HasPlan));
                }
            };
        }

        // Empty at first: the list is read from disk off the window's thread when the page opens (RefreshQuarantineAsync).
        QuarantineItems = [];
        RefreshExclusions();
    }

    public ObservableCollection<CleanerRowViewModel> Rows { get; } = [];

    /// <summary>The cards of the main view: only categories of files TITAN can put in the quarantine.</summary>
    public IEnumerable<CleanerRowViewModel> FileRows => Rows.Where(r => r.Rule.Kind == CleanerRuleKind.Files);

    /// <summary>The Recycle Bin: never in the main list, only as its own card (with the experimental functions on).</summary>
    public CleanerRowViewModel? RecycleRow => Rows.FirstOrDefault(r => r.Rule.Kind == CleanerRuleKind.RecycleBin);

    /// <summary>«Libera 1,2 GB» on the main button (or «Libera spazio» before anything is selected).</summary>
    public string FreeUpText => SelectedBytes > 0 ? Loc.F("cleaner.free-up-amount", Format.Bytes(SelectedBytes)) : Loc.T("cleaner.free-up");

    public ObservableCollection<string> PreviewItems { get; } = [];

    /// <summary>Replaced in one step (a single list change for the window), never filled item by item.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QuarantineText))]
    [NotifyPropertyChangedFor(nameof(OldQuarantineText))]
    [NotifyPropertyChangedFor(nameof(HasOldQuarantine))]
    private ObservableCollection<QuarantineItem> _quarantineItems = [];

    /// <summary>
    /// Advanced Mode only, off by default and for ONE run: after the cleanup, delete for good the files it just moved.
    /// It is the same two tested steps: the files are first moved into the quarantine (identity checked), then those
    /// exact copies — only this cleanup's, only inside Titan's own quarantine folder, never duplicates or plugins — are
    /// deleted after a final confirmation that shows count, size and «non recuperabile». The box is cleared after every
    /// run and never saved. In Simple Mode the quarantine is the only behaviour.
    /// </summary>
    [ObservableProperty]
    private bool _deletePermanently;

    /// <summary>After this many days in the quarantine, files are pointed out so the space can be freed (never deleted by themselves).</summary>
    public static readonly TimeSpan OldQuarantineAge = TimeSpan.FromDays(7);

    private IReadOnlyList<QuarantineItem> OldQuarantineItems => SelectOld(QuarantineItems, S.Clock.Now);

    /// <summary>The quarantined files older than <see cref="OldQuarantineAge"/>.</summary>
    /// <remarks>
    /// A removed plugin is one unit (never half a bundle freed and the other half restored later): its files count as old
    /// only when the newest of them is.
    /// </remarks>
    public static IReadOnlyList<QuarantineItem> SelectOld(IEnumerable<QuarantineItem> items, DateTimeOffset now)
    {
        var all = items.ToList();
        var pluginNewest = all.Where(i => i.Source == VoltMachyne.Titan.Core.Plugins.PluginRemoval.QuarantineSource)
            .GroupBy(i => i.OperationId ?? i.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Max(i => i.QuarantinedUtc), StringComparer.Ordinal);
        return all.Where(i => now - (i.Source == VoltMachyne.Titan.Core.Plugins.PluginRemoval.QuarantineSource ? pluginNewest[i.OperationId ?? i.Id] : i.QuarantinedUtc) > OldQuarantineAge).ToList();
    }

    public bool HasOldQuarantine => OldQuarantineItems.Count > 0;

    public string OldQuarantineText
    {
        get
        {
            var old = OldQuarantineItems;
            return old.Count == 0 ? string.Empty : Loc.F("cleaner.quarantine-old", Format.Bytes(old.Sum(i => i.Size)), old.Count, (int)OldQuarantineAge.TotalDays);
        }
    }

    public ObservableCollection<string> Exclusions { get; } = [];

    [ObservableProperty]
    private QuarantineItem? _selectedQuarantineItem;

    [ObservableProperty]
    private bool _hasScanned;

    public string RulesVersion => Loc.F("cleaner.rules-version", S.Rules.RulesVersion);

    public long SelectedBytes => Rows.Where(r => r.IsSelected && r.IsSelectable).Sum(r => r.Bytes);

    public string TotalText => Loc.F("cleaner.total", Format.Bytes(SelectedBytes));

    public bool HasPlan => _plan is not null && _plan.Actions.Count > 0;

    public string PlanText => _plan is null ? Loc.T("cleaner.preview-empty") : Loc.F("cleaner.preview-summary", _plan.Actions.Count, Format.Bytes(_plan.TotalBytes), Format.Risk(_plan.MaxRisk));

    public string QuarantineText => Loc.F("cleaner.quarantine-summary", QuarantineItems.Count, Format.Bytes(QuarantineItems.Sum(i => i.Size)));

    public override Task ActivateAsync() => RefreshQuarantineAsync();

    [RelayCommand]
    public async Task ScanAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        Status = Loc.T("cleaner.scanning");
        _plan = null;
        PreviewItems.Clear();
        try
        {
            var scanner = new CleanerScanner(S.FileSystem, S.Policy, S.Locations, S.Governor);
            var token = BeginWork();
            var rules = S.Rules;
            var r = await S.Sentinel.RunAsync("cleaner.scan", ct => Task.Run(() => scanner.ScanAsync(rules, null, ct), ct), TimeSpan.FromMinutes(10), token, pausable: true);
            if (!r.Ok)
            {
                Status = Format.Reason(r.Code);
                return;
            }

            foreach (var f in r.Value!)
            {
                var row = Rows.First(x => x.Rule.Id == f.Rule.Id);
                row.Finding = f;
                row.IsSelected = row.IsSelectable && f.Rule.DefaultSelected && !Settings.Exclusions.Contains(f.Rule.Id);
            }

            var rb = Rows.FirstOrDefault(x => x.Rule.Kind == CleanerRuleKind.RecycleBin);
            if (rb is not null)
            {
                rb.ExtraBytes = (await OffUiAsync("cleaner.recyclebin", () => S.RecycleBin.Query())).Value?.Bytes;
            }

            HasScanned = true;
            var found = Rows.Where(x => x.IsSelectable).Sum(x => x.Bytes);
            Status = Loc.F("cleaner.scan-done", Format.Bytes(found));
            S.Settings.Save(Settings with { LastCheckUtc = S.Clock.Now, LastCheckBytes = found });
        }
        finally
        {
            EndWork();
            IsBusy = false;
            OnPropertyChanged(nameof(TotalText));
            OnPropertyChanged(nameof(FreeUpText));
        }
    }

    /// <summary>"Rivedi selezione": builds the dry-run plan and shows the preview. Nothing is changed.</summary>
    [RelayCommand]
    public void Review()
    {
        var selected = Rows.Where(r => r.IsSelected && r.IsSelectable && r.Finding is not null).Select(r => r.Finding!).ToList();
        PreviewItems.Clear();
        if (selected.Count == 0)
        {
            _plan = null;
            Status = Loc.T("cleaner.nothing-selected");
        }
        else
        {
            _plan = CleanerScanner.CreatePlan(selected, S.Clock.Now);
            foreach (var a in _plan.Actions.Take(200))
            {
                PreviewItems.Add($"{a.Target}  ({Format.Bytes(a.SizeBytes)})");
            }

            if (_plan.Actions.Count > 200)
            {
                PreviewItems.Add(Loc.F("op.and-more", _plan.Actions.Count - 200));
            }
        }

        OnPropertyChanged(nameof(HasPlan));
        OnPropertyChanged(nameof(PlanText));
    }

    [RelayCommand]
    public async Task Execute()
    {
        if (_plan is null)
        {
            Review();
        }

        if (_plan is null)
        {
            return;
        }

        var permanent = DeletePermanently && CanModify;
        DeletePermanently = false; // one run only
        var report = await ConfirmAndExecuteAsync(_plan, permanent ? "cleaner.confirm-title-permanent" : "cleaner.confirm-title", noteKey: permanent ? "cleaner.permanent-note" : null);
        if (report is { Executed: true })
        {
            // Home's «da liberare» counts only what is still there after this cleanup.
            var left = Math.Max(0, S.Settings.Current.LastCheckBytes - report.BytesAffected);
            S.Settings.Save(S.Settings.Current with { LastCheckBytes = left, LastCleanupUtc = report.Succeeded > 0 ? S.Clock.Now : S.Settings.Current.LastCleanupUtc });
            _plan = null;
            PreviewItems.Clear();
            HasScanned = false;
            foreach (var r in Rows)
            {
                r.Finding = null;
                r.IsSelected = false;
            }

            await RefreshQuarantineAsync();
            OnPropertyChanged(nameof(HasPlan));
            OnPropertyChanged(nameof(PlanText));
            if (permanent)
            {
                var moved = QuarantineItems.Where(i => i.OperationId == report.PlanId && i.Source is not ("plugins" or "duplicates")
                    && WindowsPath.IsSameOrUnder(i.StoredPath, S.Quarantine.Root)).ToList();
                var cleaned = Status; // what the cleaning itself did
                if (moved.Count == 0 || !await PurgeItemsAsync(moved, "cleaner.purge-now-title",
                        Loc.F("cleaner.purge-now-summary", moved.Count, Format.Bytes(moved.Sum(i => i.Size)))))
                {
                    // Not deleted for good (declined, refused, nothing moved): the files are in the quarantine, never «nothing changed».
                    Status = cleaned + (moved.Count > 0 ? "\n" + Loc.T("cleaner.purge-kept") : string.Empty);
                }
            }
        }
    }

    /// <summary>Deletes for good only the files that are in the quarantine for more than 7 days, after confirmation.</summary>
    [RelayCommand]
    public async Task PurgeOldQuarantine()
    {
        await RefreshQuarantineAsync(); // the list may be older than the quarantine (an undo or a restore elsewhere)
        await PurgeItemsAsync(OldQuarantineItems, "cleaner.purge-title");
    }

    /// <summary>Restores the rows selected in the quarantine list (one or many); with none, the single selected item.</summary>
    [RelayCommand]
    public Task RestoreSelected(object? selection = null)
    {
        var items = selection is System.Collections.IEnumerable list && selection is not string
            ? list.OfType<QuarantineItem>().ToList()
            : SelectedQuarantineItem is { } one ? [one] : [];
        return RestoreItemsAsync(items);
    }

    [RelayCommand]
    public Task RestoreAll() => RestoreItemsAsync(QuarantineItems.ToList());

    /// <summary>Conflict-safe restore: a name taken again gets «(ripristinato)», never an overwrite (same plan as «Cronologia»).</summary>
    private async Task RestoreItemsAsync(IReadOnlyList<QuarantineItem> items)
    {
        items = await StillInQuarantineAsync(items);
        if (items.Count == 0)
        {
            Status = Loc.T("op.nothing-to-do");
            return;
        }

        var r = await OffUiAsync("cleaner.restore-plan", () => VoltMachyne.Titan.Core.History.HistoryService.PlanRestoreItems(items, S.Quarantine, S.FileSystem, S.Clock.Now, Loc.T("history.restored-suffix")), TimeSpan.FromMinutes(2));
        if (!r.Ok)
        {
            Status = Format.Reason(r.Code);
            return;
        }

        var (plan, keepBoth) = r.Value;
        var leftOut = VoltMachyne.Titan.Core.History.HistoryService.PluginItemsLeftOut(items);
        if (plan.Actions.Count == 0)
        {
            Status = leftOut > 0 ? Loc.F("cleaner.plugins-left-out", leftOut) : Loc.T("op.nothing-to-do");
            return;
        }

        var summary = Loc.F("history.confirm-restore", plan.Actions.Count, Format.Bytes(plan.Actions.Sum(a => a.SizeBytes)))
            + (leftOut > 0 ? "\n\n" + Loc.F("cleaner.plugins-left-out", leftOut) : string.Empty)
            + "\n\n" + string.Join("\n", plan.Actions.Take(8).Select(a => "• " + a.Target))
            + (plan.Actions.Count > 8 ? "\n" + Loc.F("op.and-more", plan.Actions.Count - 8) : string.Empty)
            + (keepBoth > 0 ? "\n\n" + Loc.F("history.keep-both", keepBoth) : string.Empty);
        await ConfirmAndExecuteAsync(plan, "cleaner.restore-title", summaryOverride: summary);
        await RefreshQuarantineAsync();
    }

    /// <summary>
    /// Only the copies still in the quarantine now (another page, e.g. «Cronologia», may have put some back meanwhile):
    /// the confirmation never lists files that are already home. The list on screen is refreshed when it was behind.
    /// </summary>
    private async Task<IReadOnlyList<QuarantineItem>> StillInQuarantineAsync(IReadOnlyList<QuarantineItem> items)
    {
        if (items.Count == 0)
        {
            return items;
        }

        var now = (await OffUiAsync("cleaner.quarantine-now", () => S.Quarantine.Items.Select(i => i.Id).ToHashSet(StringComparer.Ordinal))).Value;
        if (now is null)
        {
            return items;
        }

        var kept = items.Where(i => now.Contains(i.Id)).ToList();
        if (kept.Count != items.Count)
        {
            await RefreshQuarantineAsync();
        }

        return kept;
    }

    /// <summary>Permanent deletion of quarantined copies: separate plan, Medium risk, not reversible.</summary>
    [RelayCommand]
    public async Task PurgeQuarantine() => await PurgeItemsAsync(QuarantineItems.ToList(), "cleaner.purge-title");

    /// <returns>True when the deletion plan was carried out.</returns>
    private async Task<bool> PurgeItemsAsync(IReadOnlyList<QuarantineItem> items, string titleKey, string? summary = null)
    {
        items = await StillInQuarantineAsync(items);
        if (items.Count == 0 || !CanModify)
        {
            Status = items.Count == 0 ? Loc.T("op.nothing-to-do") : ReadOnlyReason;
            return false;
        }

        // Each stored copy is checked on disk off the window's thread (thousands after a large cleanup).
        var r = await OffUiAsync("cleaner.purge-plan", () => items.Select((it, i) =>
            new PlannedAction("p" + i, ActionKind.PurgeQuarantineItem, it.StoredPath, S.FileSystem.Probe(it.StoredPath)?.Identity, it.Size, RiskLevel.Medium, "purge", false,
                new Dictionary<string, string> { ["itemId"] = it.Id })).ToList(), TimeSpan.FromMinutes(2));
        if (!r.Ok || r.Value is null || r.Value.Count == 0)
        {
            Status = Format.Reason(r.Code);
            return false;
        }

        // Permanent: asked twice. First «what goes away for good», then the usual specific confirmation of the plan.
        if (!S.Dialogs.ConfirmOperation(Loc.T("cleaner.purge-first-title"), Loc.F("cleaner.purge-first", r.Value.Count, Format.Bytes(r.Value.Sum(a => a.SizeBytes))) + "\n\n" + Loc.T("op.not-reversible"), RiskLevel.Medium, Loc.T("cleaner.purge-first-button")))
        {
            Status = Loc.T("op.cancelled");
            return false;
        }

        var report = await ConfirmAndExecuteAsync(new OperationPlan("quarantine", "purge", S.Quarantine.Scope, r.Value, S.Clock.Now), titleKey, summaryOverride: summary);
        await RefreshQuarantineAsync();
        return report is { Executed: true };
    }

    [RelayCommand]
    public async Task EmptyRecycleBin()
    {
        if (!CanModify)
        {
            Status = ReadOnlyReason;
            return;
        }

        if (RefuseExperimental("recyclebin.empty", s => Status = s))
        {
            return;
        }

        var q = (await OffUiAsync("cleaner.recyclebin", () => S.RecycleBin.Query())).Value;
        if (S.Dialogs.ConfirmOperation(Loc.T("cleaner.recycle-title"), Loc.F("cleaner.recycle-summary", Format.Bytes(q?.Bytes ?? 0), q?.Items ?? 0), RiskLevel.Medium, Loc.T("op.confirm-button")))
        {
            if (BlockedNow("cleaner", "recyclebin"))
            {
                return;
            }

            if (!TryStartBusy())
            {
                return;
            }
            try
            {
                // No timeout here: once Windows starts emptying, stopping halfway would not undo anything.
                var r = await Task.Run(() => S.RecycleBin.Empty());
                S.Audit.Write("cleaner", "recyclebin.empty", r.Success ? "ok" : r.ReasonCode);
                Status = r.Success ? Loc.T("cleaner.recycle-done") : Format.Reason(r.ReasonCode);
                if (r.Success && RecycleRow is { } rb)
                {
                    // The card shows what is in the bin now, never the size from before it was emptied.
                    rb.ExtraBytes = (await OffUiAsync("cleaner.recyclebin", () => S.RecycleBin.Query())).Value?.Bytes;
                }
            }
            finally
            {
                IsBusy = false;
            }
        }
    }

    [RelayCommand]
    public async Task OpenDiskCleanup()
    {
        var ok = await S.Tools.LaunchOffUiAsync(OfficialTools.DiskCleanup());
        S.Audit.Write("cleaner", "tool.launch", ok ? "ok" : "failed", target: "cleanmgr.exe");
    }

    [RelayCommand]
    public void AddExclusion(CleanerRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        var ex = Settings.Exclusions.Contains(row.Rule.Id) ? Settings.Exclusions.Where(x => x != row.Rule.Id).ToList() : Settings.Exclusions.Append(row.Rule.Id).ToList();
        S.Settings.Save(Settings with { Exclusions = ex });
        RefreshExclusions();
        row.IsSelected = false;
    }

    /// <summary>
    /// Checks every quarantined file on disk (thousands after a large cleanup) off the window's thread, then shows the
    /// list in one step. Before, this ran on the window's thread and froze it for about 0.3 s on a 1-core PC.
    /// </summary>
    public async Task RefreshQuarantineAsync()
    {
        var r = await OffUiAsync("cleaner.quarantine", () =>
        {
            S.Quarantine.Reconcile(S.FileSystem);
            return S.Quarantine.Items.OrderByDescending(i => i.QuarantinedUtc).ToList();
        }, TimeSpan.FromMinutes(2));
        if (r.Ok && r.Value is not null)
        {
            QuarantineItems = new ObservableCollection<QuarantineItem>(r.Value);
        }

        RefreshExclusions();
    }

    public override void RefreshTexts()
    {
        base.RefreshTexts();
        foreach (var r in Rows)
        {
            r.RefreshTexts();
        }
    }

    private void RefreshExclusions()
    {
        Exclusions.Clear();
        foreach (var e in Settings.Exclusions)
        {
            Exclusions.Add(Rows.FirstOrDefault(r => r.Rule.Id == e)?.Name ?? e);
        }
    }
}
