using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Core.Utilities;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.Presentation.ViewModels;

public sealed record FindingRow(DoctorFinding Finding)
{
    public string Title => Loc.T(Finding.Id);

    public string Explanation => Loc.T(Finding.Id + ".desc");

    public string Evidence => string.IsNullOrEmpty(Finding.Evidence) ? string.Empty : Loc.F("doctor.evidence", Finding.Evidence);

    public string SeverityText => Loc.T("severity." + Finding.Severity.ToString().ToLowerInvariant());

    public bool HasTool => Finding.SuggestedTool is not null;

    public string ToolText => Finding.SuggestedTool is { } t ? Loc.T("tool." + t.ToString().ToLowerInvariant()) : string.Empty;
}

/// <summary>One group of the 30-day timeline, in words: what, how often, when, and what to do.</summary>
public sealed record ProblemRow(ProblemGroup Group)
{
    private string K => Group.Kind switch
    {
        ProblemKind.BlueScreen => "bsod",
        ProblemKind.DiskError => "disk",
        ProblemKind.UnexpectedShutdown => "shutdown",
        _ => "crash",
    };

    public string Title => Group.Kind == ProblemKind.AppCrash && Group.App is { } a ? Loc.F("problems.crash-app", a) : Loc.T("problems." + K);

    public string CountText => Loc.F("problems.count", Group.Count, Format.Date(Group.Last));

    public string Advice => Loc.T("problems." + K + "-advice");

    public bool Serious => Group.Kind is ProblemKind.BlueScreen or ProblemKind.DiskError;
}

public sealed partial class DiagnosticsViewModel : PageViewModel
{
    public DiagnosticsViewModel(TitanServices services)
        : base(services, "diagnostics")
    {
    }

    public ObservableCollection<FindingRow> Findings { get; } = [];

    public ObservableCollection<EventEntry> Events { get; } = [];

    /// <summary>«Problemi degli ultimi 30 giorni»: crashes, blue screens, sudden shutdowns, disk errors, grouped.</summary>
    public ObservableCollection<ProblemRow> Problems { get; } = [];

    public bool NoProblems => HasRun && Problems.Count == 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoProblems))]
    private bool _hasRun;

    public string EventsText => Loc.F("diagnostics.events-summary", Events.Count);

    [RelayCommand]
    public async Task RunDoctorAsync()
    {
        if (!TryStartBusy())
        {
            return;
        }
        Status = Loc.T("diagnostics.running");
        try
        {
            var r = await S.Sentinel.RunAsync(
                "diagnostics.doctor",
                _ => Task.Run(() =>
                {
                    var snap = S.Metrics.Sample();
                    var ev = S.Events.ReadRecent("System", TimeSpan.FromDays(7), 300).Concat(S.Events.ReadRecent("Application", TimeSpan.FromDays(7), 300)).OrderByDescending(e => e.TimeUtc).ToList();
                    var month = S.Events.ReadRecent("System", ProblemTimeline.Window, 3000).Concat(S.Events.ReadRecent("Application", ProblemTimeline.Window, 3000));
                    var problems = ProblemTimeline.Build(month, S.Clock.Now);
                    SecurityStatus? sec = null;
                    try
                    {
                        sec = S.Security.Read();
                    }
                    catch (InvalidOperationException)
                    {
                    }

                    return (Findings: SystemDoctor.Diagnose(snap, ev, sec), Events: ev, Problems: problems);
                }),
                TimeSpan.FromMinutes(2));
            PerformanceViewModel.Fill(Findings, (r.Value.Findings ?? []).Select(f => new FindingRow(f)));
            PerformanceViewModel.Fill(Events, (r.Value.Events ?? []).Take(300));
            PerformanceViewModel.Fill(Problems, (r.Value.Problems ?? []).Select(p => new ProblemRow(p)));
            HasRun = r.Ok;
            OnPropertyChanged(nameof(NoProblems));
            OnPropertyChanged(nameof(EventsText));
            Status = r.Ok ? Loc.T("diagnostics.done") : Format.Reason(r.Code);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task OpenTool(FindingRow? row)
    {
        if (row?.Finding.SuggestedTool is { } t)
        {
            await LaunchAsync(t switch
            {
                ToolKind.DiskCleanup => OfficialTools.DiskCleanup(),
                ToolKind.WindowsSecurity => OfficialTools.WindowsSecurity(),
                ToolKind.TaskManager => OfficialTools.TaskManager(),
                ToolKind.EventViewer => OfficialTools.EventViewer(),
                _ => OfficialTools.ReliabilityMonitor(),
            });
        }
    }

    /// <summary>SFC needs administrator rights: explicit consent, then UAC for this single command.</summary>
    [RelayCommand]
    public async Task RunSfc()
    {
        // SFC repairs Windows files: it is a modification, so Simple mode (read-only) and safe mode refuse it.
        if (!CanModify)
        {
            Status = ReadOnlyReason;
            S.Audit.Write("diagnostics", "tool.refused", "read-only-mode", target: "sfc");
            return;
        }

        await RunElevatedAsync(OfficialTools.SystemFileChecker(), "diagnostics.sfc-title", "diagnostics.sfc-summary");
    }

    /// <summary>Step 1 of the repair guide: checks the Windows image, changes nothing (allowed in Simple mode too).</summary>
    [RelayCommand]
    public Task RunDism() => RunElevatedAsync(OfficialTools.DismScanHealth(), "diagnostics.dism-title", "diagnostics.dism-summary");

    /// <summary>Step 2, only if step 1 found damage: repairs the image from Windows Update. A modification.</summary>
    [RelayCommand]
    public async Task RunDismRestore()
    {
        if (!CanModify)
        {
            Status = ReadOnlyReason;
            S.Audit.Write("diagnostics", "tool.refused", "read-only-mode", target: "dism-restorehealth");
            return;
        }

        await RunElevatedAsync(OfficialTools.DismRestoreHealth(), "repair.restore-title", "repair.restore-summary");
    }

    [RelayCommand]
    public Task OpenReliability() => LaunchAsync(OfficialTools.ReliabilityMonitor());

    [RelayCommand]
    public Task OpenEventViewer() => LaunchAsync(OfficialTools.EventViewer());

    private async Task RunElevatedAsync(ToolCommand cmd, string titleKey, string summaryKey)
    {
        var summary = Loc.T(summaryKey) + "\n\n" + Loc.T("repair.power-note") + "\n\n" + cmd.Display;
        if (!S.Dialogs.ConfirmOperation(Loc.T(titleKey), summary, RiskLevel.Low, Loc.T("diagnostics.start-elevated")))
        {
            Status = Loc.T("op.cancelled");
            return;
        }

        // SFC and the image repair change Windows files: checked again now (the scan-only DISM step changes nothing).
        if (cmd.Kind is ToolKind.SystemFileChecker or ToolKind.DismRestoreHealth && BlockedNow("diagnostics", cmd.Display))
        {
            return;
        }

        await LaunchAsync(cmd);
    }

    /// <summary>
    /// Starts the tool off the window's thread: with UAC, starting waits until the prompt is answered, and the window
    /// must stay responsive meanwhile (never a hang, never safe mode for a normal prompt).
    /// </summary>
    private async Task LaunchAsync(ToolCommand cmd)
    {
        var ok = await S.Tools.LaunchOffUiAsync(cmd);
        S.Audit.Write("diagnostics", "tool.launch", ok ? "ok" : "cancelled-or-failed", target: cmd.Display);
        Status = ok ? Loc.F("op.tool-started", cmd.Display) : Loc.T("op.tool-not-started");
    }
}
