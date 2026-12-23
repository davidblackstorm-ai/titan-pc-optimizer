using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.Tests;

public class OperationExecutorTests
{
    private readonly ExecutorHarness _h = new();

    private OperationPlan OneFilePlan(out string path)
    {
        path = ExecutorHarness.Temp + @"\old.tmp";
        _h.Fs.AddFile(path, 1234);
        return _h.Plan(_h.Quarantine("a1", path));
    }

    [Fact]
    public void Simple_mode_gate_refuses_and_nothing_changes()
    {
        var plan = OneFilePlan(out var path);
        _h.Gate.Result = RefusalCodes.ReadOnlyMode;
        var r = _h.Executor.Execute(plan, _h.ConfirmAll(plan));
        Assert.False(r.Executed);
        Assert.Equal(RefusalCodes.ReadOnlyMode, r.RefusalCode);
        Assert.True(_h.Fs.Exists(path));
        Assert.Empty(_h.Fs.Mutations);
    }

    [Fact]
    public void Safe_mode_gate_refuses() =>
        AssertRefused(p => { _h.Gate.Result = RefusalCodes.SafeMode; return _h.ConfirmAll(p); }, RefusalCodes.SafeMode);

    [Fact]
    public void Confirmation_with_tampered_hash_is_refused() =>
        AssertRefused(p => _h.ConfirmAll(p) with { PlanHash = new string('0', 64) }, RefusalCodes.HashMismatch);

    [Fact]
    public void Confirmation_for_another_plan_is_refused()
    {
        var other = _h.Plan();
        AssertRefused(_ => Confirmation.For(other, ["a1"], RiskLevel.Medium, _h.Time.Now), RefusalCodes.WrongPlan);
    }

    [Fact]
    public void Expired_confirmation_is_refused() =>
        AssertRefused(p => { var c = _h.ConfirmAll(p); _h.Time.Now = _h.Time.Now.AddMinutes(16); return c; }, RefusalCodes.Expired);

    [Fact]
    public void Confirmation_from_the_future_is_refused() =>
        AssertRefused(p => _h.ConfirmAll(p) with { ConfirmedUtc = _h.Time.Now.AddHours(1) }, RefusalCodes.Expired);

    [Fact]
    public void Nothing_approved_is_refused() =>
        AssertRefused(p => Confirmation.For(p, [], RiskLevel.High, _h.Time.Now), RefusalCodes.NothingApproved);

    [Fact]
    public void Approving_an_unknown_action_is_refused() =>
        AssertRefused(p => Confirmation.For(p, ["a1", "injected"], RiskLevel.High, _h.Time.Now), RefusalCodes.UnknownActionApproved);

    [Fact]
    public void Risk_above_acknowledged_level_is_refused()
    {
        var path = ExecutorHarness.Temp + @"\r.tmp";
        _h.Fs.AddFile(path);
        var plan = _h.Plan(_h.Quarantine("a1", path, RiskLevel.High));
        var r = _h.Executor.Execute(plan, _h.ConfirmAll(plan, RiskLevel.Medium));
        Assert.Equal(RefusalCodes.RiskNotAcknowledged, r.RefusalCode);
        Assert.True(_h.Fs.Exists(path));
    }

    [Fact]
    public void Blocked_actions_can_never_be_approved()
    {
        var path = ExecutorHarness.Temp + @"\b.tmp";
        _h.Fs.AddFile(path);
        var plan = _h.Plan(_h.Quarantine("a1", path, RiskLevel.Blocked));
        var r = _h.Executor.Execute(plan, _h.ConfirmAll(plan, RiskLevel.Blocked));
        Assert.Equal(RefusalCodes.BlockedActionApproved, r.RefusalCode);
    }

    [Fact]
    public void A_confirmation_can_be_used_only_once()
    {
        var plan = OneFilePlan(out _);
        var c = _h.ConfirmAll(plan);
        Assert.True(_h.Executor.Execute(plan, c).Executed);
        Assert.Equal(RefusalCodes.Reused, _h.Executor.Execute(plan, c).RefusalCode);
    }

