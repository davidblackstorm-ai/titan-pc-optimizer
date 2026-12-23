using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.Tests;

public class FileHandlerTests
{
    private readonly ExecutorHarness _h = new();

    private ActionOutcome RunSingle(string path, Action? betweenPlanAndExecute = null, OperationScope? scope = null)
    {
        var action = _h.Quarantine("a1", path);
        var plan = new OperationPlan("cleaner", "t", scope ?? _h.TempScope, [action], _h.Time.Now);
        var c = _h.ConfirmAll(plan);
        betweenPlanAndExecute?.Invoke();
        var r = _h.Executor.Execute(plan, c);
        Assert.True(r.Executed);
        return r.Outcomes.Single();
    }

    [Fact]
    public void Quarantine_moves_file_and_restore_puts_it_back()
    {
        var path = ExecutorHarness.Temp + @"\sub\old.tmp";
        _h.Fs.AddFile(path, 500);
        var o = RunSingle(path);
        Assert.Equal(ActionStatus.Succeeded, o.Status);
        Assert.False(_h.Fs.Exists(path));
        var item = Assert.Single(_h.Store.Items);
        Assert.Equal(path, item.OriginalPath);
        Assert.True(_h.Fs.Exists(item.StoredPath));
        _h.AssertNoMutationOutside(ExecutorHarness.Sandbox);

        var restore = new PlannedAction("r1", ActionKind.RestoreQuarantineItem, path, null, item.Size, RiskLevel.Safe, "restore", true, new Dictionary<string, string> { ["itemId"] = item.Id });
        var plan = new OperationPlan("quarantine", "restore", _h.Store.Scope, [restore], _h.Time.Now);
        var r = _h.Executor.Execute(plan, _h.ConfirmAll(plan));
        Assert.Equal(1, r.Succeeded);
        Assert.True(_h.Fs.Exists(path));
        Assert.Empty(_h.Store.Items);
    }

    [Fact]
    public void Restore_never_overwrites_an_existing_file()
    {
        var path = ExecutorHarness.Temp + @"\x.tmp";
        _h.Fs.AddFile(path);
        RunSingle(path);
        _h.Fs.AddFile(path, 7);
        var item = _h.Store.Items.Single();
        var restore = new PlannedAction("r1", ActionKind.RestoreQuarantineItem, path, null, 0, RiskLevel.Safe, "restore", true, new Dictionary<string, string> { ["itemId"] = item.Id });
        var plan = new OperationPlan("quarantine", "restore", _h.Store.Scope, [restore], _h.Time.Now);
        var r = _h.Executor.Execute(plan, _h.ConfirmAll(plan));
        Assert.Equal(ReasonCodes.DestinationExists, r.Outcomes.Single().ReasonCode);
        Assert.Equal(7, _h.Fs.Probe(path)!.Size);
    }

    [Fact]
    public void Purge_deletes_only_the_quarantined_copy()
    {
        var path = ExecutorHarness.Temp + @"\p.tmp";
        _h.Fs.AddFile(path);
        RunSingle(path);
        _h.Fs.Mutations.Clear();
        var item = _h.Store.Items.Single();
        var e = _h.Fs.Probe(item.StoredPath)!;
        var purge = new PlannedAction("p1", ActionKind.PurgeQuarantineItem, item.StoredPath, e.Identity, e.Size, RiskLevel.Medium, "purge", false, new Dictionary<string, string> { ["itemId"] = item.Id });
        var plan = new OperationPlan("quarantine", "purge", _h.Store.Scope, [purge], _h.Time.Now);
        Assert.Equal(1, _h.Executor.Execute(plan, _h.ConfirmAll(plan)).Succeeded);
        Assert.False(_h.Fs.Exists(item.StoredPath));
        _h.AssertNoMutationOutside(ExecutorHarness.QRoot);
    }

    [Fact]
    public void Symlink_target_is_skipped()
    {
        var path = ExecutorHarness.Temp + @"\link.tmp";
        _h.Fs.AddFile(path, reparse: true);
        Assert.Equal(ReasonCodes.ReparsePoint, RunSingle(path).ReasonCode);
        Assert.True(_h.Fs.Exists(path));
        Assert.Empty(_h.Fs.Mutations);
    }

