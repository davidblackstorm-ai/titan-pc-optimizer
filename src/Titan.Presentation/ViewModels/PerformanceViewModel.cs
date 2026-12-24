using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Core.Utilities;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.Presentation.ViewModels;

public sealed record StartupRow(StartupItem Item) : VoltMachyne.Titan.Core.Items.IItemPath
{
    /// <summary>The program file the entry starts (for «Mostra dove si trova»); empty when the command names none.</summary>
    public string ItemPath => CommandLine.ExecutableOf(Item.Command) ?? string.Empty;

    public string StateText => Loc.T(Item.Enabled ? "state.enabled" : "state.disabled");

    public string ToggleText => Item.CanToggle ? Loc.T(Item.Enabled ? "startup.disable" : "startup.enable") : Format.Reason(Item.NotToggleableReasonCode ?? string.Empty);

    public string ScopeText => Loc.T(Item.Scope == StartupScope.CurrentUser ? "startup.scope-user" : "startup.scope-all");

    /// <summary>Where Windows keeps the entry, in words: the registry «Run» list, the Startup folder or Task Scheduler.</summary>
    public string LocationText => Item.Kind switch
    {
        "task" => Loc.F("startup.where-task", Item.Location.StartsWith("Task Scheduler ", StringComparison.Ordinal) ? Item.Location["Task Scheduler ".Length..] : Item.Location),
        "folder" => Loc.T("startup.where-folder"),
        _ => Loc.F("startup.where-run", Item.Location),
    };

    /// <summary>Authenticode of the program the entry starts (read only, from the file itself). Null: not checked or no file.</summary>
    public SignatureInfo? Signature { get; init; }

    /// <summary>«Microsoft Corporation» when the signature is valid, otherwise what is wrong, in words.</summary>
    public string SignatureText => Signature is null ? "—"
        : Signature.Status == SignatureStatus.Valid && !string.IsNullOrWhiteSpace(Signature.Signer) ? Signature.Signer!
        : Loc.T("signature." + Signature.Status.ToString().ToLowerInvariant());

    public bool IsSigned => Signature?.Status == SignatureStatus.Valid;
}

public sealed partial class PerformanceViewModel : PageViewModel
{
    private Task? _refreshing;

    public PerformanceViewModel(TitanServices services)
        : base(services, "performance")
    {
    }

    public ObservableCollection<StartupRow> Startup { get; } = [];

    public ObservableCollection<ProcessEntry> Processes { get; } = [];

    public ObservableCollection<ServiceEntry> Services { get; } = [];

    public IReadOnlyList<ResourceProfile> Profiles { get; } = Enum.GetValues<ResourceProfile>();

    public ResourceProfile Profile
    {
        get => Settings.Profile;
        set
        {
            S.Settings.Save(Settings with { Profile = value, ProfileDetected = true, ProfileReason = null });
            S.Governor.Profile = value;
            OnPropertyChanged();
        }
    }

    public string ProcessSummary => Loc.F("performance.process-summary", Processes.Count, Format.Bytes(Processes.Sum(p => p.WorkingSetBytes)));

    public override Task ActivateAsync() => RefreshAsync();

    /// <summary>Re-entrant calls (page opened while a refresh runs) share the refresh in progress.</summary>
    [RelayCommand]
    public Task RefreshAsync() => _refreshing is { IsCompleted: false } running ? running : (_refreshing = RefreshCoreAsync());

