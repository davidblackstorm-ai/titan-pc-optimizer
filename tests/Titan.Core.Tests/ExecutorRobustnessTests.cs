using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Testing;
using VoltMachyne.Titan.Core.Audit;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;
using Xunit;

namespace VoltMachyne.Titan.Core.Tests;

/// <summary>An action that throws, a cancel in the middle, a log that cannot be written: the plan still ends cleanly.</summary>
public sealed class ExecutorRobustnessTests
{
    private sealed class ThrowOnSecond(IActionHandler inner, Exception ex) : IActionHandler
    {
        private int _n;

        public ActionKind Kind => inner.Kind;

        public ActionOutcome Execute(PlannedAction action, OperationPlan plan, CancellationToken cancellationToken) =>
            ++_n == 2 ? throw ex : inner.Execute(action, plan, cancellationToken);

        public bool Verify(PlannedAction action, ActionOutcome outcome) => inner.Verify(action, outcome);

        public ActionOutcome? Rollback(PlannedAction action, ActionOutcome outcome) => inner.Rollback(action, outcome);
    }

    private sealed class FlakyAudit : IAuditLog
    {
        public string? FailOn { get; set; }

        public List<string> Events { get; } = [];

        public void Write(string module, string evt, string outcome, string? operationId = null, string? target = null, string? detail = null)
        {
            if (evt == FailOn || (FailOn == "action.*" && evt.StartsWith("action.", StringComparison.Ordinal)))
            {
                throw new IOException("disk full");
            }

            Events.Add(evt);
        }

        public IReadOnlyList<AuditEntry> ReadRecent(int max) => [];
    }

    private static (OperationExecutor Exec, ExecutorHarness H) Build(Exception? second = null, IAuditLog? audit = null)
    {
        var h = new ExecutorHarness();
        IActionHandler q = new QuarantineFileHandler(h.Policy, h.Fs, h.Store, h.Time);
        if (second is not null)
        {
            q = new ThrowOnSecond(q, second);
        }

        return (new OperationExecutor([q, new QuarantineRestoreHandler(h.Policy, h.Fs, h.Store)], h.Gate, audit ?? h.Audit, h.Time), h);
    }

    private static OperationPlan TwoFiles(ExecutorHarness h, bool transactional)
    {
        h.Fs.AddFile(ExecutorHarness.Temp + @"\a.tmp");
        h.Fs.AddFile(ExecutorHarness.Temp + @"\b.tmp");
        return new OperationPlan("cleaner", "test", h.TempScope, [h.Quarantine("1", ExecutorHarness.Temp + @"\a.tmp"), h.Quarantine("2", ExecutorHarness.Temp + @"\b.tmp")], h.Time.Now)
        {
            Transactional = transactional,
        };
    }

    [Theory]
    [InlineData(typeof(OperationCanceledException))]
    [InlineData(typeof(ArgumentException))]
    [InlineData(typeof(NullReferenceException))]
    public void A_transactional_plan_whose_second_action_throws_puts_the_first_back(Type exType)
    {
        var (exec, h) = Build((Exception)Activator.CreateInstance(exType)!);
        var plan = TwoFiles(h, transactional: true);
        var r = exec.Execute(plan, h.ConfirmAll(plan));
        Assert.True(r.Executed);
        Assert.Equal(0, r.Succeeded);
        Assert.True(h.Fs.Exists(ExecutorHarness.Temp + @"\a.tmp")); // rolled back
        Assert.True(h.Fs.Exists(ExecutorHarness.Temp + @"\b.tmp")); // never moved
        Assert.Empty(h.Store.Items);
        Assert.Contains(h.Audit.Entries, e => e.Event == "operation.end");
    }

    [Fact]
    public void A_cancel_in_an_ordinary_plan_skips_that_action_and_keeps_the_rest_consistent()
    {
        var (exec, h) = Build(new OperationCanceledException());
        var plan = TwoFiles(h, transactional: false);
        var r = exec.Execute(plan, h.ConfirmAll(plan));
        Assert.Equal(1, r.Succeeded);
        Assert.Contains(r.Outcomes, o => o.ActionId == "2" && o.Status == ActionStatus.Skipped && o.ReasonCode == "cancelled");
        Assert.Single(h.Store.Items); // the moved file is recorded and restorable
    }

