namespace VoltMachyne.Titan.Core.Operations;

/// <summary>Executes one kind of action. Handlers must re-validate the target themselves (never trust the plan alone).</summary>
public interface IActionHandler
{
    ActionKind Kind { get; }

    ActionOutcome Execute(PlannedAction action, OperationPlan plan, CancellationToken cancellationToken);

    /// <summary>Post-condition check after a successful execution.</summary>
    bool Verify(PlannedAction action, ActionOutcome outcome);

    /// <summary>Undo a succeeded action (used by transactional plans). Returns null when not supported.</summary>
    ActionOutcome? Rollback(PlannedAction action, ActionOutcome outcome) => null;

    /// <summary>Called once when a plan that used this handler has ended (rollback done): per-plan state can be dropped.</summary>
    void PlanFinished(OperationPlan plan)
    {
    }
}

/// <summary>Decides whether modifications are allowed at all (safe mode and invalid system locations refuse everything).</summary>
public interface IModificationGate
{
    /// <summary>Returns <see cref="RefusalCodes.None"/> when modifications are allowed.</summary>
    string CheckModificationsAllowed();
}

public sealed record ExecutionLimits(int MaxActions = 20_000, long MaxTotalBytes = 64L * 1024 * 1024 * 1024, int MaxFailuresBeforeAbort = 50, TimeSpan? ConfirmationLifetime = null)
{
    public TimeSpan Lifetime => ConfirmationLifetime ?? TimeSpan.FromMinutes(15);
}