    private async Task RefreshCoreAsync()
    {
        if (!TryStartBusy(say: false))
        {
            return; // a change of this page is running: it reads the list again when it ends
        }

        try
        {
            // Each program file's signature is read off the window's thread, at most 200 entries, inside the same time limit.
            var startup = await S.Sentinel.RunAsync("performance.startup", ct => Task.Run(() => S.Startup.List().Select((i, n) =>
            {
                ct.ThrowIfCancellationRequested();
                var exe = CommandLine.ExecutableOf(i.Command);
                return new StartupRow(i) { Signature = n < 200 && exe is not null && S.FileSystem.Probe(exe) is { IsDirectory: false } ? S.Authenticode.Verify(exe) : null };
            }).ToList(), ct), TimeSpan.FromSeconds(30));
            var procs = await S.Sentinel.RunAsync("performance.processes", _ => Task.Run(() => S.Processes.List()), TimeSpan.FromSeconds(30));
            var svcs = await S.Sentinel.RunAsync("performance.services", _ => Task.Run(() => S.Services.List()), TimeSpan.FromSeconds(30));
            Fill(Startup, startup.Value ?? []);
            Fill(Processes, procs.Value ?? []);
            Fill(Services, svcs.Value ?? []);
            OnPropertyChanged(nameof(ProcessSummary));
            Status = startup.Ok && procs.Ok && svcs.Ok ? string.Empty : Loc.T("op.partial-data");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Reversible toggle through the executor (Advanced mode, specific confirmation).</summary>
    [RelayCommand]
    public async Task ToggleAsync(StartupRow? row)
    {
        if (row is null || !row.Item.CanToggle)
        {
            return;
        }

        var enable = !row.Item.Enabled;
        var action = new PlannedAction("s0", ActionKind.SetStartupItemEnabled, row.Item.Id, null, 0, RiskLevel.Low, "startup.toggle", true, new Dictionary<string, string> { ["enabled"] = enable ? "true" : "false", ["name"] = row.Item.Name });
        var plan = new OperationPlan("startup", "startup", new OperationScope("startup", [S.Locations.CurrentUserProfile + "\\.startup"]), [action], S.Clock.Now);
        await ConfirmAndExecuteAsync(plan, enable ? "startup.confirm-enable" : "startup.confirm-disable");
        await RefreshKeepingStatusAsync();
    }

    /// <summary>
    /// Several rows at once: one plan, one confirmation listing every name, each change reversible. Rows that cannot be
    /// switched (system or protected entries) or are already in the wanted state are left out, and the status says how many.
    /// </summary>
    [RelayCommand]
    public Task DisableSelectedAsync(System.Collections.IEnumerable? selection) => SetSelectedAsync(selection, enable: false);

    [RelayCommand]
    public Task EnableSelectedAsync(System.Collections.IEnumerable? selection) => SetSelectedAsync(selection, enable: true);

    private async Task SetSelectedAsync(System.Collections.IEnumerable? selection, bool enable)
    {
        var rows = selection?.OfType<StartupRow>().ToList() ?? [];
        var todo = rows.Where(r => r.Item.CanToggle && r.Item.Enabled != enable).ToList();
        if (todo.Count == 0)
        {
            Status = Loc.T(rows.Count == 0 ? "startup.select-first" : "op.nothing-to-do");
            return;
        }

        var i = 0;
        var actions = todo.Select(r => new PlannedAction("s" + i++.ToString(System.Globalization.CultureInfo.InvariantCulture), ActionKind.SetStartupItemEnabled, r.Item.Id, null, 0, RiskLevel.Low, "startup.toggle", true,
            new Dictionary<string, string> { ["enabled"] = enable ? "true" : "false", ["name"] = r.Item.Name })).ToList();
        var plan = new OperationPlan("startup", "startup", new OperationScope("startup", [S.Locations.CurrentUserProfile + "\\.startup"]), actions, S.Clock.Now);
        var summary = Loc.F(enable ? "startup.bulk-enable-summary" : "startup.bulk-disable-summary", todo.Count) + "\n\n"
            + string.Join("\n", todo.Take(30).Select(r => "• " + r.Item.Name)) + (todo.Count > 30 ? "\n" + Loc.F("op.and-more", todo.Count - 30) : string.Empty)
            + (rows.Count > todo.Count ? "\n\n" + Loc.F("startup.bulk-skipped", rows.Count - todo.Count) : string.Empty)
            + "\n\n" + Loc.T("op.reversible");
        await ConfirmAndExecuteAsync(plan, enable ? "startup.confirm-enable" : "startup.confirm-disable", summaryOverride: summary);
        await RefreshKeepingStatusAsync();
    }

    /// <summary>Reads the list again without losing what the action said (a refusal, a failure, how many changed).</summary>
    private async Task RefreshKeepingStatusAsync()
    {
        var said = Status;
        if (_refreshing is { IsCompleted: false } running)
        {
            await running; // it read the list before the change: read it again
        }

        await (_refreshing = RefreshCoreAsync());
        if (string.IsNullOrEmpty(Status))
        {
            Status = said;
        }
    }

    /// <summary>«Dettagli» on a startup row: what it is, where it is registered, and why it cannot be switched off when it cannot.</summary>
    [RelayCommand]
    public void StartupDetails(StartupRow? row)
    {
        if (row is null)
        {
            return;
        }

        var i = row.Item;
        var lines = new List<string>
        {
            Loc.F("startup.details-command", i.Command),
            Loc.F("startup.details-where", i.Location),
            Loc.F("startup.details-scope", row.ScopeText),
            Loc.F("startup.details-state", row.StateText),
        };
        if (row.ItemPath.Length > 0)
        {
            lines.Add(Loc.F("items.details-where", row.ItemPath));
        }

        lines.Add(string.Empty);
        lines.Add(i.CanToggle ? Loc.T("startup.details-reversible") : Loc.F("items.details-cannot", Format.Reason(i.NotToggleableReasonCode ?? string.Empty)));
        S.Dialogs.Info(i.Name, string.Join("\n", lines));
    }

    [RelayCommand]
    public Task OpenTaskManager() => S.Tools.LaunchOffUiAsync(OfficialTools.TaskManager()); // may show UAC: never on the window's thread

    [RelayCommand]
    public Task OpenServices() => S.Tools.LaunchOffUiAsync(OfficialTools.ServicesConsole());

    internal static void Fill<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var i in items)
        {
            target.Add(i);
        }
    }
}
