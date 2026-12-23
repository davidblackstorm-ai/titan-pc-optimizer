using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.History;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Presentation.Demo;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;
using VoltMachyne.Titan.Presentation.ViewModels;
using Xunit;

namespace VoltMachyne.Titan.Presentation.Tests;

public sealed class Review65Tests
{
    [Fact]
    public Task A_file_left_behind_says_why_on_the_files_page() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        fs.AddFile(@"C:\Users\Demo\Documents\a.pdf", 1000);
        fs.AddFile(@"C:\Users\Demo\Documents\b.pdf", 1000, locked: true);
        var files = (FilesViewModel)new ShellViewModel(s).Pages["files"];
        files.Folder = @"C:\Users\Demo";
        await files.AnalyzeAsync();
        await files.QuarantineItemAsync(new[] { @"C:\Users\Demo\Documents\a.pdf", @"C:\Users\Demo\Documents\b.pdf" });
        Assert.Contains(Loc.T("reason.fs.in-use"), files.Status, StringComparison.Ordinal);
    });

    [Fact]
    public Task A_rename_stays_undoable_after_a_big_cleanup_came_after_it() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var s = DemoServices.Create(new ScriptedDialogService { Answer = true }, null, AppMode.Advanced);
        s.Audit.Write("rename", "operation.start", "approved", "r1", detail: "Batch rename");
        for (var i = 0; i < 3; i++)
        {
            s.Audit.Write("rename", "action.RenameFile", "Succeeded:ok", "r1", $@"C:\Users\Demo\r\{i}-new.txt", $@"C:\Users\Demo\r\{i}.txt");
        }

        s.Audit.Write("cleaning", "operation.start", "approved", "c1", detail: "Cleanup");
        for (var i = 0; i < 6043; i++)
        {
            s.Audit.Write("cleaning", "action.QuarantineFile", "Succeeded:ok", "c1", $@"C:\Users\Demo\AppData\Local\Temp\{i}.tmp", "q" + i);
        }

        var h = (HistoryViewModel)new ShellViewModel(s).Pages["history"];
        await h.RefreshAsync();
        var rename = Assert.Single(h.Rows, r => r.Entry.OperationId == "r1");
        Assert.True(rename.CanUndo);
        Assert.Equal(6043, Assert.Single(h.Rows, r => r.Entry.OperationId == "c1").Entry.SucceededCount);
    });

    [Fact]
    public void A_rename_whose_full_list_was_not_read_is_never_half_undone()
    {
        Loc.Instance.Language = "en";
        var e = new HistoryEntry("r", "rename", DateTimeOffset.UtcNow, "Batch rename", [new HistoryAction("RenameFile", @"C:\a.txt", true, @"C:\b.txt")], false) { Complete = false };
        var row = new HistoryRow(e);
        Assert.False(row.CanUndo);
        Assert.Equal(Loc.T("history.list-too-old"), row.UndoText);
    }
}