    [Fact]
    public void Nothing_changes_when_the_start_of_the_operation_cannot_be_logged()
    {
        var audit = new FlakyAudit { FailOn = "operation.start" };
        var (exec, h) = Build(audit: audit);
        var plan = TwoFiles(h, transactional: false);
        var r = exec.Execute(plan, h.ConfirmAll(plan));
        Assert.False(r.Executed);
        Assert.Equal(RefusalCodes.LogUnavailable, r.RefusalCode);
        Assert.True(h.Fs.Exists(ExecutorHarness.Temp + @"\a.tmp"));
        Assert.Empty(h.Store.Items);
    }

    [Fact]
    public void A_log_that_fails_half_way_never_leaves_a_plan_half_done()
    {
        var audit = new FlakyAudit { FailOn = "action.*" };
        var (exec, h) = Build(audit: audit);
        var plan = TwoFiles(h, transactional: false);
        var r = exec.Execute(plan, h.ConfirmAll(plan));
        Assert.Equal(2, r.Succeeded);
        Assert.Equal(2, h.Store.Items.Count); // the quarantine index (written before each move) still knows both files
        Assert.Contains("operation.end", audit.Events);
    }
}

public sealed class QuarantineAfterMoveTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_file_that_moved_but_failed_its_final_check_is_never_an_orphan(bool transactional)
    {
        var h = new ExecutorHarness();
        h.Fs.AddFile(ExecutorHarness.Temp + @"\a.tmp");
        var plan = new OperationPlan("cleaner", "test", h.TempScope, [h.Quarantine("1", ExecutorHarness.Temp + @"\a.tmp")], h.Time.Now) { Transactional = transactional };
        h.Fs.FailAfterMove = true;
        var r = h.Executor.Execute(plan, h.ConfirmAll(plan));
        h.Fs.FailAfterMove = false;
        if (transactional)
        {
            Assert.True(h.Fs.Exists(ExecutorHarness.Temp + @"\a.tmp")); // put back
            Assert.Empty(h.Store.Items);
        }
        else
        {
            var item = Assert.Single(h.Store.Items); // still recorded: listed and restorable
            Assert.True(h.Fs.Exists(item.StoredPath));
            Assert.Equal(ActionStatus.Failed, r.Outcomes.Single().Status);
        }
    }
}

public sealed class QuarantineLockTests
{
    /// <summary>A disk that answers slowly (spun down, network): each probe takes 300 ms.</summary>
    private sealed class SlowProbe(ISecureFileSystem inner) : ISecureFileSystem
    {
        public ManualResetEventSlim Probing { get; } = new();

        public FileEntry? Probe(string canonicalPath)
        {
            Probing.Set();
            Thread.Sleep(300);
            return inner.Probe(canonicalPath);
        }

        public bool HasReparsePointInPath(string canonicalPath) => inner.HasReparsePointInPath(canonicalPath);

        public IEnumerable<FileEntry> Enumerate(string d, bool r, CancellationToken c, bool withIdentity = true) => inner.Enumerate(d, r, c, withIdentity);

        public FsResult MoveVerified(string s, FileIdentity e, string d, OperationScope a, OperationScope b) => inner.MoveVerified(s, e, d, a, b);

        public FsResult DeleteVerified(string p, FileIdentity e, OperationScope s) => inner.DeleteVerified(p, e, s);

        public FsResult RecycleVerified(string p, FileIdentity e, OperationScope s) => inner.RecycleVerified(p, e, s);

        public Stream OpenReadNoFollow(string p) => inner.OpenReadNoFollow(p);

        public FsResult EnsureDirectory(string p, OperationScope s) => inner.EnsureDirectory(p, s);

        public FsResult DeleteEmptyDirectory(string p, OperationScope s) => inner.DeleteEmptyDirectory(p, s);

        public long? GetFreeBytes(string p) => inner.GetFreeBytes(p);

        public string? GetVolumeId(string p) => inner.GetVolumeId(p);
    }

