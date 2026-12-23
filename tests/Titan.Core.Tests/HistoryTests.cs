using VoltMachyne.Titan.Core.Audit;
using VoltMachyne.Titan.Core.History;
using Xunit;

namespace VoltMachyne.Titan.Core.Tests;

public sealed class HistoryTests
{
    private static AuditEntry E(int min, string module, string evt, string? op, string outcome, string? target = null, string? detail = null) =>
        new(new DateTimeOffset(2026, 12, 22, 10, min, 0, TimeSpan.Zero), module, evt, op, target, outcome, detail, "-", "-");

    [Fact]
    public void An_operation_whose_start_was_not_read_is_marked_incomplete()
    {
        var log = new[]
        {
            E(3, "rename", "action.RenameFile", "d", "Succeeded:ok", @"C:\Users\D\r\1.txt", @"C:\Users\D\r\0.txt"),
            E(4, "rename", "operation.start", "e", "approved", detail: "Batch rename"),
            E(4, "rename", "action.RenameFile", "e", "Succeeded:ok", @"C:\Users\D\s\1.txt", @"C:\Users\D\s\0.txt"),
        };

        var h = HistoryService.Build(log);
        Assert.False(h.Single(x => x.OperationId == "d").Complete);
        Assert.True(h.Single(x => x.OperationId == "e").Complete);
    }

    [Fact]
    public void Operations_are_read_back_newest_first_with_what_can_be_undone()
    {
        var log = new[]
        {
            E(0, "items", "operation.start", "a", "approved", detail: "Item actions; approved=2"),
            E(0, "items", "action.QuarantineFile", "a", "Succeeded:ok", @"C:\Users\D\a.txt", "q1"),
            E(0, "items", "action.QuarantineFile", "a", "Skipped:policy.protected", @"C:\Users\D\b.txt"),
            E(1, "startup", "operation.start", "b", "approved", detail: "startup"),
            E(1, "startup", "action.SetStartupItemEnabled", "b", "Succeeded:ok", "u|Chat", "true"),
            E(2, "quarantine", "operation.start", "c", "approved", detail: "purge"),
            E(2, "quarantine", "action.PurgeQuarantineItem", "c", "Succeeded:ok", @"C:\Q\x"),
            E(3, "rename", "operation.start", "d", "approved", detail: "Batch rename"),
            E(3, "rename", "action.RenameFile", "d", "Failed:dest-exists", @"C:\Users\D\r\1.txt"),
            E(3, "rename", "action.rollback", "d", "ok", @"C:\Users\D\r\0.txt"),
            E(4, "sentinel", "operation.interrupted", null, "handled"),
            E(5, "history", HistoryService.UndoneEvent, null, "ok", "b"),
        };

        var h = HistoryService.Build(log);

        Assert.Equal(["d", "c", "b", "a"], h.Select(x => x.OperationId));
        var a = h.Single(x => x.OperationId == "a");
        Assert.Equal(UndoKind.RestoreFromQuarantine, a.Undo);
        Assert.Equal(1, a.SucceededCount);
        Assert.Equal("Item actions", a.Title);
        Assert.Equal(UndoKind.None, h.Single(x => x.OperationId == "b").Undo); // already undone
        Assert.True(h.Single(x => x.OperationId == "b").Undone);
        Assert.Equal(UndoKind.None, h.Single(x => x.OperationId == "c").Undo); // permanent deletion
        Assert.Equal(UndoKind.None, h.Single(x => x.OperationId == "d").Undo); // rolled back: nothing changed
    }

    [Fact]
    public void A_rename_whose_rollback_did_not_finish_stays_undoable_for_the_files_still_renamed()
    {
        var e = HistoryService.Build([
            E(0, "rename", "operation.start", "r", "approved", detail: "Batch rename"),
            E(0, "rename", "action.RenameFile", "r", "Succeeded:ok", @"C:\Users\D\a.jpg", @"C:\Users\D\2026_a.jpg"),
            E(0, "rename", "action.RenameFile", "r", "Succeeded:ok", @"C:\Users\D\b.jpg", @"C:\Users\D\2026_b.jpg"),
            E(0, "rename", "action.RenameFile", "r", "Succeeded:ok", @"C:\Users\D\c.jpg", @"C:\Users\D\2026_c.jpg"),
            E(0, "rename", "action.RenameFile", "r", "Failed:fs.in-use", @"C:\Users\D\d.jpg"),
            E(1, "rename", "action.rollback", "r", "ok", @"C:\Users\D\a.jpg"),
            E(1, "rename", "action.rollback", "r", "failed", @"C:\Users\D\b.jpg"),
            // c.jpg: TITAN was closed before its rollback ran
        ]).Single();
        var e2 = e;
        Assert.Equal(UndoKind.RenameBack, e2.Undo);
        Assert.Equal(2, e.SucceededCount); // b and c still have the new name
        Assert.DoesNotContain(e.Actions, x => x.Succeeded && x.Target.EndsWith(@"\a.jpg", StringComparison.Ordinal));
    }

    [Fact]
    public void Keep_both_never_reuses_a_taken_name()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\U\foto.jpg", @"C:\U\foto (ripristinato).jpg" };
        Assert.Equal(@"C:\U\foto (ripristinato 2).jpg", HistoryService.KeepBothName(@"C:\U\foto.jpg", taken.Contains));
        Assert.Equal(@"C:\U\note (ripristinato)", HistoryService.KeepBothName(@"C:\U\note", _ => false));
        var longName = HistoryService.KeepBothName(@"C:\U\" + new string('n', 250) + ".txt", _ => false);
        var file = longName[(longName.LastIndexOf('\\') + 1)..];
        Assert.True(file.Length <= 255);
        Assert.EndsWith(" (ripristinato).txt", file, StringComparison.Ordinal);
    }

    [Fact]
    public void Startup_undo_puts_back_the_recorded_state_only()
    {
        var e = HistoryService.Build([
            E(0, "startup", "operation.start", "s", "approved"),
            E(0, "startup", "action.SetStartupItemEnabled", "s", "Succeeded:ok", "u|Chat", "true"),
            E(0, "startup", "action.SetStartupItemEnabled", "s", "Succeeded:ok", "u|Odd", "maybe"),
        ]).Single();
        var plan = HistoryService.PlanStartupBack(e, @"C:\Users\D", DateTimeOffset.UnixEpoch);
        var a = Assert.Single(plan.Actions);
        Assert.Equal("u|Chat", a.Target);
        Assert.Equal("true", a.Param("enabled"));
    }
}
