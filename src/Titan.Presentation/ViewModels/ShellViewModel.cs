using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.Presentation.ViewModels;

public sealed record NavItem(string Key, string Glyph, string? SectionStart = null)
{
    public string Label => Loc.T("nav." + Key);

    /// <summary>Heading shown above the first item of a group of the sidebar ("Per produttori").</summary>
    public string? SectionLabel => SectionStart is null ? null : Loc.T("nav.section." + SectionStart);
}

public sealed record SearchHit(string FeatureKey, string PageKey)
{
    public string Label => Loc.T("feature." + FeatureKey);

    public string PageLabel => Loc.T("nav." + PageKey);
}

/// <summary>Main window: sidebar, search, right panel (Sentinel, VOLT Guard, Studio Protect, disk, CPU 60 s), footer.</summary>
public sealed partial class ShellViewModel : ObservableObject
{
    /// <summary>Searchable features: feature key → page.</summary>
    public static readonly IReadOnlyList<(string Feature, string Page)> FeatureIndex =
    [
        ("cleaner", "cleaning"), ("quarantine", "cleaning"), ("recyclebin", "cleaning"), ("diskcleanup", "cleaning"),
        ("startup", "performance"), ("processes", "performance"), ("services", "performance"), ("profiles", "performance"),
        ("disk", "files"), ("duplicates", "files"),
        ("doctor", "diagnostics"), ("events", "diagnostics"), ("sfc", "diagnostics"),
        ("antivirus", "security"), ("firewall", "security"), ("signature", "security"), ("guard", "security"),
        ("backup", "backup"), ("restore", "backup"),
        ("uninstall", "utilities"), ("updates", "utilities"), ("checksum", "utilities"), ("rename", "utilities"), ("locks", "utilities"), ("network", "utilities"), ("privacy", "utilities"),
        ("studio", "studio"), ("plugins", "plugins"), ("history", "history"), ("theme", "settings"), ("language", "settings"), ("audit", "settings"), ("help", "settings"),
    ];

    private readonly TitanServices _s;
    private readonly Dictionary<string, PageViewModel> _pages;

    public ShellViewModel(TitanServices services)
    {
        _s = services;
        Overview = new OverviewViewModel(services, Navigate);
        Cleaner = new CleanerViewModel(services);
        _pages = new Dictionary<string, PageViewModel>(StringComparer.Ordinal)
        {
            ["overview"] = Overview,
            ["cleaning"] = Cleaner,
            ["performance"] = new PerformanceViewModel(services),
            ["files"] = new FilesViewModel(services),
            ["diagnostics"] = new DiagnosticsViewModel(services),
            ["security"] = new SecurityViewModel(services),
            ["backup"] = new BackupViewModel(services),
            ["utilities"] = new UtilitiesViewModel(services),
            ["studio"] = new StudioViewModel(services),
            ["plugins"] = new PluginsViewModel(services),
            ["history"] = new HistoryViewModel(services),
            ["settings"] = new SettingsViewModel(services),
        };
        Nav =
        [
            new("overview", "\uE80F"), new("cleaning", "\uE74D"), new("performance", "\uE9D9"), new("files", "\uE8B7"), new("diagnostics", "\uE95E"),
            new("security", "\uE72E"), new("backup", "\uE896"), new("utilities", "\uE90F"),
            new("plugins", "\uE189", "producers"), new("studio", "\uE8D6"),
            new("history", "\uE81C", "app"),
            new("settings", "\uE713"),
        ];
        _selected = Nav[0];
        _current = Overview;
        Loc.Instance.LanguageChanged += (_, _) => RefreshTexts();
        // The pause switches the user saved (battery, full screen, music program) apply from the first second, not only
        // after one of them is changed again.
        services.Governor.EnabledPauseReasons = services.Settings.Current.EnabledPauseReasons;
        services.Settings.Changed += (_, _) =>
        {
            services.Governor.EnabledPauseReasons = services.Settings.Current.EnabledPauseReasons;
            RefreshTexts();
        };
        services.Governor.PauseStateChanged += (_, _) => OnPropertyChanged(nameof(PausedText));
        services.Sentinel.StateChanged += (_, _) => OnPropertyChanged(nameof(AdaptiveText));
    }