    [Fact]
    public void Limits_on_number_of_actions_are_enforced()
    {
        var actions = Enumerable.Range(0, 5).Select(i =>
        {
            var p = ExecutorHarness.Temp + $@"\f{i}.tmp";
            _h.Fs.AddFile(p);
            return _h.Quarantine("a" + i, p);
        }).ToArray();
        var plan = _h.Plan(actions);
        var ex = new OperationExecutor([], _h.Gate, _h.Audit, _h.Time, new ExecutionLimits(MaxActions: 3));
        Assert.Equal(RefusalCodes.NoHandler, ex.Validate(plan, _h.ConfirmAll(plan)));
        var limited = new OperationExecutor([new QuarantineFileHandler(_h.Policy, _h.Fs, _h.Store, _h.Time)], _h.Gate, _h.Audit, _h.Time, new ExecutionLimits(MaxActions: 3));
        Assert.Equal(RefusalCodes.TooManyActions, limited.Validate(plan, _h.ConfirmAll(plan)));
        var bytesLimited = new OperationExecutor([new QuarantineFileHandler(_h.Policy, _h.Fs, _h.Store, _h.Time)], _h.Gate, _h.Audit, _h.Time, new ExecutionLimits(MaxTotalBytes: 100));
        Assert.Equal(RefusalCodes.TooManyBytes, bytesLimited.Validate(plan, _h.ConfirmAll(plan)));
    }

    [Fact]
    public void Only_approved_actions_run()
    {
        var p1 = ExecutorHarness.Temp + @"\1.tmp";
        var p2 = ExecutorHarness.Temp + @"\2.tmp";
        _h.Fs.AddFile(p1);
        _h.Fs.AddFile(p2);
        var plan = _h.Plan(_h.Quarantine("a1", p1), _h.Quarantine("a2", p2));
        var r = _h.Executor.Execute(plan, Confirmation.For(plan, ["a2"], RiskLevel.Low, _h.Time.Now));
        Assert.True(_h.Fs.Exists(p1));
        Assert.False(_h.Fs.Exists(p2));
        Assert.Equal(ActionStatus.NotApproved, r.Outcomes.Single(o => o.ActionId == "a1").Status);
        Assert.Equal(1, r.Succeeded);
    }

    [Fact]
    public void Refusals_and_actions_are_audited()
    {
        var plan = OneFilePlan(out var path);
        _h.Executor.Execute(plan, _h.ConfirmAll(plan) with { PlanHash = "x" });
        _h.Executor.Execute(plan, _h.ConfirmAll(plan));
        Assert.Contains(_h.Audit.Entries, e => e.Event == "operation.refused");
        Assert.Contains(_h.Audit.Entries, e => e.Event == "action.QuarantineFile" && e.Target == path);
        Assert.Contains(_h.Audit.Entries, e => e.Event == "operation.end");
    }

    [Fact]
    public void Cancellation_skips_remaining_actions()
    {
        var plan = OneFilePlan(out var path);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var r = _h.Executor.Execute(plan, _h.ConfirmAll(plan), cts.Token);
        Assert.Equal("cancelled", r.Outcomes.Single().ReasonCode);
        Assert.True(_h.Fs.Exists(path));
    }

    [Fact]
    public void Plan_hash_changes_when_any_action_field_changes()
    {
        var a = new PlannedAction("a", ActionKind.QuarantineFile, @"C:\x\y", new FileIdentity("v", "1", 1, 1), 1, RiskLevel.Low, "r", true);
        var scope = new OperationScope("s", [@"C:\x"]);
        var p1 = new OperationPlan("m", "t", scope, [a], DateTimeOffset.UnixEpoch);
        var h1 = p1.ComputeHash();
        Assert.Equal(h1, p1.ComputeHash());
        var p2 = new OperationPlan("m", "t", scope, [a with { Target = @"C:\x\z" }], DateTimeOffset.UnixEpoch);
        Assert.NotEqual(p1.ComputeHash(), p2.ComputeHash());
    }

    [Fact]
    public void Duplicate_action_ids_are_rejected()
    {
        var a = new PlannedAction("a", ActionKind.QuarantineFile, @"C:\x\y", null, 1, RiskLevel.Low, "r", true);
        Assert.Throws<ArgumentException>(() => new OperationPlan("m", "t", new OperationScope("s", [@"C:\x"]), [a, a], DateTimeOffset.UnixEpoch));
    }

    private void AssertRefused(Func<OperationPlan, Confirmation> confirm, string code)
    {
        var plan = OneFilePlan(out var path);
        var c = confirm(plan);
        var r = _h.Executor.Execute(plan, c);
        Assert.False(r.Executed);
        Assert.Equal(code, r.RefusalCode);
        Assert.True(_h.Fs.Exists(path));
        Assert.Empty(_h.Fs.Mutations);
    }
}
