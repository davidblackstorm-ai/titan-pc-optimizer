using System.Security.Cryptography;
using System.Text;
using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.Operations;

public enum ActionKind
{
    QuarantineFile,
    RecycleFile,
    PurgeQuarantineItem,
    RestoreQuarantineItem,
    RenameFile,
    SetStartupItemEnabled,
    EmptyRecycleBin,

    /// <summary>Moves one file of an audio plugin (bundle file, DLL, companion) into the quarantine.</summary>
    QuarantinePlugin,
}

/// <summary>A single, fully described change. Created during dry-run; never mutated afterwards.</summary>
public sealed record PlannedAction(
    string Id,
    ActionKind Kind,
    string Target,
    FileIdentity? Identity,
    long SizeBytes,
    RiskLevel Risk,
    string ReasonCode,
    bool Reversible,
    IReadOnlyDictionary<string, string>? Parameters = null)
{
    public string? Param(string key) => Parameters is not null && Parameters.TryGetValue(key, out var v) ? v : null;

    internal string Canonical()
    {
        var sb = new StringBuilder();
        sb.Append(Id).Append('|').Append(Kind).Append('|').Append(Target).Append('|')
          .Append(Identity?.ToString() ?? "-").Append('|').Append(SizeBytes).Append('|').Append(Risk).Append('|')
          .Append(ReasonCode).Append('|').Append(Reversible);
        if (Parameters is not null)
        {
            foreach (var kv in Parameters.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                sb.Append('|').Append(kv.Key).Append('=').Append(kv.Value);
            }
        }

        return sb.ToString();
    }
}

/// <summary>Result of the dry-run: the exact list of actions that would run. Its hash binds the user's confirmation.</summary>
public sealed class OperationPlan
{
    public OperationPlan(string moduleId, string title, OperationScope scope, IEnumerable<PlannedAction> actions, DateTimeOffset createdUtc)
    {
        ArgumentException.ThrowIfNullOrEmpty(moduleId);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(actions);
        ModuleId = moduleId;
        Title = title;
        Scope = scope;
        Actions = actions.ToList();
        CreatedUtc = createdUtc;
        Id = Guid.NewGuid().ToString("N");
        if (Actions.Select(a => a.Id).Distinct(StringComparer.Ordinal).Count() != Actions.Count)
        {
            throw new ArgumentException("Action ids must be unique.", nameof(actions));
        }
    }

    public string Id { get; }

    public string ModuleId { get; }

    public string Title { get; }

    public OperationScope Scope { get; }

    /// <summary>When true, the first failure stops the plan and every succeeded action is rolled back.</summary>
    public bool Transactional { get; init; }

    public IReadOnlyList<PlannedAction> Actions { get; }

    public DateTimeOffset CreatedUtc { get; }

    public long TotalBytes => Actions.Where(a => a.Risk != RiskLevel.Blocked).Sum(a => a.SizeBytes);

    public RiskLevel MaxRisk => Actions.Count == 0 ? RiskLevel.Safe : Actions.Max(a => a.Risk);

    public string ComputeHash()
    {
        var sb = new StringBuilder();
        sb.Append(Id).Append('\n').Append(ModuleId).Append('\n').Append(Transactional).Append('\n');
        foreach (var r in Scope.AllowedRoots)
        {
            sb.Append("scope:").Append(r).Append('\n');
        }

        foreach (var a in Actions)
        {
            sb.Append(a.Canonical()).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }
}

/// <summary>
/// Specific user confirmation: names the plan (by hash), the exact actions approved and the highest risk the
/// user acknowledged. Expires and can be used only once.
/// </summary>
public sealed record Confirmation(string PlanId, string PlanHash, IReadOnlySet<string> ApprovedActionIds, RiskLevel AcknowledgedRisk, DateTimeOffset ConfirmedUtc)
{
    public static Confirmation For(OperationPlan plan, IEnumerable<string> approvedIds, RiskLevel acknowledgedRisk, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new Confirmation(plan.Id, plan.ComputeHash(), new HashSet<string>(approvedIds, StringComparer.Ordinal), acknowledgedRisk, now);
    }
}

public enum ActionStatus
{
    Succeeded,
    Skipped,
    Failed,
    NotApproved,
    RolledBack,
}

public sealed record ActionOutcome(string ActionId, ActionStatus Status, string ReasonCode, string? RestoreToken = null, string? Detail = null)
{
    public static ActionOutcome Ok(string id, string? restoreToken = null) => new(id, ActionStatus.Succeeded, ReasonCodes.Ok, restoreToken);

    public static ActionOutcome Skip(string id, string code, string? detail = null) => new(id, ActionStatus.Skipped, code, null, detail);

    public static ActionOutcome Fail(string id, string code, string? detail = null) => new(id, ActionStatus.Failed, code, null, detail);
}

public sealed record OperationReport(string PlanId, string ModuleId, bool Executed, string RefusalCode, IReadOnlyList<ActionOutcome> Outcomes, long BytesAffected)
{
    public int Succeeded => Outcomes.Count(o => o.Status == ActionStatus.Succeeded);

    public int Skipped => Outcomes.Count(o => o.Status is ActionStatus.Skipped or ActionStatus.NotApproved);

    public int Failed => Outcomes.Count(o => o.Status == ActionStatus.Failed);

    public static OperationReport Refused(OperationPlan plan, string code) => new(plan.Id, plan.ModuleId, false, code, [], 0);
}

public static class RefusalCodes
{
    public const string None = "none";
    public const string ReadOnlyMode = "refused.read-only-mode";
    public const string SafeMode = "refused.safe-mode";

    /// <summary>TITAN could not work out the Windows folders it must protect (e.g. a redirected network profile).</summary>
    public const string LocationsUnknown = "refused.locations-unknown";
    public const string SettingsUncertain = "refused.settings-uncertain";
    public const string SettingsUnreadable = "refused.settings-unreadable";
    public const string HashMismatch = "refused.plan-changed-after-confirmation";
    public const string WrongPlan = "refused.confirmation-for-other-plan";
    public const string Expired = "refused.confirmation-expired";
    public const string Reused = "refused.confirmation-already-used";
    public const string RiskNotAcknowledged = "refused.risk-not-acknowledged";
    public const string NothingApproved = "refused.nothing-approved";
    public const string UnknownActionApproved = "refused.unknown-action-approved";
    public const string TooManyActions = "refused.limit-actions";
    public const string TooManyBytes = "refused.limit-bytes";
    public const string BlockedActionApproved = "refused.blocked-action-approved";
    public const string NoHandler = "refused.no-handler";
    public const string ModuleUnavailable = "refused.module-circuit-open";
    public const string LogUnavailable = "refused.log-unavailable";
}