    /// <summary>
    /// Start-up check after a crash or power loss: every operation journal left behind is shown to the user, who chooses
    /// to keep what was done (the rest was never touched) or to roll back by restoring the files it moved to quarantine.
    /// Nothing is resumed automatically. Returns how many interrupted operations were found.
    /// </summary>
    /// <summary>First run: a banner (not a blocking dialog) explaining read-only start, confirmations and quarantine.</summary>
    private string? _quarantineProblem;

    /// <summary>Start-up: whether the quarantine list was damaged is checked off the window's thread first.</summary>
    public async Task<bool> ShowFirstRunNoticeAsync()
    {
        _quarantineProblem = await Task.Run(() => _s.Quarantine.IndexProblem);
        OnPropertyChanged(nameof(FirstRunText));
        return ShowFirstRunNotice();
    }

    public bool ShowFirstRunNotice()
    {
        // Settings that could not be read are always said, with what it means for the exclusions.
        FirstRunVisible = !_s.Settings.Current.FirstRunCompleted || _s.Settings.LoadProblem is not null || _quarantineProblem is not null;
        return FirstRunVisible;
    }

    [ObservableProperty]
    private bool _firstRunVisible;

    public string FirstRunTitle => Loc.T("firstrun.title");

    public string FirstRunText =>
        (_s.Settings.LoadProblem is { } problem ? Loc.T(problem) + "\n\n" : string.Empty)
        + (_quarantineProblem is { } q ? Loc.T(q) + "\n\n" : string.Empty)
        + Loc.T("firstrun.text");

    [RelayCommand]
    public void DismissFirstRun()
    {
        FirstRunVisible = false;
        _s.Settings.Save(_s.Settings.Current with { FirstRunCompleted = true });
    }

