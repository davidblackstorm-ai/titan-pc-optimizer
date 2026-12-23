using VoltMachyne.Titan.Core.Audit;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Presentation.Services;
using Xunit;

namespace VoltMachyne.Titan.Presentation.Tests;

/// <summary>Closing TITAN while a plan runs: the plan is stopped and rolled back whole, never cut between two moves.</summary>
public sealed class RunningOperationsTests
{
    private sealed class Allow : IModificationGate
    {
        public string CheckModificationsAllowed() => RefusalCodes.None;
    }

    private sealed class NoAudit : IAuditLog
    {
        public void Write(string module, string evt, string outcome, string? operationId = null, string? target = null, string? detail = null)
        {
        }

        public IReadOnlyList<AuditEntry> ReadRecent(int max) => [];
    }

    /// <summary>A slow, undoable move: "done" holds what is moved right now.</summary>
    private sealed class SlowMove : IActionHandler
    {
        public HashSet<string> Done { get; } = [];

        public ManualResetEventSlim Started { get; } = new();

        public ActionKind Kind => ActionKind.RenameFile;

        public ActionOutcome Execute(PlannedAction action, OperationPlan plan, CancellationToken cancellationToken)
        {
            Started.Set();
            Thread.Sleep(30);
            lock (Done)
            {
                Done.Add(action.Id);
            }

            return ActionOutcome.Ok(action.Id);
        }

        public bool Verify(PlannedAction action, ActionOutcome outcome) => true;

        public ActionOutcome? Rollback(PlannedAction action, ActionOutcome outcome)
        {
            lock (Done)
            {
                Done.Remove(action.Id);
            }

            return ActionOutcome.Ok(action.Id); // undone (the executor marks it rolled back)
        }
    }

    [Fact]
    public async Task Exit_during_an_all_or_nothing_plan_stops_it_and_rolls_it_back_before_titan_goes()
    {
        var handler = new SlowMove();
        var executor = new OperationExecutor([handler], new Allow(), new NoAudit(), journalDirectory: Directory.CreateTempSubdirectory("titan-run-").FullName);
        const string root = @"C:\Users\mario\Pictures\Vacanze";
        var actions = Enumerable.Range(0, 200).Select(i => new PlannedAction("a" + i, ActionKind.RenameFile, root + $"\\{i}.jpg", null, 0, RiskLevel.Low, "rename", true,
            new Dictionary<string, string> { ["newPath"] = root + $"\\n{i}.jpg" })).ToList();
        var plan = new OperationPlan("rename", "rename", new OperationScope("rename", [root]), actions, DateTimeOffset.UtcNow) { Transactional = true };
        var confirmation = Confirmation.For(plan, actions.Select(a => a.Id), RiskLevel.Low, DateTimeOffset.UtcNow);
        var running = new RunningOperations();

        var run = Task.Run(() => running.Execute(executor, plan, confirmation));
        Assert.True(handler.Started.Wait(10_000));
        Assert.True(running.Any);
        Assert.True(await running.StopAndWaitAsync(TimeSpan.FromSeconds(30))); // what «Esci» does before shutting down

        var report = await run;
        Assert.False(running.Any);
        Assert.Empty(handler.Done); // nothing left half done
        Assert.Contains(report.Outcomes, o => o.Status == ActionStatus.RolledBack);
        Assert.True(report.Outcomes.Count < 200); // stopped, not finished
    }

    [Fact]
    public async Task Once_titan_is_closing_no_further_plan_of_a_batch_is_started()
    {
        var handler = new SlowMove();
        var executor = new OperationExecutor([handler], new Allow(), new NoAudit(), journalDirectory: Directory.CreateTempSubdirectory("titan-run-").FullName);
        const string root = @"C:\Users\mario\Pictures";
        OperationPlan One(int i)
        {
            var a = new PlannedAction("a" + i, ActionKind.RenameFile, root + $"\\{i}.jpg", null, 0, RiskLevel.Low, "rename", true, new Dictionary<string, string> { ["newPath"] = root + $"\\n{i}.jpg" });
            return new OperationPlan("rename", "rename", new OperationScope("rename", [root]), [a], DateTimeOffset.UtcNow);
        }

        var running = new RunningOperations();
        var first = One(1);
        Assert.Equal(1, running.Execute(executor, first, Confirmation.For(first, ["a1"], RiskLevel.Low, DateTimeOffset.UtcNow)).Succeeded);
        Assert.True(await running.StopAndWaitAsync(TimeSpan.FromSeconds(1))); // Windows logs off between two plugins
        var second = One(2);
        Assert.Equal(0, running.Execute(executor, second, Confirmation.For(second, ["a2"], RiskLevel.Low, DateTimeOffset.UtcNow)).Succeeded);
        Assert.DoesNotContain("a2", handler.Done);
    }

    [Fact]
    public async Task After_a_cancelled_sign_out_new_work_runs_again()
    {
        var handler = new SlowMove();
        var executor = new OperationExecutor([handler], new Allow(), new NoAudit(), journalDirectory: Directory.CreateTempSubdirectory("titan-run-").FullName);
        const string root = @"C:\Users\mario\Pictures";
        var a = new PlannedAction("a1", ActionKind.RenameFile, root + "\\1.jpg", null, 0, RiskLevel.Low, "rename", true, new Dictionary<string, string> { ["newPath"] = root + "\\n1.jpg" });
        var plan = new OperationPlan("rename", "rename", new OperationScope("rename", [root]), [a], DateTimeOffset.UtcNow);

        var running = new RunningOperations();
        Assert.True(running.StopAndWait(TimeSpan.FromSeconds(1))); // sign-out asked…
        running.Resume();                                          // …and cancelled: TITAN goes on
        Assert.False(running.Stopping);
        Assert.Equal(1, running.Execute(executor, plan, Confirmation.For(plan, ["a1"], RiskLevel.Low, DateTimeOffset.UtcNow)).Succeeded);
        Assert.Equal(7, await running.RunAsync(_ => Task.FromResult(7)));   // a backup or restore too
    }

    [Fact]
    public void With_nothing_running_exit_does_not_wait()
    {
        var running = new RunningOperations();
        Assert.False(running.Any);
        Assert.True(running.StopAndWait(TimeSpan.Zero));
    }
}
