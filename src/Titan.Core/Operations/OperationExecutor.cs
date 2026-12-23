using VoltMachyne.Titan.Core.Audit;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Storage;

namespace VoltMachyne.Titan.Core.Operations;

/// <summary>
/// The only component allowed to change anything. Enforces the Safeguard X pipeline in the backend:
/// modification gate → confirmation (plan hash, expiry, single use, risk acknowledgement) → limits →
/// per-action re-validation by the handler → verification → audit → journal for recovery.
/// </summary>
public sealed class OperationExecutor
{
    private readonly IReadOnlyDictionary<ActionKind, IActionHandler> _handlers;
    private readonly IModificationGate _gate;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _time;
    private readonly ExecutionLimits _limits;
    private readonly string? _journalDirectory;
    private readonly HashSet<string> _usedPlans = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    public OperationExecutor(IEnumerable<IActionHandler> handlers, IModificationGate gate, IAuditLog audit, TimeProvider? time = null, ExecutionLimits? limits = null, string? journalDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        _handlers = handlers.ToDictionary(h => h.Kind);
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _time = time ?? TimeProvider.System;
        _limits = limits ?? new ExecutionLimits();
        _journalDirectory = journalDirectory;
    }

    public string Validate(OperationPlan plan, Confirmation confirmation)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(confirmation);

        var gate = _gate.CheckModificationsAllowed();
        if (gate != RefusalCodes.None)
        {
            return gate;
        }

        if (!string.Equals(confirmation.PlanId, plan.Id, StringComparison.Ordinal))
        {
            return RefusalCodes.WrongPlan;
        }

        if (!string.Equals(confirmation.PlanHash, plan.ComputeHash(), StringComparison.Ordinal))
        {
            return RefusalCodes.HashMismatch;
        }

        var now = _time.GetUtcNow();
        if (now - confirmation.ConfirmedUtc > _limits.Lifetime || confirmation.ConfirmedUtc > now + TimeSpan.FromMinutes(1))
        {
            return RefusalCodes.Expired;
        }

        lock (_lock)
        {
            if (_usedPlans.Contains(plan.Id))
            {
                return RefusalCodes.Reused;
            }
        }

        if (confirmation.ApprovedActionIds.Count == 0)
        {
            return RefusalCodes.NothingApproved;
        }

        var byId = plan.Actions.ToDictionary(a => a.Id, StringComparer.Ordinal);
        long bytes = 0;
        foreach (var id in confirmation.ApprovedActionIds)
        {
            if (!byId.TryGetValue(id, out var a))
            {
                return RefusalCodes.UnknownActionApproved;
            }

            if (a.Risk == RiskLevel.Blocked)
            {
                return RefusalCodes.BlockedActionApproved;
            }

            if (a.Risk > confirmation.AcknowledgedRisk)
            {
                return RefusalCodes.RiskNotAcknowledged;
            }

            if (!_handlers.ContainsKey(a.Kind))
            {
                return RefusalCodes.NoHandler;
            }

            bytes += Math.Max(0, a.SizeBytes);
        }

        if (confirmation.ApprovedActionIds.Count > _limits.MaxActions)
        {
            return RefusalCodes.TooManyActions;
        }

        if (bytes > _limits.MaxTotalBytes)
        {
            return RefusalCodes.TooManyBytes;
        }