    [Fact]
    public async Task Reading_the_quarantine_list_never_waits_for_the_disk_check_at_start_up()
    {
        var h = new ExecutorHarness();
        for (var i = 0; i < 4; i++)
        {
            h.Fs.AddFile(ExecutorHarness.Temp + $@"\f{i}.tmp");
        }

        var plan = new OperationPlan("cleaner", "t", h.TempScope, Enumerable.Range(0, 4).Select(i => h.Quarantine("q" + i, ExecutorHarness.Temp + $@"\f{i}.tmp")).ToList(), h.Time.Now);
        h.Executor.Execute(plan, h.ConfirmAll(plan));
        var slow = new SlowProbe(h.Fs);
        var reconcile = Task.Run(() => h.Store.Reconcile(slow)); // 4 probes ≈ 1.2 s
        Assert.True(slow.Probing.Wait(30_000)); // only waits for the check to begin (a busy runner can start the task late)
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var items = h.Store.Items; // what the tray reads
        sw.Stop();
        Assert.Equal(4, items.Count);
        Assert.True(sw.ElapsedMilliseconds < 200, $"list read waited {sw.ElapsedMilliseconds} ms");
        Assert.Equal(0, await reconcile);
    }
}

public sealed class TransactionalCancelAndJournalTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "titan-journal-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (File.Exists(_dir))
        {
            File.Delete(_dir);
        }
        else if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private sealed class CancelAfterFirst(IActionHandler inner, CancellationTokenSource cts) : IActionHandler
    {
        public ActionKind Kind => inner.Kind;

        public ActionOutcome Execute(PlannedAction action, OperationPlan plan, CancellationToken cancellationToken)
        {
            var o = inner.Execute(action, plan, cancellationToken);
            cts.Cancel(); // «Interrompi» pressed right after the first file moved
            return o;
        }

        public bool Verify(PlannedAction action, ActionOutcome outcome) => inner.Verify(action, outcome);

        public ActionOutcome? Rollback(PlannedAction action, ActionOutcome outcome) => inner.Rollback(action, outcome);
    }

    private sealed class BreakJournalAfterFirst(IActionHandler inner, string journalDir, FakeTime time) : IActionHandler
    {
        public ActionKind Kind => inner.Kind;

        public ActionOutcome Execute(PlannedAction action, OperationPlan plan, CancellationToken cancellationToken)
        {
            var o = inner.Execute(action, plan, cancellationToken);
            if (Directory.Exists(journalDir))
            {
                Directory.Delete(journalDir, true);
                File.WriteAllText(journalDir, "not a folder"); // the journal folder can no longer be written
            }

            time.Now += TimeSpan.FromSeconds(3); // forces a progress write
            return o;
        }

        public bool Verify(PlannedAction action, ActionOutcome outcome) => inner.Verify(action, outcome);

        public ActionOutcome? Rollback(PlannedAction action, ActionOutcome outcome) => inner.Rollback(action, outcome);
    }

    private static OperationPlan Three(ExecutorHarness h, bool transactional)
    {
        for (var i = 0; i < 3; i++)
        {
            h.Fs.AddFile(ExecutorHarness.Temp + $@"\f{i}.tmp");
        }

        return new OperationPlan("plugins", "t", h.TempScope, Enumerable.Range(0, 3).Select(i => h.Quarantine("a" + i, ExecutorHarness.Temp + $@"\f{i}.tmp")).ToList(), h.Time.Now) { Transactional = transactional };
    }

    [Fact]
    public void Interrompi_between_two_actions_of_an_all_or_nothing_plan_puts_everything_back()
    {
        var h = new ExecutorHarness();
        using var cts = new CancellationTokenSource();
        var exec = new OperationExecutor([new CancelAfterFirst(new QuarantineFileHandler(h.Policy, h.Fs, h.Store, h.Time), cts), new QuarantineRestoreHandler(h.Policy, h.Fs, h.Store)], h.Gate, h.Audit, h.Time);
        var plan = Three(h, transactional: true);
        var r = exec.Execute(plan, h.ConfirmAll(plan), cts.Token);
        Assert.Equal(0, r.Succeeded);
        Assert.All(Enumerable.Range(0, 3), i => Assert.True(h.Fs.Exists(ExecutorHarness.Temp + $@"\f{i}.tmp")));
        Assert.Empty(h.Store.Items);
    }

    [Fact]
    public void A_journal_that_cannot_be_written_half_way_never_aborts_the_plan()
    {
        var h = new ExecutorHarness();
        Directory.CreateDirectory(_dir);
        var exec = new OperationExecutor([new BreakJournalAfterFirst(new QuarantineFileHandler(h.Policy, h.Fs, h.Store, h.Time), _dir, h.Time), new QuarantineRestoreHandler(h.Policy, h.Fs, h.Store)], h.Gate, h.Audit, h.Time, journalDirectory: _dir);
        var plan = Three(h, transactional: false);
        var r = exec.Execute(plan, h.ConfirmAll(plan));
        Assert.Equal(3, r.Succeeded);
        Assert.Contains(h.Audit.Entries, e => e.Event == "operation.end");
    }

    [Fact]
    public void Nothing_changes_when_the_journal_cannot_even_be_started()
    {
        var h = new ExecutorHarness();
        File.WriteAllText(_dir, "not a folder");
        var exec = new OperationExecutor([new QuarantineFileHandler(h.Policy, h.Fs, h.Store, h.Time)], h.Gate, h.Audit, h.Time, journalDirectory: _dir);
        var plan = Three(h, transactional: false);
        var r = exec.Execute(plan, h.ConfirmAll(plan));
        Assert.False(r.Executed);
        Assert.Empty(h.Store.Items);
    }
}

