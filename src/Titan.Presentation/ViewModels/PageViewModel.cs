using System.Collections;
using VoltMachyne.Titan.Core.Duplicates;
using VoltMachyne.Titan.Core.Exclusions;
using VoltMachyne.Titan.Core.Items;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Core.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VoltMachyne.Titan.Core.Sentinel;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.Presentation.ViewModels;

/// <summary>Base for pages: language refresh, busy/status text, and the shared confirm-then-execute flow of Safeguard X.</summary>
public abstract partial class PageViewModel : ObservableObject
{
    protected PageViewModel(TitanServices services, string key)
    {
        S = services;
        Key = key;
        Loc.Instance.LanguageChanged += (_, _) => RefreshTexts();
        S.Settings.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(CanModify));
            OnPropertyChanged(nameof(IsReadOnly));
            OnPropertyChanged(nameof(ReadOnlyReason));
            OnPropertyChanged(nameof(ExperimentalOn));
            OnPropertyChanged(nameof(ExperimentalNote));
        };
        var ui = SynchronizationContext.Current;

        // Safe mode can start in the middle of a session (a hang, an unexpected error): every page's buttons follow at once.
        S.Sentinel.StateChanged += (_, _) =>
        {
            void Raise()
            {
                OnPropertyChanged(nameof(CanModify));
                OnPropertyChanged(nameof(IsReadOnly));
                OnPropertyChanged(nameof(ReadOnlyReason));
                OnModificationStateChanged();
            }

            if (ui is null || SynchronizationContext.Current == ui)
            {
                Raise();
            }
            else
            {
                ui.Post(_ => Raise(), null);
            }
        };
        S.Sentinel.ModuleUnavailable += (_, e) =>
        {
            if (!e.ModuleId.StartsWith(Key + ".", StringComparison.Ordinal))
            {
                return;
            }

            void Show()
            {
                LoadFailed = true;
                UnavailableText = Loc.F(e.Code == "sentinel.circuit-open" ? "page.suspended" : e.Code == "sentinel.timeout" ? "page.timeout" : "page.module-error", e.ModuleId);
            }

            if (ui is null || SynchronizationContext.Current == ui)
            {
                Show();
            }
            else
            {
                ui.Post(_ => Show(), null);
            }
        };
    }

    /// <summary>A Windows component did not answer in time (or failed): the page says so and offers «Riprova».</summary>
    [ObservableProperty]
    private bool _loadFailed;

    [ObservableProperty]
    private string _unavailableText = string.Empty;

    [RelayCommand]
    public async Task Retry()
    {
        LoadFailed = false;
        UnavailableText = string.Empty;
        await ActivateAsync();
    }

    public string Key { get; }

    public string Title => Loc.T("nav." + Key);

    public string HelpText => Loc.T("help." + Key);

    public TitanServices S { get; }

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _status = string.Empty;

    /// <summary>
    /// Changes are possible everywhere outside safe mode — there is one interface for everybody. Safety comes from the
    /// defaults (safe items pre-selected, «Controlla» items not), the preview, one clear confirmation that says what happens
    /// and whether it can be undone, and Safeguard X in the backend.
    /// </summary>
    public bool CanModify => S.ModificationsAllowed;

    /// <summary>One click from the «Sperimentale» note: turns the experimental features on, after a warning.</summary>
    [RelayCommand]
    public void EnableExperimental()
    {
        if (ExperimentalOn)
        {
            return;
        }

        if (S.Dialogs.ConfirmOperation(Loc.T("experimental.enable-title"), Loc.T("experimental.enable-text"), RiskLevel.Medium, Loc.T("experimental.enable-button")))
        {
            S.Settings.Save(S.Settings.Current with { ExperimentalFeatures = true });
            S.Audit.Write(Key, "experimental.on", "from-page");
        }
    }

    /// <summary>Experimental (not yet tried on a Windows 10/11 PC) changes are allowed only when the user turned them on.</summary>
    public bool ExperimentalOn => S.Settings.Current.ExperimentalFeatures;

    /// <summary>Shown next to an experimental action while it is off.</summary>
    public string ExperimentalNote => ExperimentalOn ? string.Empty : Loc.T("experimental.reason");

    /// <summary>True (and the reason shown) when an experimental change must not run.</summary>
    protected bool RefuseExperimental(string feature, Action<string> show)
    {
        ArgumentNullException.ThrowIfNull(show);
        if (ExperimentalOn)
        {
            return false;
        }

        show(Loc.T("experimental.reason"));
        S.Audit.Write(Key, "experimental.refused", feature);
        return true;
    }

    /// <summary>Only safe mode stops changes: the page banner says so and how to leave it.</summary>
    public string ReadOnlyReason => S.ModificationRefusalText;

    public bool IsReadOnly => !CanModify;

    public virtual void RefreshTexts() => OnPropertyChanged(string.Empty);

    /// <summary>Called when the page becomes visible.</summary>
    public virtual Task ActivateAsync() => Task.CompletedTask;

    /// <summary>Preview → specific confirmation → execution → report, entirely through the backend executor.</summary>
    /// <summary>Default time limit for one call to Windows (WMI, Event Log, Restart Manager, registry, shell).</summary>
    public static readonly TimeSpan ProviderTimeout = TimeSpan.FromSeconds(15);

    private CancellationTokenSource? _work;

    [ObservableProperty]
    private bool _canCancel;

    /// <summary>Stops the running scan or operation of this page. What was already done stays done (and restorable).</summary>
    [RelayCommand]
    public void Cancel() => _work?.Cancel();

    /// <summary>
    /// One job at a time on a page: starts one only if nothing else of this page is running (its own «finally» would
    /// otherwise clear the busy state and «Interrompi» of the other). Says why when it does not start.
    /// </summary>
    protected bool TryStartBusy(bool say = true)
    {
        if (IsBusy)
        {
            if (say)
            {
                Status = Loc.T("page.busy-wait");
            }

            return false;
        }

        IsBusy = true;
        return true;
    }

    protected CancellationToken BeginWork()
    {
        _work?.Dispose();
        _work = new CancellationTokenSource();
        CanCancel = true;
        return _work.Token;
    }

    protected void EndWork() => CanCancel = false;

    /// <summary>Runs a call to Windows off the UI thread, with a time limit and the page's cancellation.</summary>
    protected Task<ModuleResult<T>> OffUiAsync<T>(string moduleId, Func<T> call, TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        S.Sentinel.RunAsync(moduleId, ct => Task.Run(call, ct), timeout ?? ProviderTimeout, cancellationToken);

    // ---- Per-row actions («⋯» menu and right click): the same five, with the same plain names, on every list of files. ----

    /// <summary>The folder a page analysed: per-row quarantine never reaches outside it. Null: the page offers no quarantine.</summary>
    protected virtual string? ItemScope => null;

    /// <summary>The scope for these rows (a page with two analyses, e.g. largest files and duplicates, picks the one they belong to).</summary>
    protected virtual string? ItemScopeFor(IReadOnlyList<string> paths) => ItemScope;

    /// <summary>A page-specific reason to refuse a quarantine before any confirmation (e.g. the last copy of a duplicate). Null: allowed.</summary>
    protected virtual string? RefuseQuarantine(IReadOnlyList<string> paths) => null;

    /// <summary>
    /// Groups of other copies of which at least one must still be on the disk after the move (duplicates: never the last
    /// copy). Taken from the list on the window's thread; checked on the disk off it (a sleeping USB drive never freezes
    /// the window). Empty: nothing to check.
    /// </summary>
    protected virtual IReadOnlyList<IReadOnlyList<string>> CopiesThatMustStay(IReadOnlyList<string> paths) => [];

    /// <summary>The text shown when no copy of a group would be left.</summary>
    protected virtual string LastCopyText => Loc.T("files.last-copy");

    /// <summary>Called after files really went to the quarantine, so the page can take their rows out.</summary>
    protected virtual void OnItemsRemoved(IReadOnlyCollection<string> paths)
    {
    }

    /// <summary>The path of a row: a text, a known row type, or (for multi-selection) a list of those.</summary>
    public static IReadOnlyList<string> PathsOf(object? item) => item switch
    {
        null => [],
        string s => [s],
        LargeFile f => [f.Path],
        FolderSize f => [f.Path],
        IItemPath p => [p.ItemPath],
        InstalledProgram { InstallLocation: { Length: > 0 } dir } => [dir],
        ProcessEntry { Path: { Length: > 0 } exe } => [exe],
        IEnumerable list => list.Cast<object?>().SelectMany(PathsOf).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        _ => [],
    };

    /// <summary>What the menu can do for this row, with the reason for each greyed entry.</summary>
    public ItemCapabilities ItemCapabilitiesFor(object? item) =>
        ItemActions.Capabilities(S.Policy, S.FileSystem, PathsOf(item).FirstOrDefault(), ItemScope ?? S.Locations.CurrentUserProfile, S.Quarantine.Root);

    /// <summary>
    /// The checks behind a row's menu touch the disk (a sleeping external drive can take seconds to answer): they run off the
    /// window's thread, so a slow disk never freezes the window or trips the hang watchdog.
    /// </summary>
    private async Task<ItemCapabilities?> CapabilitiesOffUiAsync(string path)
    {
        var r = await OffUiAsync("items.check", () => ItemCapabilitiesFor(path), TimeSpan.FromSeconds(30));
        if (r.Value is null)
        {
            Status = Format.Reason(r.Code);
        }

        return r.Value;
    }

    [RelayCommand]
    public async Task OpenItem(object? item)
    {
        var path = PathsOf(item).FirstOrDefault();
        if (path is null)
        {
            return;
        }

        if (await CapabilitiesOffUiAsync(path) is not { } c)
        {
            return;
        }

        if (!c.CanOpen)
        {
            Status = Format.Reason(c.OpenReason);
            return;
        }

        var path2 = c.Path;
        Status = await Task.Run(() => S.Shell.Open(path2)) ? string.Empty : Loc.T("items.open-failed"); // off the window's thread
    }

    [RelayCommand]
    public async Task RevealItem(object? item)
    {
        var path = PathsOf(item).FirstOrDefault();
        // Off the window's thread: a sleeping USB disk can take seconds to answer.
        var (c, ok) = await Task.Run(() =>
        {
            var c = WindowsPath.Canonicalize(path);
            return (c, c.Allowed && c.CanonicalPath is not null && S.Shell.Reveal(c.CanonicalPath));
        });
        if (!c.Allowed || c.CanonicalPath is null)
        {
            Status = Format.Reason(c.ReasonCode);
            return;
        }

        Status = ok ? string.Empty : Loc.T("items.open-failed");
    }

    /// <summary>«Copia percorso»: the full path of the row, for an e-mail or a forum post. Changes nothing.</summary>
    [RelayCommand]
    public void CopyItemPath(object? item)
    {
        var path = PathsOf(item).FirstOrDefault();
        if (path is not null)
        {
            Status = S.Dialogs.CopyText(path) ? Loc.F("items.copied", path) : Loc.T("plugins.copy-failed");
        }
    }

    /// <summary>«Copia nome»: only the file or folder name.</summary>
    [RelayCommand]
    public void CopyItemName(object? item)
    {
        var path = PathsOf(item).FirstOrDefault();
        if (path is not null)
        {
            var name = path.TrimEnd('\\')[(path.TrimEnd('\\').LastIndexOf('\\') + 1)..];
            Status = S.Dialogs.CopyText(name) ? Loc.F("items.copied", name) : Loc.T("plugins.copy-failed");
        }
    }

    /// <summary>«Proprietà»: Windows' own window for the file (size, dates, security). TITAN changes nothing there.</summary>
    [RelayCommand]
    public async Task ItemProperties(object? item)
    {
        var path = PathsOf(item).FirstOrDefault();
        if (path is null)
        {
            return;
        }

        var (c, ok) = await Task.Run(() =>
        {
            var c = WindowsPath.Canonicalize(path);
            return (c, c.Allowed && c.CanonicalPath is not null && S.Shell.Properties(c.CanonicalPath));
        });
        Status = !c.Allowed ? Format.Reason(c.ReasonCode) : ok ? string.Empty : Loc.T("items.open-failed");
    }

    [RelayCommand]
    public async Task QuarantineItemAsync(object? item)
    {
        var paths = PathsOf(item);
        var scope = ItemScopeFor(paths);
        if (paths.Count == 0 || scope is null)
        {
            Status = Loc.T("items.select-first");
            return;
        }

        if (RefuseQuarantine(paths) is { } refused)
        {
            Status = refused;
            return;
        }

        // The preview probes every chosen file (reparse points, links, identity): off the window's thread, as does the
        // check that a copy of each duplicate group stays on the disk.
        var mustStay = CopiesThatMustStay(paths);
        var planned = await OffUiAsync("items.preview", () =>
            mustStay.Any(g => !g.Any(p => S.FileSystem.Probe(p) is not null))
                ? null
                : ItemActions.PlanQuarantine(S.Policy, S.FileSystem, scope, paths, S.Clock.Now, S.Quarantine.Root));
        if (planned.Ok && planned.Value is null)
        {
            Status = LastCopyText;
            return;
        }

        if (planned.Value is not { } plan)
        {
            Status = Format.Reason(planned.Code);
            return;
        }

        var ok = plan.Actions.Where(a => a.Risk != RiskLevel.Blocked).ToList();
        if (ok.Count == 0)
        {
            Status = Format.Reason(plan.Actions.First().ReasonCode);
            return;
        }

        var blocked = plan.Actions.Count - ok.Count;
        var report = await ConfirmAndExecuteAsync(plan, "items.confirm-quarantine", ok.Select(a => a.Id),
            Loc.F("items.confirm-quarantine-text", ok.Count, Format.Bytes(ok.Sum(a => a.SizeBytes)))
            + "\n\n" + string.Join("\n", ok.Take(8).Select(a => "• " + a.Target))
            + (ok.Count > 8 ? "\n" + Loc.F("op.and-more", ok.Count - 8) : string.Empty)
            + (blocked > 0 ? "\n\n" + Loc.F("items.some-blocked", blocked) : string.Empty)
            + "\n\n" + Loc.T("op.reversible"));
        if (report is { Executed: true })
        {
            var done = report.Outcomes.Where(o => o.Status == ActionStatus.Succeeded).Select(o => o.ActionId).ToHashSet(StringComparer.Ordinal);
            OnItemsRemoved(plan.Actions.Where(a => done.Contains(a.Id)).Select(a => a.Target).ToList());
            if (report.Succeeded < report.Outcomes.Count)
            {
                Status += ReasonsText(report); // why the others stayed (in use, changed meanwhile…), never hidden
            }
        }
    }

    [RelayCommand]
    public void ExcludeItem(object? item)
    {
        var added = 0;
        foreach (var p in PathsOf(item))
        {
            if (ExclusionRule.PathRule(p) is { } rule && S.Policy.Exclusions.Add(rule))
            {
                added++;
                S.Audit.Write("exclusions", "exclusion.add", "ok", target: rule.Pattern);
            }
        }

        Status = added > 0 ? Loc.F("items.excluded", added) : Loc.T("items.already-excluded");
    }

    [RelayCommand]
    public async Task ItemDetails(object? item)
    {
        var path = PathsOf(item).FirstOrDefault();
        if (path is null)
        {
            return;
        }

        var r = await OffUiAsync("items.details", () =>
        {
            var caps = ItemCapabilitiesFor(path);
            return (caps, entry: S.FileSystem.Probe(caps.Path));
        }, TimeSpan.FromSeconds(30));
        if (!r.Ok)
        {
            Status = Format.Reason(r.Code);
            return;
        }

        var (c, e) = r.Value;
        var lines = new List<string> { Loc.F("items.details-where", c.Path) };
        if (e is not null)
        {
            lines.Add(Loc.F("items.details-size", Format.Bytes(e.Size)));
            lines.Add(Loc.F("items.details-changed", e.LastWriteUtc.ToLocalTime().ToString("g", Loc.Instance.Culture)));
        }

        lines.Add(string.Empty);
        lines.Add(c.CanQuarantine ? Loc.T("items.details-can-quarantine") : Loc.F("items.details-cannot", Format.Reason(c.QuarantineReason)));
        if (!c.CanOpen)
        {
            lines.Add(Loc.F("items.details-no-open", Format.Reason(c.OpenReason)));
        }

        S.Dialogs.Info(Loc.T("items.details"), string.Join("\n", lines));
    }

    protected async Task<OperationReport?> ConfirmAndExecuteAsync(OperationPlan plan, string titleKey, IEnumerable<string>? approvedIds = null, string? summaryOverride = null, string? noteKey = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var ids = (approvedIds ?? plan.Actions.Where(a => a.Risk != RiskLevel.Blocked).Select(a => a.Id)).ToList();
        if (ids.Count == 0)
        {
            Status = Loc.T("op.nothing-to-do");
            return null;
        }

        if (!CanModify)
        {
            Status = ReadOnlyReason;
            return null;
        }

        if (IsBusy)
        {
            // One thing at a time on a page: a change never runs while a scan of the same page is still reading (its
            // result would then show files already moved), and «Interrompi» always stops what is on screen.
            Status = Loc.T("page.busy-wait");
            return null;
        }

        var idSet = ids.ToHashSet(StringComparer.Ordinal);
        var approved = plan.Actions.Where(a => idSet.Contains(a.Id)).ToList();
        var maxRisk = approved.Max(a => a.Risk);
        var bytes = approved.Sum(a => a.SizeBytes);
        var summary = summaryOverride ?? (bytes > 0
                ? Loc.F("op.confirm-summary", approved.Count, Format.Bytes(bytes), Format.Risk(maxRisk))
                : Loc.F("op.confirm-summary-count", approved.Count, Format.Risk(maxRisk)))
            + "\n\n" + string.Join("\n", approved.Take(8).Select(a => "• " + Shown(a)))
            + (approved.Count > 8 ? "\n" + Loc.F("op.and-more", approved.Count - 8) : string.Empty)
            + "\n\n" + Loc.T(noteKey ?? ReversibleNote(approved));
        if (!S.Dialogs.ConfirmOperation(Loc.T(titleKey), summary, maxRisk, Loc.T("op.confirm-button")))
        {
            Status = Loc.T("op.cancelled");
            return null;
        }

        // Protections added to the settings file by hand meanwhile apply to this change too (checked again at each target).
        S.Settings.RefreshFromDisk();
        var confirmation = Confirmation.For(plan, ids, maxRisk, S.Clock.Now);
        IsBusy = true;
        Status = Loc.T("op.running");
        var ct = BeginWork();
        OperationReport report;
        try
        {
            // The executor works on a background thread: the window never freezes and «Interrompi» stays usable.
            report = await Task.Run(() => S.Running.Execute(S.Executor, plan, confirmation, ct), CancellationToken.None);
        }
        finally
        {
            EndWork();
            IsBusy = false;
        }

        Status = report.Executed
            ? Loc.F("op.report", report.Succeeded, report.Skipped, report.Failed, Format.Bytes(report.BytesAffected)) + ReasonsText(report)
            : Format.Reason(report.RefusalCode);
        return report;
    }

    /// <summary>What the user is told about undoing it, by kind of change (never «quarantine» for a startup entry or a rename).</summary>
    private static string ReversibleNote(IReadOnlyList<PlannedAction> approved) =>
        !approved.All(a => a.Reversible) ? "op.not-reversible"
        : approved.All(a => a.Kind == ActionKind.RecycleFile) ? "op.reversible-recycle"
        : approved.All(a => a.Kind is ActionKind.QuarantineFile or ActionKind.QuarantinePlugin) ? "op.reversible"
        : approved.All(a => a.Kind is ActionKind.QuarantineFile or ActionKind.QuarantinePlugin or ActionKind.RecycleFile) ? "op.reversible-mixed"
        : approved.All(a => a.Kind == ActionKind.SetStartupItemEnabled) ? "op.reversible-startup"
        : approved.All(a => a.Kind == ActionKind.RenameFile) ? "op.reversible-rename"
        : "op.reversible-history";

    /// <summary>A plain name in the list: the program's name for a startup entry, «old → new» for a rename.</summary>
    private static string Shown(PlannedAction a) => a.Kind switch
    {
        ActionKind.SetStartupItemEnabled => a.Param("name") ?? a.Target,
        ActionKind.RenameFile when a.Param("newPath") is { } n => WindowsPath.GetFileName(a.Target) + " → " + WindowsPath.GetFileName(n),
        _ => a.Target,
    };

    /// <summary>
    /// One confirmation for several independent plans (e.g. one per plugin), then each runs on its own, in order. Stopping
    /// («Interrompi») stops before the next plan; a plan that is not run has a null report. Null when nothing ran.
    /// </summary>
    protected async Task<IReadOnlyList<OperationReport?>?> ConfirmAndExecuteEachAsync(IReadOnlyList<OperationPlan> plans, string titleKey, string summary)
    {
        ArgumentNullException.ThrowIfNull(plans);
        var runnable = plans.Where(p => p.Actions.Any(a => a.Risk != RiskLevel.Blocked)).ToList();
        if (runnable.Count == 0)
        {
            Status = Loc.T("op.nothing-to-do");
            return null;
        }

        if (!CanModify)
        {
            Status = ReadOnlyReason;
            return null;
        }

        if (IsBusy)
        {
            // One thing at a time on a page: a change never runs while a scan of the same page is still reading (its
            // result would then show files already moved), and «Interrompi» always stops what is on screen.
            Status = Loc.T("page.busy-wait");
            return null;
        }

        var maxRisk = runnable.SelectMany(p => p.Actions).Where(a => a.Risk != RiskLevel.Blocked).Max(a => a.Risk);
        if (!S.Dialogs.ConfirmOperation(Loc.T(titleKey), summary, maxRisk, Loc.T("op.confirm-button")))
        {
            Status = Loc.T("op.cancelled");
            return null;
        }

        S.Settings.RefreshFromDisk(); // protections added by hand meanwhile apply to these changes too
        var reports = new OperationReport?[plans.Count];
        IsBusy = true;
        Status = Loc.T("op.running");
        var ct = BeginWork();
        try
        {
            for (var i = 0; i < plans.Count && !ct.IsCancellationRequested && !S.Running.Stopping; i++)
            {
                var plan = plans[i];
                var ids = plan.Actions.Where(a => a.Risk != RiskLevel.Blocked).Select(a => a.Id).ToList();
                if (ids.Count == 0)
                {
                    continue;
                }

                var confirmation = Confirmation.For(plan, ids, plan.Actions.Where(a => a.Risk != RiskLevel.Blocked).Max(a => a.Risk), S.Clock.Now);
                reports[i] = await Task.Run(() => S.Running.Execute(S.Executor, plan, confirmation, ct), CancellationToken.None);
            }
        }
        finally
        {
            EndWork();
            IsBusy = false;
        }

        var ran = reports.Where(r => r is not null).Select(r => r!).ToList();
        Status = ran.Count == 0 ? Loc.T("op.cancelled")
            : Loc.F("op.report", ran.Sum(r => r.Succeeded), ran.Sum(r => r.Skipped), ran.Sum(r => r.Failed), Format.Bytes(ran.Sum(r => r.BytesAffected)));
        return reports;
    }

    /// <summary>Safe mode started or ended: pages with their own texts about it refresh them.</summary>
    protected virtual void OnModificationStateChanged()
    {
    }

    /// <summary>
    /// The last check, right before an action that changes the PC and does not go through the executor (which checks by
    /// itself): safe mode can start while a confirmation or a check was waiting. True = refused, reason shown and logged.
    /// </summary>
    protected bool BlockedNow(string module, string target, Action<string>? showStatus = null)
    {
        if (CanModify)
        {
            return false;
        }

        (showStatus ?? (s => Status = s))(ReadOnlyReason);
        S.Audit.Write(module, "action.refused", "modifications-blocked", target: target);
        return true;
    }

    /// <summary>
    /// Starts a program's own uninstaller after the M3 checks: valid command, file exists, signed or in Program Files /
    /// the user's programs folder, no shell tricks, never elevated by Titan. The confirmation shows the exact command and the publisher.
    /// </summary>
    protected async Task<bool> LaunchOfficialUninstallerAsync(InstalledProgram p, string? extraWarning = null)
    {
        ArgumentNullException.ThrowIfNull(p);
        if (!CanModify)
        {
            // Safe mode, protections not certain, Windows folders unknown: nothing starts, whatever the button showed.
            Status = ReadOnlyReason;
            S.Audit.Write("uninstall", "tool.refused", "modifications-blocked", target: p.Name);
            return false;
        }

        if (RefuseExperimental("official-uninstaller", s => Status = s))
        {
            return false;
        }

        var cmd = OfficialTools.Uninstaller(p.UninstallCommand, p.ProductCode);
        if (cmd is null)
        {
            Status = Loc.T("utilities.no-official-uninstaller");
            S.Audit.Write("uninstall", "tool.refused", "invalid-command", target: p.Name, detail: p.UninstallCommand);
            return false;
        }

        // Check the real file (exists; Program Files or signed) off the window's thread: signatures can take a moment.
        var check = await OffUiAsync("utilities.uninstall-check", () =>
        {
            var reason = OfficialTools.CheckUninstaller(cmd, S.Locations, f => S.FileSystem.Probe(f) is { IsDirectory: false }, S.Authenticode.Verify, out var publisher);
            return (reason, publisher);
        }, TimeSpan.FromSeconds(30));
        if (!check.Ok)
        {
            Status = Format.Reason(check.Code);
            return false;
        }

        var (refusal, signer) = check.Value;
        if (refusal is not null)
        {
            Status = Format.Reason(refusal);
            S.Audit.Write("uninstall", "tool.refused", refusal, target: p.Name, detail: cmd.Display);
            return false;
        }

        // Programs others depend on (runtimes, DAW, audio interface, ARC): never while a music program is open, then a
        // first, separate question with the reason.
        var isProtected = VoltMachyne.Titan.Core.Updates.WingetSafety.IsProtectedProgram(p.Name, p.Publisher);
        if (isProtected && (await OffUiAsync("uninstall.daws", () => S.RunningDaws())).Value is { Count: > 0 } daws)
        {
            Status = Loc.F("uninstall.held-daw-running", p.Name, string.Join(", ", daws));
            S.Audit.Write("uninstall", "tool.refused", "daw-running", target: p.Name);
            return false;
        }

        if (isProtected
            && !S.Dialogs.ConfirmOperation(Loc.F("uninstall.protected-title", p.Name), Loc.T("uninstall.protected-text"), RiskLevel.High, Loc.T("uninstall.protected-continue")))
        {
            Status = Loc.T("op.cancelled");
            S.Audit.Write("uninstall", "tool.refused", "protected-declined", target: p.Name);
            return false;
        }

        var who = signer ?? Loc.F("utilities.publisher-unsigned", p.Publisher ?? Loc.T("utilities.publisher-unknown"));
        var summary = Loc.F("utilities.uninstall-summary", p.Name, cmd.Display, who) + (extraWarning is null ? string.Empty : "\n\n" + extraWarning);
        if (S.Dialogs.ConfirmOperation(Loc.F("utilities.uninstall-title", p.Name), summary, RiskLevel.Medium, Loc.T("utilities.uninstall-start")))
        {
            if (BlockedNow("uninstall", p.Name))
            {
                return false;
            }

            var ok = await S.Tools.LaunchOffUiAsync(cmd); // UAC prompt answered while the window stays responsive
            S.Audit.Write("uninstall", "tool.launch", ok ? "ok" : "cancelled-or-failed", target: p.Name, detail: cmd.Display);
            Status = ok ? Loc.F("op.tool-started", p.Name) : Loc.T("op.tool-not-started");
        }

        return true;
    }

    protected AppSettings Settings => S.Settings.Current;

    /// <summary>Why actions were not done, from the verified outcomes (e.g. "Recycle Bin not available: file not touched").</summary>
    internal static string ReasonsText(OperationReport report)
    {
        var reasons = report.Outcomes
            .Where(o => o.Status is ActionStatus.Skipped or ActionStatus.Failed && !string.IsNullOrEmpty(o.ReasonCode))
            .GroupBy(o => o.ReasonCode!)
            .OrderByDescending(g => g.Count())
            .Take(3)
            .Select(g => Loc.F("op.reason-count", Format.Reason(g.Key), g.Count()))
            .ToList();
        return reasons.Count == 0 ? string.Empty : "\n" + string.Join("\n", reasons);
    }
}
