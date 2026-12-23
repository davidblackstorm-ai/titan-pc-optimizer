using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VoltMachyne.Titan.Core.History;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.Presentation.ViewModels;

/// <summary>One line of the «Cronologia»: when, what, how many, and whether «Annulla» can put it back.</summary>
public sealed record HistoryRow(HistoryEntry Entry)
{
    public string When => Format.Date(Entry.When);

    public string What => Entry.Actions.Any(x => x.Succeeded && x.Kind == nameof(ActionKind.RestoreQuarantineItem)) ? Loc.T("history.what-restore")
        : Loc.T("history.module." + Entry.Module) is var t && !t.StartsWith("history.module.", StringComparison.Ordinal) ? t : Entry.Title;

    public string CountText => Entry.Complete ? Loc.F("history.count", Entry.SucceededCount, Entry.Actions.Count) : Loc.F("history.count-partial", Entry.SucceededCount);

    // Names and startup entries are put back from the logged list: only when the whole list was read (quarantine restores
    // come from the quarantine itself and are always whole).
    private bool ListMissing => !Entry.Complete && Entry.Undo is UndoKind.StartupBack or UndoKind.RenameBack;

    public bool CanUndo => !ListMissing && Entry.Undo is UndoKind.RestoreFromQuarantine or UndoKind.StartupBack or UndoKind.RenameBack or UndoKind.StudioRevert;

    /// <summary>Why there is no «Annulla» (already undone, nothing changed, not reversible, Recycle Bin), in words.</summary>
    public string UndoText => Entry.Undone ? Loc.T("history.undone")
        : ListMissing ? Loc.T("history.list-too-old")
        : Entry.Undo switch
        {
            UndoKind.RestoreFromQuarantine => Loc.T("history.undo-restore"),
            UndoKind.StartupBack => Loc.T("history.undo-startup"),
            UndoKind.RenameBack => Loc.T("history.undo-rename"),
            UndoKind.FromRecycleBin => Loc.T("history.from-recycle-bin"),
            UndoKind.StudioRevert => Loc.T("history.undo-studio"),
            _ when Entry.SucceededCount == 0 => Loc.T("history.nothing-changed"),
            // Only a real permanent deletion says so: a restore put the files back, so there is nothing to undo.
            _ => Entry.Actions.Where(x => x.Succeeded).Select(x => x.Kind).FirstOrDefault() switch
            {
                nameof(ActionKind.RestoreQuarantineItem) => Loc.T("history.restored-back"),
                nameof(ActionKind.PurgeQuarantineItem) or nameof(ActionKind.EmptyRecycleBin) => Loc.T("history.not-reversible"),
                _ => Loc.T("history.not-undoable"),
            },
        };

    /// <summary>A startup entry is logged as «scope|name»: only the name is shown.</summary>
    private static string Shown(HistoryAction a) => a.Kind == "SetStartupItemEnabled" && a.Target.Contains('|', StringComparison.Ordinal) ? a.Target[(a.Target.LastIndexOf('|') + 1)..] : a.Target;

    public string Targets => Entry.Undo == UndoKind.StudioRevert || (Entry.Module == "studio" && Entry.Undone) ? Loc.T("history.studio-targets") : string.Join("\n", Entry.Actions.Where(a => a.Succeeded).Take(5).Select(Shown))
        + (Entry.SucceededCount > 5 ? "\n" + Loc.F("op.and-more", Entry.SucceededCount - 5) : string.Empty);
}

/// <summary>
/// «Cronologia»: every change TITAN made, read back from its append-only log, newest first, with «Annulla» where the
/// change can be put back. The undo is a new operation with its own preview and confirmation, never a silent step.
/// </summary>
public sealed partial class HistoryViewModel : PageViewModel
{
    // About 15 MB of log read backwards, off the window's thread: the biggest single change (a rename of 5000 files, a
    // cleanup of 10 000 items) and many smaller ones after it still fit whole.
    public const int MaxLogEntries = 50_000;

    public HistoryViewModel(TitanServices services)
        : base(services, "history")
    {
    }

    public ObservableCollection<HistoryRow> Rows { get; } = [];

    /// <summary>Rows shown at first and added by each «Mostra precedenti»: the page stays quick with months of changes.</summary>
    public const int PageSize = 200;

    private IReadOnlyList<HistoryEntry> _all = [];
    private int _shown = PageSize;

    public bool HasMore => _all.Count > Rows.Count;

    [RelayCommand]
    public void ShowMore()
    {
        _shown += PageSize;
        PerformanceViewModel.Fill(Rows, _all.Take(_shown).Select(e => new HistoryRow(e)));
        OnPropertyChanged(nameof(HasMore));
    }

    public bool IsEmpty => Rows.Count == 0;