public sealed class ReconcileDuringMoveTests
{
    /// <summary>Opening the Cleaner page (which reconciles the quarantine) exactly while a file is being moved in.</summary>
    private sealed class ReconcileInsideMove(InMemoryFileSystem inner, Func<QuarantineStore> store) : ISecureFileSystem
    {
        public int Dropped { get; private set; }

        public FsResult MoveVerified(string s, FileIdentity e, string d, OperationScope a, OperationScope b)
        {
            Dropped += store().Reconcile(inner);
            return inner.MoveVerified(s, e, d, a, b);
        }

        public FileEntry? Probe(string p) => inner.Probe(p);

        public bool HasReparsePointInPath(string p) => inner.HasReparsePointInPath(p);

        public IEnumerable<FileEntry> Enumerate(string d, bool r, CancellationToken c, bool withIdentity = true) => inner.Enumerate(d, r, c, withIdentity);

        public FsResult DeleteVerified(string p, FileIdentity e, OperationScope s) => inner.DeleteVerified(p, e, s);

        public FsResult RecycleVerified(string p, FileIdentity e, OperationScope s) => inner.RecycleVerified(p, e, s);

        public Stream OpenReadNoFollow(string p) => inner.OpenReadNoFollow(p);

        public FsResult EnsureDirectory(string p, OperationScope s) => inner.EnsureDirectory(p, s);

        public FsResult DeleteEmptyDirectory(string p, OperationScope s) => inner.DeleteEmptyDirectory(p, s);

        public long? GetFreeBytes(string p) => inner.GetFreeBytes(p);

        public string? GetVolumeId(string p) => inner.GetVolumeId(p);
    }

    [Fact]
    public void A_record_whose_file_is_still_moving_in_is_never_dropped()
    {
        var h = new ExecutorHarness();
        h.Fs.AddFile(ExecutorHarness.Temp + @"\a.tmp");
        var fs = new ReconcileInsideMove(h.Fs, () => h.Store);
        var exec = new OperationExecutor([new QuarantineFileHandler(h.Policy, fs, h.Store, h.Time)], h.Gate, h.Audit, h.Time);
        var plan = new OperationPlan("cleaner", "t", h.TempScope, [h.Quarantine("1", ExecutorHarness.Temp + @"\a.tmp")], h.Time.Now);
        var r = exec.Execute(plan, h.ConfirmAll(plan));
        Assert.Equal(1, r.Succeeded);
        Assert.Equal(0, fs.Dropped);
        Assert.Single(h.Store.Items);
        Assert.Equal(0, h.Store.Reconcile(h.Fs)); // after the move it is judged normally (its file exists)
    }
}
