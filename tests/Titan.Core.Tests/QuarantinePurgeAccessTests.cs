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

    [Fact]
    public void A_plugin_with_one_copy_that_cannot_be_opened_is_not_deleted_in_part()
    {
        var h = new ExecutorHarness();
        var a = ExecutorHarness.Temp + @"\Synth.vst3.a.tmp";
        var b = ExecutorHarness.Temp + @"\Synth.vst3.b.tmp";
        h.Fs.AddFile(a);
        h.Fs.AddFile(b);
        PlannedAction Q(string id, string path) => h.Quarantine(id, path) with { Parameters = new Dictionary<string, string> { ["source"] = VoltMachyne.Titan.Core.Plugins.PluginRemoval.QuarantineSource } };
        var plan = new OperationPlan("plugins", "t", h.TempScope, [Q("q0", a), Q("q1", b)], h.Time.Now);
        Assert.Equal(2, h.Executor.Execute(plan, h.ConfirmAll(plan)).Succeeded);
        var items = h.Store.Items.ToList();
        Assert.All(items, i => Assert.Equal(VoltMachyne.Titan.Core.Plugins.PluginRemoval.QuarantineSource, i.Source));
        var locked = items[1];
        var fs = new NoIdentity(h.Fs, locked.StoredPath);
        var ex = new OperationExecutor([new QuarantinePurgeHandler(fs, h.Store)], h.Gate, h.Audit, h.Time);
        var actions = items.Select((it, n) => new PlannedAction("p" + n, ActionKind.PurgeQuarantineItem, it.StoredPath, h.Fs.Probe(it.StoredPath)!.Identity, 1, RiskLevel.Medium, "purge", false, new Dictionary<string, string> { ["itemId"] = it.Id })).ToList();
        var pp = new OperationPlan("quarantine", "purge", h.Store.Scope, actions, h.Time.Now);
        var r = ex.Execute(pp, h.ConfirmAll(pp));
        Assert.Equal(0, r.Succeeded);
        Assert.All(items, i => Assert.True(h.Fs.Exists(i.StoredPath))); // the plugin stays whole in the quarantine
        Assert.Equal(2, h.Store.Items.Count);
    }

    [Fact]
    public void A_folder_replaced_by_a_file_is_reported_as_such()
    {
        var h = new ExecutorHarness();
        var path = ExecutorHarness.Temp + @"\sub\a.tmp";
        h.Fs.AddFile(path);
        var plan = new OperationPlan("cleaner", "t", h.TempScope, [h.Quarantine("q0", path)], h.Time.Now);
        Assert.Equal(1, h.Executor.Execute(plan, h.ConfirmAll(plan)).Succeeded);
        h.Fs.AddFile(ExecutorHarness.Temp + @"\sub", 5); // a file now has the folder's name
        Assert.Equal(ReasonCodes.NotAFolder, h.Fs.EnsureDirectory(ExecutorHarness.Temp + @"\sub", h.TempScope).ReasonCode);
        Assert.Single(h.Store.Items);
    }
}