    [Fact]
    public void Junction_in_a_parent_folder_is_skipped()
    {
        var junction = ExecutorHarness.Temp + @"\junction";
        _h.Fs.AddDirectory(junction, reparse: true);
        var path = junction + @"\victim.txt";
        _h.Fs.AddFile(path);
        Assert.Equal(ReasonCodes.ReparsePoint, RunSingle(path).ReasonCode);
        Assert.Empty(_h.Fs.Mutations);
    }

    [Fact]
    public void Folder_swapped_for_junction_after_planning_is_detected()
    {
        var dir = ExecutorHarness.Temp + @"\dir";
        _h.Fs.AddDirectory(dir);
        var path = dir + @"\a.tmp";
        _h.Fs.AddFile(path);
        Assert.Equal(ReasonCodes.ReparsePoint, RunSingle(path, () => _h.Fs.SetReparse(dir, true)).ReasonCode);
        Assert.Empty(_h.Fs.Mutations);
    }

    [Fact]
    public void Hard_linked_file_is_skipped()
    {
        var path = ExecutorHarness.Temp + @"\hl.tmp";
        _h.Fs.AddFile(path, links: 2);
        Assert.Equal(ReasonCodes.HardLink, RunSingle(path).ReasonCode);
        Assert.Empty(_h.Fs.Mutations);
    }

    [Fact]
    public void File_replaced_between_plan_and_execution_is_skipped_TOCTOU()
    {
        var path = ExecutorHarness.Temp + @"\swap.tmp";
        _h.Fs.AddFile(path, 10);
        Assert.Equal(ReasonCodes.IdentityChanged, RunSingle(path, () => _h.Fs.ReplaceWithNewObject(path)).ReasonCode);
        Assert.True(_h.Fs.Exists(path));
        Assert.Empty(_h.Fs.Mutations);
    }

    [Fact]
    public void File_modified_between_plan_and_execution_is_skipped()
    {
        var path = ExecutorHarness.Temp + @"\grow.tmp";
        _h.Fs.AddFile(path, 10);
        Assert.Equal(ReasonCodes.IdentityChanged, RunSingle(path, () => _h.Fs.Touch(path, 11)).ReasonCode);
    }

    [Fact]
    public void Locked_file_is_skipped_not_forced()
    {
        var path = ExecutorHarness.Temp + @"\locked.tmp";
        _h.Fs.AddFile(path, locked: true);
        Assert.Equal(ReasonCodes.InUse, RunSingle(path).ReasonCode);
        Assert.True(_h.Fs.Exists(path));
        Assert.Empty(_h.Store.Items);
    }

    [Fact]
    public void Cloud_placeholder_is_skipped()
    {
        var path = ExecutorHarness.Temp + @"\cloud.tmp";
        _h.Fs.AddFile(path, placeholder: true);
        Assert.Equal(ReasonCodes.CloudPlaceholder, RunSingle(path).ReasonCode);
    }

    [Fact]
    public void Different_volume_is_skipped()
    {
        var path = @"D:\Data\Temp\x.tmp";
        _h.Fs.AddFile(path);
        var scope = new OperationScope("d", [@"D:\Data\Temp"]);
        Assert.Equal(ReasonCodes.DifferentVolume, RunSingle(path, scope: scope).ReasonCode);
        Assert.True(_h.Fs.Exists(path));
    }

    [Fact]
    public void Forged_plan_targeting_system32_is_refused_by_the_handler()
    {
        var path = @"C:\Windows\System32\config\SAM";
        _h.Fs.AddFile(path);
        var scope = new OperationScope("forged", [@"C:\Windows\System32"]);
        Assert.Equal(ReasonCodes.ProtectedLocation, RunSingle(path, scope: scope).ReasonCode);
        Assert.True(_h.Fs.Exists(path));
        Assert.Empty(_h.Fs.Mutations);
    }

    [Fact]
    public void Forged_plan_targeting_outside_scope_is_refused()
    {
        var path = @"C:\Users\mario\Documents\tesi.docx";
        _h.Fs.AddFile(path);
        Assert.Equal(ReasonCodes.OutsideAllowedScope, RunSingle(path).ReasonCode);
        Assert.True(_h.Fs.Exists(path));
    }