    public override Task ActivateAsync() => RefreshAsync();

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var r = await OffUiAsync("history.read", () => HistoryService.Build(S.Audit.ReadRecent(MaxLogEntries)));
        _all = r.Value ?? [];
        PerformanceViewModel.Fill(Rows, _all.Take(_shown).Select(e => new HistoryRow(e)));
        OnPropertyChanged(nameof(HasMore));
        Status = r.Ok ? string.Empty : Format.Reason(r.Code);
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    public async Task UndoAsync(HistoryRow? row)
    {
        if (row is null || !row.CanUndo)
        {
            Status = row?.UndoText ?? string.Empty;
            return;
        }

        var e = row.Entry;
        if (e.Undo == UndoKind.StudioRevert)
        {
            if (!S.Dialogs.ConfirmOperation(Loc.T("history.confirm-title"), Loc.T("history.studio-confirm"), Core.Safeguard.RiskLevel.Low, Loc.T("op.confirm-button")))
            {
                Status = Loc.T("op.cancelled");
                return;
            }

            if (BlockedNow("history", "studio-revert"))
            {
                return;
            }

            var r = (await OffUiAsync("studio.revert", () => Core.Studio.StudioTuning.Revert(S.Power, S.StudioSnapshotFile))).Value;
            S.Audit.Write("studio", "studio.revert", r?.Ok == true ? "ok" : "failed", detail: r?.Code);
            Status = Loc.T(r?.Code ?? "studio.power-unreadable");
            await RefreshAsync();
            return;
        }

        OperationPlan plan;
        string? summary = null;
        switch (e.Undo)
        {
            case UndoKind.RestoreFromQuarantine:
                // One probe per file (and «keep both» names): built off the window's thread, as on the Cleaner page.
                var suffix = Loc.T("history.restored-suffix");
                var built = await OffUiAsync("history.restore-plan", () => HistoryService.PlanRestore(e, S.Quarantine, S.FileSystem, S.Clock.Now, suffix), TimeSpan.FromMinutes(2));
                if (!built.Ok)
                {
                    Status = Format.Reason(built.Code);
                    return;
                }

                var (restore, keepBoth) = built.Value;
                plan = restore;
                if (plan.Actions.Count == 0)
                {
                    Status = Loc.T("history.no-longer-in-quarantine");
                    return;
                }

                summary = Loc.F("history.confirm-restore", plan.Actions.Count, Format.Bytes(plan.Actions.Sum(a => a.SizeBytes)))
                    + "\n\n" + string.Join("\n", plan.Actions.Take(8).Select(a => "• " + a.Target))
                    + (plan.Actions.Count > 8 ? "\n" + Loc.F("op.and-more", plan.Actions.Count - 8) : string.Empty)
                    + (keepBoth > 0 ? "\n\n" + Loc.F("history.keep-both", keepBoth) : string.Empty);
                break;
            case UndoKind.StartupBack:
                plan = HistoryService.PlanStartupBack(e, S.Locations.CurrentUserProfile, S.Clock.Now);
                break;
            default:
                var renamed = await OffUiAsync("history.rename-plan", () => HistoryService.PlanRenameBack(e, S.FileSystem, S.Clock.Now), TimeSpan.FromMinutes(2));
                if (renamed.Value is null)
                {
                    Status = Format.Reason(renamed.Code);
                    return;
                }

                plan = renamed.Value;
                break;
        }

        var report = await ConfirmAndExecuteAsync(plan, "history.confirm-title", summaryOverride: summary);
        // «Già annullato» only when every step came back: after a partial undo the row keeps «Annulla», and a second undo
        // plans exactly what is still left (files still in the quarantine, entries still off).
        // A startup entry already as it was before (switched back elsewhere) counts as done.
        static bool Done(ActionOutcome o) => o.Status == ActionStatus.Succeeded || o.ReasonCode == StartupToggleHandler.AlreadySo;
        if (report is { Executed: true } && report.Outcomes.Count > 0 && report.Outcomes.All(Done))
        {
            S.Audit.Write("history", HistoryService.UndoneEvent, "ok", target: e.OperationId);
        }

        string? partly = null;
        if (report is { Executed: true } && report.Outcomes.Count > 0 && !report.Outcomes.All(Done) && report.Outcomes.Any(o => o.Status == ActionStatus.Succeeded))
        {
            partly = Loc.F("history.partly-undone", report.Outcomes.Count(o => o.Status == ActionStatus.Succeeded), report.Outcomes.Count(o => o.Status != ActionStatus.Succeeded))
                + PageViewModel.ReasonsText(report);
        }

        var said = Status; // what the action said (a refusal, a failure): kept after the list is read again
        await RefreshAsync();
        if (partly is not null)
        {
            Status = partly; // said after the list is read again (which clears the status line)
        }
        else if (string.IsNullOrEmpty(Status))
        {
            Status = said;
        }
    }
}
