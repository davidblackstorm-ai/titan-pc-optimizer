using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Presentation.Demo;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;
using VoltMachyne.Titan.Presentation.ViewModels;
using Xunit;

namespace VoltMachyne.Titan.Presentation.Tests;

public sealed class Review61Tests
{
    [Fact]
    public Task A_file_comes_back_even_after_its_folder_was_protected() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var shell = new ShellViewModel(s);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var files = (FilesViewModel)shell.Pages["files"];
        files.Folder = @"C:\Users\Demo";
        await files.AnalyzeAsync();
        await files.QuarantineItemAsync(@"C:\Users\Demo\Documents\Lavoro\report.pdf");
        Assert.Single(s.Quarantine.Items);
        files.ExcludeItem(@"C:\Users\Demo\Documents\Lavoro");
        await shell.Cleaner.RefreshQuarantineAsync();
        await shell.Cleaner.RestoreAll();
        Assert.True(fs.Exists(@"C:\Users\Demo\Documents\Lavoro\report.pdf"));
        Assert.Empty(s.Quarantine.Items);
    });

    [Fact]
    public Task Home_does_not_say_to_free_what_was_just_cleaned() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var shell = new ShellViewModel(s);
        var c = shell.Cleaner;
        await c.ScanAsync();
        var found = s.Settings.Current.LastCheckBytes;
        Assert.True(found > 0);
        c.Review();
        await c.Execute();
        Assert.True(s.Settings.Current.LastCheckBytes < found);
    });

    [Fact]
    public Task A_startup_confirmation_names_the_program_and_never_promises_the_quarantine() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var p = new PerformanceViewModel(s);
        await p.RefreshAsync();
        await p.ToggleAsync(p.Startup.First(r => r.Item.Name == "Chat App"));
        var text = d.Summaries.Last();
        Assert.Contains("Chat App", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Loc.T("op.reversible"), text, StringComparison.Ordinal);
        Assert.DoesNotContain("0 B", text, StringComparison.Ordinal);
        Assert.Contains(Loc.T("op.reversible-startup"), text, StringComparison.Ordinal);
    });

    [Fact]
    public Task A_cleanup_that_deletes_for_good_says_so_in_its_first_confirmation() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var c = new ShellViewModel(s).Cleaner;
        await c.ScanAsync();
        c.Review();
        c.DeletePermanently = true;
        var before = d.Summaries.Count;
        await c.Execute();
        var first = d.Summaries[before];
        Assert.Contains(Loc.T("cleaner.permanent-note"), first, StringComparison.Ordinal);
        Assert.DoesNotContain(Loc.T("op.reversible"), first, StringComparison.Ordinal);
    });

    [Fact]
    public Task The_disk_map_says_it_is_behind_after_files_were_moved() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var files = (FilesViewModel)new ShellViewModel(s).Pages["files"];
        files.Folder = @"C:\Users\Demo";
        await files.AnalyzeAsync();
        Assert.DoesNotContain("still count", files.ReportText, StringComparison.Ordinal);
        await files.QuarantineItemAsync(files.Largest[0].Path);
        Assert.Contains(Loc.F("files.report-stale", 1), files.ReportText, StringComparison.Ordinal);
        await files.AnalyzeAsync();
        Assert.DoesNotContain("still count", files.ReportText, StringComparison.Ordinal);
    });

    [Fact]
    public Task Numbering_starts_again_after_an_undo_from_history() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var shell = new ShellViewModel(s);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var dir = s.Locations.CurrentUserProfile + @"\Pictures\Dieci";
        for (var i = 0; i < 10; i++)
        {
            fs.AddFile(dir + $@"\f{i:D2}.jpg", 1);
        }

        var u = (UtilitiesViewModel)shell.Pages["utilities"];
        u.RenameFolder = dir;
        u.RenameNumbering = true;
        await u.PreviewRename();
        await u.ApplyRename();
        Assert.True(fs.Exists(dir + @"\f00_001.jpg"));
        var h = (HistoryViewModel)shell.Pages["history"];
        await h.RefreshAsync();
        await h.UndoAsync(h.Rows.First(r => r.CanUndo));
        Assert.True(fs.Exists(dir + @"\f00.jpg"));
        await u.PreviewRename();
        await u.ApplyRename();
        Assert.True(fs.Exists(dir + @"\f00_001.jpg"));
        Assert.True(fs.Exists(dir + @"\f09_010.jpg"));
    });
}