    public async Task<int> HandleInterruptedOperations()
    {
        if (_s.JournalDirectory is null)
        {
            return 0;
        }

        var dir = _s.JournalDirectory;
        var recycles = await Task.Run(() =>
        {
            try
            {
                return _s.RecoverInterruptedRecycles();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        });
        foreach (var r in recycles)
        {
            _s.Audit.Write("sentinel", "recycle.safety-link", r.PutBack ? "restored" : "tidied", target: r.Path);
        }

        if (recycles.Where(r => r.PutBack).Select(r => r.Path).ToList() is { Count: > 0 } back)
        {
            // A file Windows had deleted for good during an interrupted Recycle (or one deleted since): never silently back.
            _s.Dialogs.Info(Loc.T("recovery.title"), Loc.F("recovery.recycle-put-back", string.Join("\n", back)));
        }
        var scan = await Task.Run(() =>
        {
            _s.Quarantine.Reconcile(_s.FileSystem);
            for (var i = 0; i < 3 && _s.Quarantine.ListIncomplete && _s.Quarantine.IndexProblem == "quarantine.index-unreadable"; i++)
            {
                Thread.Sleep(150); // held for a moment at boot (antivirus, indexer): read again
                _s.Quarantine.Reconcile(_s.FileSystem);
            }

            return (Journals: OperationExecutor.FindInterrupted(dir), Incomplete: _s.Quarantine.ListIncomplete, Damaged: _s.Quarantine.ListDamaged);
        });
        var listIncomplete = scan.Incomplete;
        // A damaged list (copy kept): entries that could not be used are missing for good, so counts from it are never
        // given as the whole truth: every message about this operation says so.
        var listDamagedNote = "\n\n" + Loc.T("recovery.list-damaged-note");
        var handled = new HashSet<string>(StringComparer.Ordinal); // groups already dealt with in this run
        var deferred = new HashSet<string>(StringComparer.Ordinal); // groups left for the next start: not asked twice now
        foreach (var j in scan.Journals)
        {
            if (listIncomplete)
            {
                // The quarantine list could not be read whole: this operation's files may be there without their records
                // showing. Never «0 files» or «nothing to restore» on that basis, never a journal dropped: said once, and
                // asked when the list reads again.
                if (!j.WaitNoticeShown)
                {
                    _s.Dialogs.Info(Loc.T("recovery.title"), Loc.F("recovery.list-unreadable", j.Title, Format.Date(j.StartedUtc)));
                    _s.Audit.Write("sentinel", "operation.interrupted", "wait:quarantine-list", j.PlanId, detail: j.Title);
                    _ = await Task.Run(() => OperationExecutor.MarkWaitNoticeShown(dir, j));
                }

                continue; // every journal is kept, untouched (none narrowed or dismissed)
            }

            // A removal's own files, or (for a restore interrupted half-way) the files of the groups it was putting back.
            // Read again for each journal: an earlier one in this run may have put them back already.
            var restoring = j.Groups is { Count: > 0 };
            var own = restoring ? j.Groups! : (IReadOnlyList<string>)[j.PlanId];
            if (own.All(handled.Contains))
            {
                // Every group of this journal was already dealt with by an earlier journal in this run: nothing to ask again.
                _s.Audit.Write("sentinel", "operation.interrupted", "handled:same-files", j.PlanId, detail: j.Title);
                OperationExecutor.DismissInterrupted(dir, j.PlanId);
                continue;
            }

            // Groups an earlier journal of this start already dealt with (put back, or explained as reinstalled) are taken out of
            // this one for good, so a kept journal never raises them again at a later start.
            var already = restoring ? own.Where(handled.Contains).ToList() : [];
            if (already.Count > 0)
            {
                OperationExecutor.NarrowInterrupted(dir, j, already);
            }

            var groups = own.Append(j.PlanId).Distinct(StringComparer.Ordinal).Where(g => !handled.Contains(g)).ToHashSet(StringComparer.Ordinal);
            var items = await Task.Run(() => _s.Quarantine.Items.Where(i => i.OperationId is { } op && groups.Contains(op)).ToList());
            var itemGroups = items.Select(i => i.OperationId!).ToHashSet(StringComparer.Ordinal);
            if (itemGroups.Overlaps(deferred))
            {
                // Some of these files were just left for the next start (another journal about them): never asked twice in one
                // start, and never split (a plugin restore stays whole). This journal is kept for the next start too.
                deferred.UnionWith(itemGroups);
                continue;
            }

            // Per plugin (group): one whose own place is taken again (a newer copy installed) can never go back whole. It is
            // explained by name and left out; every other plugin and file of this journal is handled as usual.
            var taken = await Task.Run(() => items.Where(i => i.Source == VoltMachyne.Titan.Core.Plugins.PluginRemoval.QuarantineSource)
                .GroupBy(i => i.OperationId!).Where(g => g.Any(i => _s.FileSystem.Probe(i.OriginalPath) is not null)).Select(g => g.Key).ToHashSet(StringComparer.Ordinal));
            if (taken.Count > 0)
            {
                var names = string.Join(", ", items.Where(i => taken.Contains(i.OperationId!)).Select(i => PluginName(i.OriginalPath)).Distinct(StringComparer.OrdinalIgnoreCase));
                _s.Dialogs.Info(Loc.T("recovery.title"), Loc.F(restoring ? "recovery.plugin-mixed" : "recovery.plugin-taken", names));
                _s.Audit.Write("sentinel", "operation.interrupted", "plugin-taken", j.PlanId, detail: names);
                handled.UnionWith(taken);
                OperationExecutor.NarrowInterrupted(dir, j, taken.Concat(already).ToList()); // explained once: not raised again at the next start
                items = items.Where(i => !taken.Contains(i.OperationId!)).ToList();
                itemGroups.ExceptWith(taken);
                if (items.Count == 0)
                {
                    handled.UnionWith(groups);
                    OperationExecutor.DismissInterrupted(dir, j.PlanId);
                    continue;
                }
            }

            void Defer() => deferred.UnionWith(itemGroups);
            var plugins = items.Any(i => i.Source == VoltMachyne.Titan.Core.Plugins.PluginRemoval.QuarantineSource);

            var title = Loc.T("recovery.title");
            // Only for an operation that puts files in the quarantine (never a Recycle Bin, start-up or rename journal).
            var damagedNote = scan.Damaged && (restoring || items.Count > 0 || j.ModuleId is "cleaner" or "plugins" or "items" or "quarantine" or "history") ? listDamagedNote : string.Empty;
            var summary = Loc.F(restoring ? "recovery.summary-restore" : "recovery.summary", j.Title, Format.Date(j.StartedUtc), j.Completed.Count, items.Count) + damagedNote;
            var refusal = _s.ModificationRefusal;
            if (items.Count > 0 && refusal is RefusalCodes.LocationsUnknown or RefusalCodes.SettingsUncertain or RefusalCodes.SettingsUnreadable)
            {
                // Changes stay off until TITAN can see the Windows folders again, or until the protections are checked in
                // Settings; a restart changes neither. Said once (never a question that can only be refused), the journal
                // and the quarantine records are kept, and the question comes back only when changes are possible.
                if (!j.WaitNoticeShown)
                {
                    var locations = refusal == RefusalCodes.LocationsUnknown;
                    _s.Dialogs.Info(title, summary + "\n\n" + _s.ModificationRefusalText + "\n\n" + Loc.T("recovery.locations-kept"));
                    _s.Audit.Write("sentinel", "operation.interrupted", locations ? "wait:locations" : "wait:protections", j.PlanId, detail: j.Title);
                    _ = await Task.Run(() => OperationExecutor.MarkWaitNoticeShown(dir, j)); // in the journal: survives log rotation
                }

                Defer();
                continue;
            }

            if (items.Count == 0)
            {
                // A batch rename moves no file to the quarantine: the names already changed stay, and Cronologia can put them back.
                var next = restoring ? "recovery.restore-done" : j.ModuleId == "rename" ? "recovery.rename-partial" : "recovery.nothing-to-restore";
                _s.Dialogs.Info(title, damagedNote.Length > 0 ? summary : summary + "\n\n" + Loc.T(next));
            }
            else if (_s.Dialogs.ConfirmOperation(title, summary + "\n\n" + Loc.T(plugins ? "recovery.choice-plugin" : restoring ? "recovery.choice-restore" : "recovery.choice"), RiskLevel.Safe,
                         Loc.T(restoring ? "recovery.finish-restore" : "recovery.rollback")))
            {
                if (!_s.ModificationsAllowed)
                {
                    _s.Dialogs.Info(title, _s.ModificationRefusal is RefusalCodes.SettingsUncertain or RefusalCodes.SettingsUnreadable
                        ? _s.ModificationRefusalText + "\n\n" + Loc.T("recovery.later-kept")
                        : Loc.T("recovery.need-advanced"));
                    Defer();
                    continue; // keep the journal: the user is asked again at the next start
                }

                var actions = items.Select((it, i) => new PlannedAction("r" + i, ActionKind.RestoreQuarantineItem, it.OriginalPath, null, it.Size, RiskLevel.Safe, "recovery", true, new Dictionary<string, string> { ["itemId"] = it.Id, ["group"] = it.OperationId ?? it.Id })).ToList();
                // A removed plugin goes back whole or not at all (never a half bundle in a plugin folder).
                var plan = new OperationPlan("quarantine", "recovery", _s.Quarantine.Scope, actions, _s.Clock.Now) { Transactional = plugins };
                var confirmation = Confirmation.For(plan, actions.Select(a => a.Id), RiskLevel.Safe, _s.Clock.Now);
                var report = await Task.Run(() => _s.Running.Execute(_s.Executor, plan, confirmation));
                if (!report.Executed)
                {
                    // Refused (log or journal not writable, safe mode…): nothing moved; asked again at the next start.
                    _s.Dialogs.Info(title, Loc.F("recovery.refused", Format.Reason(report.RefusalCode)));
                    Defer();
                    continue;
                }

                if (report.Outcomes.Any(o => o.ReasonCode == VoltMachyne.Titan.Core.Plugins.PluginRemoval.DawRunning))
                {
                    _s.Dialogs.Info(title, Loc.T("recovery.daw-later"));
                    Defer();
                    continue; // keep the journal: asked again at the next start, when no music program is open
                }

                _s.Dialogs.Info(title, Loc.F("recovery.rolled-back", report.Succeeded, report.Skipped + report.Failed) + PageViewModel.ReasonsText(report) + damagedNote);
                if (plugins && report.Succeeded == 0)
                {
                    Defer();
                    continue; // all-or-nothing plugin restore that could not finish: asked again, never left half done
                }
            }
            else if (plugins || restoring)
            {
                // Never «keep» half a plugin or half a restore: nothing changes now and the question comes back next time.
                _s.Dialogs.Info(title, Loc.T("recovery.later"));
                Defer();
                continue;
            }
            else
            {
                _s.Dialogs.Info(title, Loc.T("recovery.kept"));
            }

            handled.UnionWith(groups);
            _s.Audit.Write("sentinel", "operation.interrupted", "handled", j.PlanId, detail: j.Title);
            OperationExecutor.DismissInterrupted(dir, j.PlanId);
        }

        await Cleaner.RefreshQuarantineAsync();
        return scan.Journals.Count;
    }

    /// <summary>A plugin's name from one of its files: the bundle folder (Foo.vst3) or the file itself.</summary>
    internal static string PluginName(string path)
    {
        var parts = path.Split('\\');
        var bundle = parts.FirstOrDefault(p => p.EndsWith(".vst3", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".clap", StringComparison.OrdinalIgnoreCase));
        return System.IO.Path.GetFileNameWithoutExtension(bundle ?? parts[^1]);
    }

    public IReadOnlyList<NavItem> Nav { get; }

    public OverviewViewModel Overview { get; }

    public CleanerViewModel Cleaner { get; }

    public IReadOnlyDictionary<string, PageViewModel> Pages => _pages;

    /// <summary>The resource governor, for the window's motion decisions (no animation on weak PCs or while paused).</summary>
    public VoltMachyne.Titan.Core.Resources.ResourceGovernor Governor => _s.Governor;

    /// <summary>The animation choice in Settings («auto», «full», «reduced», «off»).</summary>
    public string MotionSetting => _s.Settings.Current.Motion;

    public ObservableCollection<SearchHit> SearchResults { get; } = [];

    public ObservableCollection<double> CpuHistory => Overview.Cpu.History;

    [ObservableProperty]
    private NavItem _selected;

    [ObservableProperty]
    private PageViewModel _current;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _isHelpOpen;

    public bool IsDemo => _s.IsDemo;

    public bool IsSafeMode => _s.Sentinel.InSafeMode;

    /// <summary>Shown in the top bar only in safe mode (no modes otherwise: one interface for everybody).</summary>
    public string ModeBadge => IsSafeMode ? Loc.T("mode.badge-safe") : string.Empty;

    public string AdaptiveText => _s.Sentinel.State.Modules.Values.Any(m => m.State != Core.Sentinel.CircuitState.Closed)
        ? Loc.F("sentinel.modules-isolated", _s.Sentinel.State.Modules.Values.Count(m => m.State != Core.Sentinel.CircuitState.Closed))
        : Loc.F("sentinel.adaptive", Loc.T("profile." + _s.Settings.Current.Profile.ToString().ToLowerInvariant()));

    public string FileProtectionText => _s.LocationsValid ? Loc.T("sentinel.file-protection-on") : Loc.T("sentinel.file-protection-limited");

    public string PausedText
    {
        get
        {
            var r = _s.Governor.LastPauseReason;
            if (r == PauseReason.None)
            {
                return Loc.T("sentinel.no-pause");
            }

            var parts = new List<string>();
            foreach (var flag in new[] { PauseReason.Fullscreen, PauseReason.DawRunning, PauseReason.OnBattery, PauseReason.User })
            {
                if (r.HasFlag(flag))
                {
                    parts.Add(Loc.T("pause." + flag.ToString().ToLowerInvariant()));
                }
            }

            return Loc.F("sentinel.paused", string.Join(", ", parts));
        }
    }

    /// <summary>Header chip: TITAN's own safety (never an antivirus or «real-time» claim).</summary>
    /// <summary>OK only when changes really are allowed: safe mode, unknown Windows folders and uncertain settings all show read-only.</summary>
    public bool StatusOk => _s.ModificationsAllowed;

    public string StatusChipText => Loc.T(StatusOk ? "status.chip-ok" : IsSafeMode ? "status.chip-safe-mode" : "status.chip-read-only");

    public string StudioProtectText => Loc.T("studio.protect-always");

    public double SystemDiskPercent => SystemDisk?.UsedPercent ?? 0;

    public string SystemDiskText => SystemDisk is { } d ? Loc.F("panel.disk", d.Name, Format.Bytes(d.FreeBytes), Format.Bytes(d.TotalBytes)) : "—";

    public string CpuNowText => Format.Percent(Overview.Last?.CpuPercent);

    public string HelpText => Current.HelpText;

    private DiskInfo? SystemDisk => Overview.Last?.Disks.FirstOrDefault(d => d.IsSystem);

    /// <summary>UI timer tick: one measured sample per second; paused work does not stop metrics (they are cheap).</summary>
    public void Tick()
    {
        var snap = _s.Metrics.Sample();
        _s.Governor.Evaluate();
        ApplyTick(snap);
    }

    private int _ticking;

    /// <summary>
    /// The once-a-second refresh used by the window: sampling (and the fullscreen/DAW/battery check) runs off the UI
    /// thread with a time limit, and a tick is skipped, never queued, while the previous one is still running.
    /// </summary>
    public async Task TickAsync()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1)
        {
            return;
        }

