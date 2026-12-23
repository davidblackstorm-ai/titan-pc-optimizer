using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.Tests;

public sealed class QuarantinePurgeAccessTests
{
    private sealed class NoIdentity(ISecureFileSystem inner, string path) : ISecureFileSystem
    {
        public FileEntry? Probe(string p) => string.Equals(p, path, StringComparison.OrdinalIgnoreCase) && inner.Probe(p) is { } e ? e with { Identity = null } : inner.Probe(p);
        public bool HasReparsePointInPath(string p) => inner.HasReparsePointInPath(p);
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
    public void A_copy_that_is_there_but_cannot_be_opened_keeps_its_record()
    {
        var h = new ExecutorHarness();
        var path = ExecutorHarness.Temp + @"\p.tmp";
        h.Fs.AddFile(path);
        var plan = new OperationPlan("cleaner", "t", h.TempScope, [h.Quarantine("q0", path)], h.Time.Now);
        Assert.Equal(1, h.Executor.Execute(plan, h.ConfirmAll(plan)).Succeeded);
        var item = h.Store.Items.Single();
        var id = h.Fs.Probe(item.StoredPath)!.Identity;
        var fs = new NoIdentity(h.Fs, item.StoredPath);
        var ex = new OperationExecutor([new QuarantinePurgeHandler(fs, h.Store)], h.Gate, h.Audit, h.Time);
        var purge = new PlannedAction("p1", ActionKind.PurgeQuarantineItem, item.StoredPath, id, 1, RiskLevel.Medium, "purge", false, new Dictionary<string, string> { ["itemId"] = item.Id });
        var pp = new OperationPlan("quarantine", "purge", h.Store.Scope, [purge], h.Time.Now);
        var r = ex.Execute(pp, h.ConfirmAll(pp));
        Assert.Equal(ReasonCodes.AccessDenied, r.Outcomes.Single().ReasonCode);
        Assert.True(h.Fs.Exists(item.StoredPath));
        Assert.Single(h.Store.Items); // still listed: it can be restored or deleted later
        h.Store.Reload();
        Assert.Single(h.Store.Items);
    }
}