    [Fact]
    public void Missing_identity_is_refused()
    {
        var path = ExecutorHarness.Temp + @"\noid.tmp";
        _h.Fs.AddFile(path);
        var a = new PlannedAction("a1", ActionKind.QuarantineFile, path, null, 1, RiskLevel.Low, "t", true);
        var plan = _h.Plan(a);
        Assert.Equal(ReasonCodes.IdentityChanged, _h.Executor.Execute(plan, _h.ConfirmAll(plan)).Outcomes.Single().ReasonCode);
    }

    [Fact]
    public void Transactional_rename_rolls_back_on_failure()
    {
        var dir = @"C:\Users\mario\Pictures\Vacanze";
        _h.Fs.AddDirectory(dir);
        _h.Fs.AddFile(dir + @"\a.jpg");
        _h.Fs.AddFile(dir + @"\b.jpg");
        _h.Fs.AddFile(dir + @"\c.jpg");
        _h.Fs.AddFile(dir + @"\taken.jpg");
        PlannedAction Ren(string id, string from, string to)
        {
            var e = _h.Fs.Probe(dir + "\\" + from)!;
            return new PlannedAction(id, ActionKind.RenameFile, e.Path, e.Identity, 0, RiskLevel.Low, "rename", true, new Dictionary<string, string> { ["newPath"] = dir + "\\" + to });
        }

        var plan = new OperationPlan("rename", "rename", new OperationScope("rename", [dir]), [Ren("1", "a.jpg", "001.jpg"), Ren("2", "b.jpg", "002.jpg"), Ren("3", "c.jpg", "taken.jpg")], _h.Time.Now) { Transactional = true };
        var r = _h.Executor.Execute(plan, _h.ConfirmAll(plan));
        Assert.True(_h.Fs.Exists(dir + @"\a.jpg"));
        Assert.True(_h.Fs.Exists(dir + @"\b.jpg"));
        Assert.True(_h.Fs.Exists(dir + @"\c.jpg"));
        Assert.False(_h.Fs.Exists(dir + @"\001.jpg"));
        Assert.Equal(2, r.Outcomes.Count(o => o.Status == ActionStatus.RolledBack));
        Assert.Equal(0, r.BytesAffected);
    }

    [Fact]
    public void Rename_cannot_move_a_file_to_another_folder()
    {
        var dir = @"C:\Users\mario\Pictures";
        _h.Fs.AddFile(dir + @"\a.jpg");
        var e = _h.Fs.Probe(dir + @"\a.jpg")!;
        var a = new PlannedAction("1", ActionKind.RenameFile, e.Path, e.Identity, 0, RiskLevel.Low, "rename", true, new Dictionary<string, string> { ["newPath"] = dir + @"\sub\a.jpg" });
        var plan = new OperationPlan("rename", "rename", new OperationScope("rename", [dir]), [a], _h.Time.Now);
        Assert.Equal(ReasonCodes.Traversal, _h.Executor.Execute(plan, _h.ConfirmAll(plan)).Outcomes.Single().ReasonCode);
    }

    [Fact]
    public void Recycle_of_duplicate_requires_kept_copy()
    {
        var keep = @"C:\Users\mario\Music\a.mp3";
        var dup = @"C:\Users\mario\Music\copy\a.mp3";
        _h.Fs.AddFile(keep, 50);
        _h.Fs.AddFile(dup, 50);
        var e = _h.Fs.Probe(dup)!;
        var a = new PlannedAction("1", ActionKind.RecycleFile, dup, e.Identity, 50, RiskLevel.Medium, "dup", true, new Dictionary<string, string> { ["keepPath"] = keep });
        var plan = new OperationPlan("duplicates", "d", new OperationScope("music", [@"C:\Users\mario\Music"]), [a], _h.Time.Now);
        var c = _h.ConfirmAll(plan);
        _h.Fs.DeleteVerified(keep, _h.Fs.Probe(keep)!.Identity!.Value, new OperationScope("x", [@"C:\Users\mario\Music"]));
        Assert.Equal("duplicates.kept-copy-missing", _h.Executor.Execute(plan, c).Outcomes.Single().ReasonCode);
        Assert.True(_h.Fs.Exists(dup));
    }
}