        try
        {
            // The pause check runs on its own: a metrics reading that hangs (WMI) never leaves the pause state stale.
            await _s.Sentinel.RunAsync("governor", _ => Task.Run(() => _s.Governor.Evaluate()), TimeSpan.FromSeconds(5));
            var r = await _s.Sentinel.RunAsync("metrics", _ => Task.Run(() => _s.Metrics.Sample()), TimeSpan.FromSeconds(5));
            if (r.Ok && r.Value is not null)
            {
                ApplyTick(r.Value);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    private void ApplyTick(SystemSnapshot snap)
    {
        Overview.Apply(snap);
        OnPropertyChanged(nameof(SystemDiskPercent));
        OnPropertyChanged(nameof(SystemDiskText));
        OnPropertyChanged(nameof(CpuNowText));
        OnPropertyChanged(nameof(PausedText));
        OnPropertyChanged(nameof(StatusOk));
        OnPropertyChanged(nameof(StatusChipText));
        OnPropertyChanged(nameof(ModeBadge));
    }

    /// <summary>Navigates to a page key; "cleaning:scan" also starts the (read-only) analysis.</summary>
    public void Navigate(string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var parts = target.Split(':');
        var item = Nav.FirstOrDefault(n => n.Key == parts[0]);
        if (item is null)
        {
            return;
        }

        Selected = item;
        if (parts.Length > 1 && parts[1] == "scan")
        {
            _ = Cleaner.ScanAsync();
        }
    }

    partial void OnSelectedChanged(NavItem value)
    {
        if (value is not null && _pages.TryGetValue(value.Key, out var page))
        {
            Current = page;
            _ = page.ActivateAsync();
            if (value.Key == "overview")
            {
                _ = Cleaner.RefreshQuarantineAsync(); // the Home notice on old quarantine counts what is there now
            }
            OnPropertyChanged(nameof(HelpText));
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        SearchResults.Clear();
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        foreach (var (f, p) in FeatureIndex)
        {
            var hit = new SearchHit(f, p);
            if (hit.Label.Contains(value, StringComparison.CurrentCultureIgnoreCase) || hit.PageLabel.Contains(value, StringComparison.CurrentCultureIgnoreCase)
                || Loc.T("feature." + f + ".keywords").Contains(value, StringComparison.CurrentCultureIgnoreCase))
            {
                SearchResults.Add(hit);
            }
        }
    }

    [RelayCommand]
    public void OpenSearchHit(SearchHit? hit)
    {
        if (hit is not null)
        {
            Navigate(hit.PageKey);
            SearchText = string.Empty;
        }
    }

    [RelayCommand]
    public void NavigateTo(string? key)
    {
        if (key is not null)
        {
            Navigate(key);
        }
    }

    [RelayCommand]
    public void ToggleHelp() => IsHelpOpen = !IsHelpOpen;

    private void RefreshTexts()
    {
        OnPropertyChanged(string.Empty);
        var nav = Selected;
        foreach (var n in Nav)
        {
            _ = n.Label;
        }

        Selected = nav;
    }
}
