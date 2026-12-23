using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.SystemInfo;

namespace VoltMachyne.Titan.Core.Operations;

/// <summary>Executor handler for reversible startup toggles.</summary>
public sealed class StartupToggleHandler : IActionHandler
{
    private readonly IStartupProvider _provider;

    public StartupToggleHandler(IStartupProvider provider) => _provider = provider;

    public ActionKind Kind => ActionKind.SetStartupItemEnabled;

    public const string AlreadySo = "startup.already";

    public ActionOutcome Execute(PlannedAction action, OperationPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        var enable = action.Param("enabled") == "true";
        // Read the real state first: an entry already as wanted (changed elsewhere since the list was read) is left alone,
        // and no undo is recorded for it, so «Annulla» never switches on something TITAN did not switch off.
        var now = _provider.List().FirstOrDefault(i => i.Id == action.Target);
        if (now is null)
        {
            return ActionOutcome.Skip(action.Id, ReasonCodes.NotFound);
        }

        if (now.Enabled == enable)
        {
            return ActionOutcome.Skip(action.Id, AlreadySo);
        }

        var r = _provider.SetEnabled(action.Target, enable);
        return r.Success ? ActionOutcome.Ok(action.Id, enable ? "false" : "true") : ActionOutcome.Skip(action.Id, r.ReasonCode);
    }

    public bool Verify(PlannedAction action, ActionOutcome outcome) =>
        action is not null && _provider.List().FirstOrDefault(i => i.Id == action.Target)?.Enabled == (action.Param("enabled") == "true");

    public ActionOutcome? Rollback(PlannedAction action, ActionOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(action);
        var r = _provider.SetEnabled(action.Target, action.Param("enabled") != "true");
        return r.Success ? ActionOutcome.Ok(action.Id) : null;
    }
}