        return RefusalCodes.None;
    }

    public OperationReport Execute(OperationPlan plan, Confirmation confirmation, CancellationToken cancellationToken = default)
    {
        Resources.ResourceGovernor.MarkBackgroundThread();
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(confirmation);
        var refusal = Validate(plan, confirmation);
        if (refusal != RefusalCodes.None)
        {
            TryAudit(plan.ModuleId, "operation.refused", refusal, plan.Id, detail: plan.Title);
            return OperationReport.Refused(plan, refusal);
        }

        lock (_lock)
        {
            if (!_usedPlans.Add(plan.Id))
            {
                return OperationReport.Refused(plan, RefusalCodes.Reused);
            }
        }

        // Nothing changes unless its start is in the log (the log is part of every change).
        if (!TryAudit(plan.ModuleId, "operation.start", "approved", plan.Id, detail: $"{plan.Title}; approved={confirmation.ApprovedActionIds.Count}; risk<={confirmation.AcknowledgedRisk}"))
        {
            return OperationReport.Refused(plan, RefusalCodes.LogUnavailable);
        }

        var groups = plan.Actions.Select(a => a.Param("group")).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var journal = new OperationJournal(plan.Id, plan.ModuleId, plan.Title, _time.GetUtcNow(), [], groups.Count > 0 ? groups : null);
        if (!TryWriteJournal(journal))
        {
            TryAudit(plan.ModuleId, "operation.end", "refused:" + RefusalCodes.LogUnavailable, plan.Id);
            return OperationReport.Refused(plan, RefusalCodes.LogUnavailable);
        }
        var completed = new List<string>();
        var lastJournal = _time.GetUtcNow();

        var outcomes = new List<ActionOutcome>(plan.Actions.Count);
        long affected = 0;
        var failures = 0;
        foreach (var action in plan.Actions)
        {
            if (!confirmation.ApprovedActionIds.Contains(action.Id))
            {
                outcomes.Add(new ActionOutcome(action.Id, ActionStatus.NotApproved, "not-approved"));
                continue;
            }

            if (cancellationToken.IsCancellationRequested && plan.Transactional)
            {
                // «Interrompi» between two actions of an all-or-nothing plan (a plugin bundle, a batch rename): what was
                // already done is put back, never left half-applied.
                outcomes.Add(ActionOutcome.Fail(action.Id, "cancelled"));
                TryAudit(plan.ModuleId, "action." + action.Kind, "Failed:cancelled", plan.Id, action.Target);
                RollBack(plan, outcomes);
                affected = 0;
                break;
            }

            if (cancellationToken.IsCancellationRequested || failures >= _limits.MaxFailuresBeforeAbort)
            {
                outcomes.Add(ActionOutcome.Skip(action.Id, cancellationToken.IsCancellationRequested ? "cancelled" : "aborted-too-many-failures"));
                continue;
            }

            ActionOutcome outcome;
            try
            {
                outcome = _handlers[action.Kind].Execute(action, plan, cancellationToken);
                if (outcome.Status == ActionStatus.Succeeded && !_handlers[action.Kind].Verify(action, outcome))
                {
                    // The action did run: keep its restore token, so a transactional plan can still roll it back.
                    outcome = outcome with { Status = ActionStatus.Failed, ReasonCode = VerifyFailed, Detail = "Post-condition check failed" };
                }
            }
            catch (OperationCanceledException)
            {
                // «Interrompi» while a handler was working (hashing a big file): this action did not happen.
                outcome = plan.Transactional ? ActionOutcome.Fail(action.Id, "cancelled") : ActionOutcome.Skip(action.Id, "cancelled");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException and not AccessViolationException)
            {
                // Any other error of one action stays an error of that action: the plan ends normally, rolled back if transactional.
                outcome = ActionOutcome.Fail(action.Id, ReasonCodes.IoError, ex.GetType().Name);
            }

            if (outcome.Status == ActionStatus.Failed)
            {
                failures++;
                if (plan.Transactional)
                {
                    outcomes.Add(outcome);
                    TryAudit(plan.ModuleId, "action." + action.Kind, outcome.Status + ":" + outcome.ReasonCode, plan.Id, action.Target);
                    RollBack(plan, outcomes);
                    affected = 0;
                    break;
                }
            }
            else if (outcome.Status == ActionStatus.Succeeded)
            {
                affected += Math.Max(0, action.SizeBytes);
            }

            outcomes.Add(outcome);
            TryAudit(plan.ModuleId, "action." + action.Kind, outcome.Status + ":" + outcome.ReasonCode, plan.Id, action.Target, outcome.RestoreToken);
            completed.Add(action.Id);

            // Progress is written every 250 actions or 2 s, not after each one: the cost per file stays constant. The
            // quarantine index (written before each move) is what a recovery uses; this only tells how far it got.
            if (completed.Count % 250 == 0 || _time.GetUtcNow() - lastJournal > TimeSpan.FromSeconds(2))
            {
                TryWriteJournal(journal with { Completed = completed.ToList() });
                lastJournal = _time.GetUtcNow();
            }
        }

        foreach (var h in plan.Actions.Select(a => a.Kind).Distinct().Where(_handlers.ContainsKey).Select(k => _handlers[k]).Distinct())
        {
            try
            {
                h.PlanFinished(plan);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException and not AccessViolationException)
            {
                // only per-plan memory: nothing on disk depends on it
            }
        }

        var report = new OperationReport(plan.Id, plan.ModuleId, true, RefusalCodes.None, outcomes, affected);
        TryAudit(plan.ModuleId, "operation.end", $"ok={report.Succeeded};skipped={report.Skipped};failed={report.Failed}", plan.Id, detail: $"bytes={affected}");
        try
        {
            DeleteJournal(plan.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover journal only makes the next start-up report this (finished) operation as interrupted.
        }
        return report;
    }

    /// <summary>Outcome of an action that ran but whose result could not be confirmed.</summary>
    public const string VerifyFailed = "verify.failed";

    /// <summary>A log write that fails (file locked, disk full) never stops a plan half-way.</summary>
    private bool TryAudit(string module, string evt, string outcome, string? operationId = null, string? target = null, string? detail = null)
    {
        try
        {
            return _audit.TryWrite(module, evt, outcome, operationId, target, detail);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            return false; // a custom log whose TryWrite still throws
        }
    }

    private void RollBack(OperationPlan plan, List<ActionOutcome> outcomes)
    {
        var byId = plan.Actions.ToDictionary(a => a.Id, StringComparer.Ordinal);
        for (var i = outcomes.Count - 1; i >= 0; i--)
        {
            var o = outcomes[i];
            if (o.Status != ActionStatus.Succeeded && o.ReasonCode != VerifyFailed)
            {
                continue;
            }

            var a = byId[o.ActionId];
            ActionOutcome? rb;
            try
            {
                rb = _handlers[a.Kind].Rollback(a, o);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException and not AccessViolationException)
            {
                rb = null; // reported as «rollback-failed»: the quarantine record of the file is kept, so it stays restorable
            }

            var ok = rb is not null && rb.Status == ActionStatus.Succeeded;
            outcomes[i] = ok ? o with { Status = ActionStatus.RolledBack, ReasonCode = "rolled-back" } : o with { Detail = "rollback-failed" };
            TryAudit(plan.ModuleId, "action.rollback", ok ? "ok" : "failed", plan.Id, a.Target);
        }
    }

    /// <summary>Journals left behind by a crash: these operations were interrupted and are never auto-resumed.</summary>
    public static IReadOnlyList<OperationJournal> FindInterrupted(string journalDirectory)
    {
        if (!Directory.Exists(journalDirectory))
        {
            return [];
        }

        // Only a journal stored under its own name counts: a copy («op-… - Copia.json») or a file whose plan id does not
        // match its name could never be dismissed and would bring the same question back at every start. Those are set
        // aside once («.stray», never read again) and never acted on.
        var found = new List<OperationJournal>();
        foreach (var f in Directory.EnumerateFiles(journalDirectory, "op-*.json").ToList())
        {
            var j = AtomicFile.ReadJson<OperationJournal?>(f, () => null);
            if (j is null || string.IsNullOrEmpty(j.PlanId))
            {
                continue;
            }

            if (!string.Equals(Path.GetFileName(f), $"op-{j.PlanId}.json", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    File.Move(f, f + ".stray", overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }

                continue;
            }

            found.Add(j);
        }

        return found
            .Select(j => j with
            {
                ModuleId = j.ModuleId ?? "unknown",
                Title = j.Title ?? string.Empty,
                Completed = (j.Completed ?? []).Where(c => !string.IsNullOrEmpty(c)).ToList(),
                Groups = j.Groups?.Where(g => !string.IsNullOrEmpty(g)).Distinct(StringComparer.Ordinal).ToList(),
            })
            .ToList();
    }

    /// <summary>Records in a kept journal that its "must wait" notice was shown (atomic rewrite; false if not written).</summary>
    public static bool MarkWaitNoticeShown(string journalDirectory, OperationJournal journal)
    {
        ArgumentNullException.ThrowIfNull(journal);
        var id = journal.PlanId;
        if (string.IsNullOrEmpty(id) || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
        {
            return false;
        }

        var f = Path.Combine(journalDirectory, $"op-{id}.json");
        if (!File.Exists(f))
        {
            return false;
        }

        try
        {
            // The journal as it is on disk now (it may have been narrowed earlier in this start), only the flag changes.
            var now = Storage.AtomicFile.ReadJson<OperationJournal?>(f, () => null);
            if (now is null || now.PlanId != id)
            {
                return false;
            }

            Storage.AtomicFile.WriteJson(f, now with { WaitNoticeShown = true });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Narrows a kept journal to the groups still to handle (the others were explained to the user and are not raised again).
    /// Atomic rewrite of the existing file only; false if it cannot be written (it then simply comes back as it was).
    /// </summary>
    public static bool NarrowInterrupted(string journalDirectory, OperationJournal journal, IReadOnlyCollection<string> dropGroups)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(dropGroups);
        var id = journal.PlanId;
        if (string.IsNullOrEmpty(id) || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') || journal.Groups is null)
        {
            return false;
        }

        var f = Path.Combine(journalDirectory, $"op-{id}.json");
        if (!File.Exists(f))
        {
            return false;
        }

        try
        {
            Storage.AtomicFile.WriteJson(f, journal with { Groups = journal.Groups.Where(g => !dropGroups.Contains(g)).ToList() });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool DismissInterrupted(string journalDirectory, string planId)
    {
        ArgumentNullException.ThrowIfNull(planId);
        if (planId.Length == 0 || planId.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
        {
            return false;
        }

        var f = Path.Combine(journalDirectory, $"op-{planId}.json");
        if (!File.Exists(f))
        {
            return false;
        }

        try
        {
            File.Delete(f);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // held right now: it is shown again at the next start, nothing else is affected
        }
    }

    /// <summary>The journal only tells a recovery how far a plan got: a failure to write it never stops a plan half-way.</summary>
    private bool TryWriteJournal(OperationJournal j)
    {
        try
        {
            WriteJournal(j);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void WriteJournal(OperationJournal j)
    {
        if (_journalDirectory is not null)
        {
            AtomicFile.WriteJson(Path.Combine(_journalDirectory, $"op-{j.PlanId}.json"), j);
        }
    }

    private void DeleteJournal(string planId)
    {
        if (_journalDirectory is not null)
        {
            var f = Path.Combine(_journalDirectory, $"op-{planId}.json");
            if (File.Exists(f))
            {
                File.Delete(f);
            }
        }
    }
}

/// <param name="Groups">Quarantine groups (removal ids) a restore plan works on: a restore interrupted half-way can be finished.</param>
/// <remarks><see cref="WaitNoticeShown"/>: the user was already told why this journal must wait (changes off for a reason a
/// restart does not end); kept in the journal itself, so no log rotation brings the notice back.</remarks>
public sealed record OperationJournal(string PlanId, string ModuleId, string Title, DateTimeOffset StartedUtc, IReadOnlyList<string> Completed, IReadOnlyList<string>? Groups = null, bool WaitNoticeShown = false);
