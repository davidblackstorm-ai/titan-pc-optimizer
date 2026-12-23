using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.Items;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Presentation.Demo;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;
using VoltMachyne.Titan.Presentation.ViewModels;

namespace VoltMachyne.Titan.Presentation.Tests;

/// <summary>Row menu on «File e dischi»: analyse → right click → quarantine (after confirmation) → restore.</summary>
public sealed class ItemActionsViewModelTests
{
    private static FilesViewModel Files(ShellViewModel shell) => (FilesViewModel)shell.Pages["files"];

    [Fact]
    public Task A_large_file_found_by_the_analysis_can_be_quarantined_from_its_row_and_restored() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Simple);
        var shell = new ShellViewModel(s);
        var fs = (InMemoryFileSystem)s.FileSystem;
        await Files(shell).AnalyzeAsync();
        Assert.NotEmpty(Files(shell).Largest);
        var row = Files(shell).Largest.First(f => Files(shell).ItemCapabilitiesFor(f).CanQuarantine);

        await Files(shell).QuarantineItemCommand.ExecuteAsync(row);

        Assert.Contains(d.Log, l => l.Contains(Loc.T("items.confirm-quarantine"), StringComparison.Ordinal));
        Assert.False(fs.Exists(row.Path));
        Assert.DoesNotContain(row, Files(shell).Largest);
        Assert.Contains(s.Quarantine.Items, i => i.OriginalPath == row.Path);

        await shell.Cleaner.ActivateAsync(); // opening Pulizia › Quarantena shows it
        Assert.Contains(shell.Cleaner.QuarantineItems, i => i.OriginalPath == row.Path);
        await shell.Cleaner.RestoreAll();
        Assert.True(fs.Exists(row.Path));
    });

    [Fact]
    public Task Declining_the_confirmation_changes_nothing() => UiThread.RunAsync(async () =>
    {
        var d = new ScriptedDialogService { Answer = false };
        var s = DemoServices.Create(d, null, AppMode.Simple);
        var shell = new ShellViewModel(s);
        var fs = (InMemoryFileSystem)s.FileSystem;
        await Files(shell).AnalyzeAsync();
        var rows = Files(shell).Largest.Take(3).ToList();
        var before = fs.Mutations.Count;

        await Files(shell).QuarantineItemCommand.ExecuteAsync(rows); // multi-selection

        Assert.Equal(before, fs.Mutations.Count);
        Assert.Empty(s.Quarantine.Items);
        Assert.All(rows, r => Assert.True(fs.Exists(r.Path)));
    });

    [Fact]
    public Task Never_touch_again_protects_the_file_at_once_and_open_never_runs_programs() => UiThread.RunAsync(async () =>
    {
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Simple);
        var shell = new ShellViewModel(s);
        await Files(shell).AnalyzeAsync();
        var row = Files(shell).Largest.First(f => Files(shell).ItemCapabilitiesFor(f).CanQuarantine);

        Files(shell).ExcludeItemCommand.Execute(row);
        Assert.Contains(s.Settings.Current.PathExclusions, e => e.EndsWith(row.Path, StringComparison.OrdinalIgnoreCase));
        Assert.False(Files(shell).ItemCapabilitiesFor(row).CanQuarantine);
        await Files(shell).QuarantineItemCommand.ExecuteAsync(row);
        Assert.Empty(s.Quarantine.Items);

        var shellLauncher = (RecordingShellLauncher)s.Shell;
        await Files(shell).OpenItemCommand.ExecuteAsync(@"C:\Users\Demo\Downloads\setup.exe");
        Assert.DoesNotContain(shellLauncher.Calls, c => c.Verb == "open");
        Assert.Equal(Format.Reason("policy.runnable-file"), Files(shell).Status);
        await Files(shell).RevealItemCommand.ExecuteAsync(row);
        Assert.Contains(shellLauncher.Calls, c => c.Verb == "reveal" && c.Path == row.Path);

        var settings = (SettingsViewModel)shell.Pages["settings"];
        var rule = Assert.Single(settings.ExclusionRules);
        Assert.Equal(row.Path, rule.Text);
        settings.RemoveExclusionCommand.Execute(rule);
        Assert.Empty(settings.ExclusionRules);
        Assert.Empty(s.Settings.Current.PathExclusions);
        Assert.True(Files(shell).ItemCapabilitiesFor(row).CanQuarantine);

        await Files(shell).ItemDetailsCommand.ExecuteAsync(row);
        Assert.Contains(d.Log, l => l.Contains(row.Path, StringComparison.Ordinal));
    });

    [Fact]
    public Task The_largest_files_can_be_filtered_and_the_count_says_how_many() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var s = DemoServices.Create(new ScriptedDialogService(), null, AppMode.Simple);
        var shell = new ShellViewModel(s);
        var files = Files(shell);
        await files.AnalyzeAsync();
        var all = files.Largest.Count;
        files.LargestFilter = "LOOP.WAV";
        Assert.All(files.Largest, f => Assert.Contains("loop.wav", f.Path, StringComparison.OrdinalIgnoreCase));
        Assert.InRange(files.Largest.Count, 1, all - 1);
        Assert.Equal(Loc.F("files.filter-count", files.Largest.Count, all), files.LargestCountText);
        files.LargestFilter = string.Empty;
        Assert.Equal(all, files.Largest.Count);
        Assert.Empty(files.LargestCountText);
    });

    [Fact]
    public Task A_duplicate_copy_can_be_quarantined_from_its_row_but_never_the_last_copy() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Simple);
        var shell = new ShellViewModel(s);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var dir = s.Locations.CurrentUserProfile + @"\Documents\DupTest";
        var content = Enumerable.Range(0, 4096).Select(i => (byte)(i % 251)).ToArray();
        foreach (var n in new[] { "a.wav", "b.wav" })
        {
            fs.AddFile(dir + "\\" + n, content.Length);
            fs.SetContent(dir + "\\" + n, content);
        }

        var files = Files(shell);
        files.Folder = dir;
        files.MinSizeKb = 1;
        await files.FindDuplicatesAsync();
        var group = Assert.Single(files.Groups);
        Assert.Equal(2, group.Copies.Count);
        Assert.Single(group.Copies, c => c.IsKeep);

        // Both copies at once: refused before any question, nothing moved.
        await files.QuarantineItemCommand.ExecuteAsync(group.Copies.ToList());
        Assert.Equal(Loc.T("files.last-copy"), files.Status);
        Assert.Empty(s.Quarantine.Items);

        // One copy: moved; the group has only one left, so it leaves the list.
        var other = group.Copies.First(c => !c.IsKeep);
        await files.QuarantineItemCommand.ExecuteAsync(other);
        Assert.False(fs.Exists(other.Path));
        Assert.Empty(files.Groups);
        Assert.True(fs.Exists(group.Keep));
    });

    [Fact]
    public Task After_zooming_the_disk_map_the_selected_duplicates_still_go_to_the_recycle_bin() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Simple);
        var shell = new ShellViewModel(s);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var dir = s.Locations.CurrentUserProfile + @"\Documents\DupZoom";
        var content = Enumerable.Range(0, 4096).Select(i => (byte)(i % 251)).ToArray();
        foreach (var n in new[] { @"A\a.wav", @"B\b.wav" })
        {
            fs.AddFile(dir + "\\" + n, content.Length);
            fs.SetContent(dir + "\\" + n, content);
        }

        var files = Files(shell);
        files.Folder = dir;
        files.MinSizeKb = 1;
        await files.AnalyzeAsync();
        await files.FindDuplicatesAsync();
        var group = Assert.Single(files.Groups);
        await files.ZoomIntoCommand.ExecuteAsync(new VoltMachyne.Titan.Core.Duplicates.FolderSize(dir + @"\A", content.Length, 1));
        Assert.Equal(dir + @"\A", files.Folder);
        group.IsSelected = true;
        var copy = group.Group.Files.Single(f => !f.Path.Equals(group.Keep, StringComparison.OrdinalIgnoreCase)).Path;
        var keep = group.Keep;
        await files.RecycleSelected();
        Assert.False(fs.Exists(copy), files.Status);
        Assert.True(fs.Exists(keep));
    });

    [Fact]
    public Task Audio_inside_a_reaper_project_folder_is_never_moved_from_the_largest_files_list() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var shell = new ShellViewModel(s);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var dir = s.Locations.CurrentUserProfile + @"\Documents\MySong";
        fs.AddFile(dir + @"\MySong.rpp", 2_000);
        fs.AddFile(dir + @"\Audio\guitar.wav", 80_000_000);
        var files = Files(shell);
        files.Folder = dir;
        files.MinSizeKb = 1;
        await files.AnalyzeAsync();
        var row = files.Largest.FirstOrDefault(f => f.Path.EndsWith("guitar.wav", StringComparison.OrdinalIgnoreCase));
        if (row is not null)
        {
            await files.QuarantineItemCommand.ExecuteAsync(row);
        }

        Assert.True(fs.Exists(dir + @"\Audio\guitar.wav")); // the project keeps its audio
        Assert.Empty(s.Quarantine.Items);
    });

    [Fact]
    public Task Undo_never_switches_on_a_startup_entry_titan_did_not_switch_off() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var shell = new ShellViewModel(s);
        var perf = (PerformanceViewModel)shell.Pages["performance"];
        await perf.ActivateAsync();
        var row = perf.Startup.First(r => r.Item.Name == "Chat App" && r.Item.Enabled);
        s.Startup.SetEnabled(row.Item.Id, false); // switched off elsewhere (Task Manager) after the list was read
        await perf.ToggleAsync(row);              // the stale row still says «on»: TITAN is asked to switch it off
        var history = (HistoryViewModel)shell.Pages["history"];
        await history.ActivateAsync();
        Assert.DoesNotContain(history.Rows, r => r.CanUndo && r.Entry.Module == "startup");
        Assert.False(s.Startup.List().First(i => i.Id == row.Item.Id).Enabled);
    });

    [Fact]
    public Task An_undo_where_an_entry_was_already_switched_back_elsewhere_is_marked_done() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var shell = new ShellViewModel(s);
        var perf = (PerformanceViewModel)shell.Pages["performance"];
        await perf.ActivateAsync();
        var row = perf.Startup.First(r => r.Item.Name == "Chat App" && r.Item.Enabled);
        await perf.ToggleAsync(row);                // TITAN switches it off
        s.Startup.SetEnabled(row.Item.Id, true);    // switched back on in Task Manager
        var history = (HistoryViewModel)shell.Pages["history"];
        await history.ActivateAsync();
        var h = history.Rows.First(r => r.CanUndo && r.Entry.Module == "startup");
        await history.UndoCommand.ExecuteAsync(h);
        await history.ActivateAsync();
        Assert.DoesNotContain(history.Rows, r => r.CanUndo && r.Entry.Module == "startup");
    });

    [Fact]
    public Task A_copy_that_went_to_the_recycle_bin_leaves_its_group_even_if_another_could_not() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Simple);
        var shell = new ShellViewModel(s);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var dir = s.Locations.CurrentUserProfile + @"\Documents\Dup3";
        var content = Enumerable.Range(0, 4096).Select(i => (byte)(i % 251)).ToArray();
        foreach (var n in new[] { "a.wav", "b.wav", "c.wav" })
        {
            fs.AddFile(dir + "\\" + n, content.Length);
            fs.SetContent(dir + "\\" + n, content);
        }

        var files = Files(shell);
        files.Folder = dir;
        files.MinSizeKb = 1;
        await files.AnalyzeAsync();
        await files.FindDuplicatesAsync();
        var group = Assert.Single(files.Groups);
        var others = group.Group.Files.Select(f => f.Path).Where(p => !p.Equals(group.Keep, StringComparison.OrdinalIgnoreCase)).ToList();
        fs.SetLocked(others[1], true); // this copy cannot go now
        group.IsSelected = true;
        await files.RecycleSelected();

        Assert.False(fs.Exists(others[0]));
        var left = Assert.Single(files.Groups);
        Assert.DoesNotContain(left.Group.Files, f => f.Path.Equals(others[0], StringComparison.OrdinalIgnoreCase)); // never listed as still there
        Assert.Equal(2, left.Group.Files.Count);
    });

    [Fact]
    public Task Startup_rows_reveal_the_program_and_explain_themselves_without_changing_anything() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Simple);
        var shell = new ShellViewModel(s);
        var perf = (PerformanceViewModel)shell.Pages["performance"];
        await perf.RefreshAsync();
        var row = perf.Startup.First(r => r.Item.Name == "Chat App");
        Assert.Equal(@"C:\Users\Demo\AppData\Local\Chat\chat.exe", row.ItemPath);

        await perf.RevealItemCommand.ExecuteAsync(row);
        Assert.Contains(((RecordingShellLauncher)s.Shell).Calls, c => c.Verb == "reveal" && c.Path == row.ItemPath);
        await perf.OpenItemCommand.ExecuteAsync(row); // a program is never started from the menu
        Assert.DoesNotContain(((RecordingShellLauncher)s.Shell).Calls, c => c.Verb == "open");

        perf.StartupDetailsCommand.Execute(row);
        Assert.Contains(d.Log, l => l.StartsWith("info:Chat App:", StringComparison.Ordinal) && l.Contains(Loc.T("startup.details-reversible"), StringComparison.Ordinal));
        Assert.True(row.Item.Enabled);
    });

    [Fact]
    public Task Plugin_row_details_select_that_plugin() => UiThread.RunAsync(async () =>
    {
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Simple);
        var shell = new ShellViewModel(s);
        var plugins = (PluginsViewModel)shell.Pages["plugins"];
        await plugins.AnalyzeCommand.ExecuteAsync(null);
        var row = plugins.Plugins.Last();
        plugins.ShowDetailsCommand.Execute(row);
        Assert.Same(row, plugins.Selected);
    });
}

/// <summary>«Cronologia»: an operation is listed, «Annulla» puts it back after a confirmation, and nothing is overwritten.</summary>
public sealed class HistoryViewModelTests
{
    private static async Task<(TitanServices S, ShellViewModel Shell, ScriptedDialogService D, LargeFileRow Row)> QuarantineOneAsync()
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Simple);
        var shell = new ShellViewModel(s);
        var files = (FilesViewModel)shell.Pages["files"];
        await files.AnalyzeAsync();
        var row = files.Largest.First(f => files.ItemCapabilitiesFor(f).CanQuarantine);
        await files.QuarantineItemCommand.ExecuteAsync(row);
        return (s, shell, d, new LargeFileRow(row.Path));
    }

    public sealed record LargeFileRow(string Path);

    [Fact]
    public Task A_quarantine_shows_in_the_history_and_undo_puts_the_file_back() => UiThread.RunAsync(async () =>
    {
        var (s, shell, _, row) = await QuarantineOneAsync();
        var fs = (InMemoryFileSystem)s.FileSystem;
        Assert.False(fs.Exists(row.Path));
        var history = (HistoryViewModel)shell.Pages["history"];
        await history.ActivateAsync();
        var entry = history.Rows.First();
        Assert.True(entry.CanUndo);

        await history.UndoCommand.ExecuteAsync(entry);

        Assert.True(fs.Exists(row.Path));
        Assert.DoesNotContain(s.Quarantine.Items, i => i.OriginalPath == row.Path);
        var again = history.Rows.Single(r => r.Entry.OperationId == entry.Entry.OperationId);
        Assert.False(again.CanUndo);
        Assert.Equal(Loc.T("history.undone"), again.UndoText);
    });

    [Fact]
    public Task A_partial_undo_is_never_called_done_and_a_second_undo_brings_back_the_rest() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, new InMemorySettingsStore(new AppSettings { Mode = AppMode.Advanced, Language = "it" }), AppMode.Advanced);
        var shell = new ShellViewModel(s);
        await shell.Cleaner.ScanAsync();
        shell.Cleaner.Review();
        await shell.Cleaner.Execute();
        var items = s.Quarantine.Items;
        Assert.True(items.Count >= 2);
        var fs = (InMemoryFileSystem)s.FileSystem;
        fs.SetLocked(items[0].StoredPath, true); // one file cannot come back now

        var history = (HistoryViewModel)shell.Pages["history"];
        await history.ActivateAsync();
        var entry = history.Rows.First(r => r.Entry.OperationId == items[0].OperationId);
        await history.UndoCommand.ExecuteAsync(entry);
        var after = history.Rows.Single(r => r.Entry.OperationId == entry.Entry.OperationId);
        Assert.True(after.CanUndo);                                   // never «Già annullato»
        Assert.NotEqual(Loc.T("history.undone"), after.UndoText);
        Assert.StartsWith(Loc.F("history.partly-undone", items.Count - 1, 1).Split(':')[0], history.Status, StringComparison.Ordinal);

        foreach (var it in s.Quarantine.Items)
        {
            fs.SetLocked(it.StoredPath, true);
        }

        await history.UndoCommand.ExecuteAsync(after);              // nothing can come back now
        Assert.False(string.IsNullOrEmpty(history.Status));          // said, never an empty line
        foreach (var it in s.Quarantine.Items)
        {
            fs.SetLocked(it.StoredPath, false);
        }

        await history.UndoCommand.ExecuteAsync(history.Rows.Single(r => r.Entry.OperationId == entry.Entry.OperationId));
        Assert.True(fs.Exists(items[0].OriginalPath));
        Assert.Equal(Loc.T("history.undone"), history.Rows.Single(r => r.Entry.OperationId == entry.Entry.OperationId).UndoText);
    });

    [Fact]
    public Task Undo_never_overwrites_a_file_that_took_the_name_back() => UiThread.RunAsync(async () =>
    {
        var (s, shell, d, row) = await QuarantineOneAsync();
        var fs = (InMemoryFileSystem)s.FileSystem;
        fs.AddFile(row.Path, 7); // the user saved a new file with the same name
        var history = (HistoryViewModel)shell.Pages["history"];
        await history.ActivateAsync();

        await history.UndoCommand.ExecuteAsync(history.Rows.First());

        Assert.Equal(7, fs.Probe(row.Path)!.Size); // the new file is untouched
        var kept = VoltMachyne.Titan.Core.History.HistoryService.KeepBothName(row.Path, _ => false, Loc.T("history.restored-suffix"));
        Assert.True(fs.Exists(kept));
        Assert.Contains(d.Summaries, l => l.Contains("(" + Loc.T("history.restored-suffix") + ")", StringComparison.Ordinal));
    });

    [Fact]
    public Task Declining_the_undo_changes_nothing() => UiThread.RunAsync(async () =>
    {
        var (s, shell, d, row) = await QuarantineOneAsync();
        d.Answer = false;
        var history = (HistoryViewModel)shell.Pages["history"];
        await history.ActivateAsync();
        await history.UndoCommand.ExecuteAsync(history.Rows.First());
        Assert.False(((InMemoryFileSystem)s.FileSystem).Exists(row.Path));
        Assert.True(history.Rows.First().CanUndo);
    });

    [Fact]
    public Task A_startup_change_can_be_undone() => UiThread.RunAsync(async () =>
    {
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Simple);
        var shell = new ShellViewModel(s);
        var perf = (PerformanceViewModel)shell.Pages["performance"];
        await perf.RefreshAsync();
        await perf.ToggleCommand.ExecuteAsync(perf.Startup.First(r => r.Item.Name == "Chat App"));
        Assert.False(perf.Startup.First(r => r.Item.Name == "Chat App").Item.Enabled);

        var history = (HistoryViewModel)shell.Pages["history"];
        await history.ActivateAsync();
        await history.UndoCommand.ExecuteAsync(history.Rows.First(r => r.Entry.Undo == VoltMachyne.Titan.Core.History.UndoKind.StartupBack));

        await perf.RefreshAsync();
        Assert.True(perf.Startup.First(r => r.Item.Name == "Chat App").Item.Enabled);
    });
}

/// <summary>Disk map: a click analyses that folder, «Su di un livello» goes back, and system folders are marked.</summary>
public sealed class DiskMapViewModelTests
{
    [Fact]
    public Task Zooming_in_and_out_follows_the_folders() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var s = DemoServices.Create(new ScriptedDialogService(), null, AppMode.Simple);
        var files = new FilesViewModel(s);
        await files.AnalyzeAsync();
        var start = files.Folder;
        var sub = files.Children.First(c => c.Path.Contains('\\', StringComparison.Ordinal));
        Assert.False(files.CanZoomOut);

        await files.ZoomIntoCommand.ExecuteAsync(sub);
        Assert.Equal(sub.Path, files.Folder);
        Assert.True(files.CanZoomOut);
        Assert.All(files.Children, c => Assert.True(c.Path == "(files)" || c.Path.StartsWith(sub.Path + "\\", StringComparison.OrdinalIgnoreCase)));

        await files.ZoomOutCommand.ExecuteAsync(null);
        Assert.Equal(start, files.Folder);
        Assert.False(files.CanZoomOut);
    });

    [Fact]
    public void System_folders_are_marked_do_not_touch()
    {
        var s = DemoServices.Create(new ScriptedDialogService(), null, AppMode.Simple);
        var files = new FilesViewModel(s);
        Assert.True(files.IsProtectedFolder(new VoltMachyne.Titan.Core.Duplicates.FolderSize(@"C:\Windows", 1, 1)));
        Assert.True(files.IsProtectedFolder(new VoltMachyne.Titan.Core.Duplicates.FolderSize(@"C:\Windows\System32", 1, 1)));
        Assert.False(files.IsProtectedFolder(new VoltMachyne.Titan.Core.Duplicates.FolderSize("(files)", 1, 1)));
    }
}

public sealed class KeepRuleViewModelTests
{
    [Fact]
    public Task A_keep_rule_changes_every_group_and_always_keeps_one_copy() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var s = DemoServices.Create(new ScriptedDialogService(), null, AppMode.Simple);
        var files = new FilesViewModel(s);
        await files.FindDuplicatesCommand.ExecuteAsync(null);
        Assert.NotEmpty(files.Groups);

        files.ApplyKeepRule("ShortestPath");
        foreach (var g in files.Groups)
        {
            Assert.Equal(g.Group.Files.Min(f => f.Path.Length), g.Keep.Length);
            Assert.Single(g.Copies, c => c.IsKeep);
        }

        files.ApplyKeepRule("Oldest");
        Assert.All(files.Groups, g => Assert.Equal(g.Group.Files.Min(f => f.LastWriteUtc), g.Group.Files.First(f => f.Path == g.Keep).LastWriteUtc));
        Assert.All(files.Groups, g => Assert.Single(g.Copies, c => c.IsKeep));
    });
}

public sealed class QuarantineManagerTests
{
    [Fact]
    public Task Restoring_several_never_overwrites_and_purge_asks_twice() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Simple);
        var shell = new ShellViewModel(s);
        var c = shell.Cleaner;
        await c.ScanAsync();
        c.Review();
        await c.Execute();
        var items = c.QuarantineItems.Take(2).ToList();
        Assert.Equal(2, items.Count);
        var fs = (InMemoryFileSystem)s.FileSystem;
        fs.AddFile(items[0].OriginalPath, 3); // the name is taken again

        await c.RestoreSelectedCommand.ExecuteAsync(items);

        Assert.Equal(3, fs.Probe(items[0].OriginalPath)!.Size);
        Assert.True(fs.Exists(VoltMachyne.Titan.Core.History.HistoryService.KeepBothName(items[0].OriginalPath, _ => false, Loc.T("history.restored-suffix"))));
        Assert.True(fs.Exists(items[1].OriginalPath));
        Assert.DoesNotContain(c.QuarantineItems, i => items.Any(x => x.Id == i.Id));

        // Purge: the first «Eliminare per sempre?» declined → nothing deleted and the plan's confirmation never shown.
        var left = s.Quarantine.Items.Count;
        d.AnswerFor = t => t != Loc.T("cleaner.purge-first-title");
        var before = d.Log.Count;
        await c.PurgeQuarantine();
        Assert.Equal(left, s.Quarantine.Items.Count);
        Assert.Single(d.Log.Skip(before));

        d.AnswerFor = null;
        await c.PurgeQuarantine();
        Assert.Empty(s.Quarantine.Items);
        Assert.Equal(3, d.Log.Count - before); // first question + plan confirmation
    });
}

public sealed class StartupSignatureTests
{
    private sealed class OneSigned : VoltMachyne.Titan.Core.SystemInfo.IAuthenticodeVerifier
    {
        public VoltMachyne.Titan.Core.SystemInfo.SignatureInfo Verify(string path) => path.EndsWith("chat.exe", StringComparison.OrdinalIgnoreCase)
            ? new(VoltMachyne.Titan.Core.SystemInfo.SignatureStatus.Valid, "Chat Company Ltd", "CA", "AB", null)
            : new(VoltMachyne.Titan.Core.SystemInfo.SignatureStatus.NotSigned, null, null, null, null);
    }

    [Fact]
    public Task Startup_rows_show_who_signed_the_program() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var s = DemoServices.Create(new ScriptedDialogService(), null, AppMode.Simple) with { Authenticode = new OneSigned() };
        ((InMemoryFileSystem)s.FileSystem).AddFile(@"C:\Users\Demo\AppData\Local\Chat\chat.exe", 100);
        var perf = new PerformanceViewModel(s);
        await perf.RefreshAsync();
        var chat = perf.Startup.Single(r => r.Item.Name == "Chat App");
        Assert.Equal("Chat Company Ltd", chat.SignatureText);
        Assert.True(chat.IsSigned);
        Assert.Contains(perf.Startup, r => r.SignatureText == "—"); // no program file on disk: nothing claimed
    });
}

public sealed class DiskHealthViewModelTests
{
    [Fact]
    public Task The_overview_lists_disk_health_only_as_reported() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var s = DemoServices.Create(new ScriptedDialogService(), null, AppMode.Simple);
        var shell = new ShellViewModel(s);
        await shell.Overview.ActivateAsync();
        var d = Assert.Single(shell.Overview.DiskHealth);
        Assert.Equal("Buono", d.StateText);
        Assert.Contains("38 °C", d.Details, StringComparison.Ordinal);

        var none = new ShellViewModel(s with { DiskHealth = new VoltMachyne.Titan.Core.SystemInfo.NoDiskHealthProvider() });
        await none.Overview.ActivateAsync();
        Assert.Empty(none.Overview.DiskHealth); // nothing reported: nothing shown, no guess
    });
}

public sealed class ProblemTimelineViewModelTests
{
    [Fact]
    public Task The_doctor_lists_problems_of_the_last_30_days() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var s = DemoServices.Create(new ScriptedDialogService(), null, AppMode.Simple);
        var diag = new DiagnosticsViewModel(s);
        Assert.False(diag.NoProblems); // not run yet: no claim either way
        await diag.RunDoctorAsync();
        Assert.True(diag.HasRun);
        var p = Assert.Single(diag.Problems);
        Assert.Equal("editor.exe si è chiuso da solo", p.Title);
        Assert.False(diag.NoProblems);
    });
}

public sealed class WingetAudioSafetyTests
{
    [Fact]
    public async Task An_audio_chain_update_is_never_launched_by_titan_with_or_without_a_daw_open()
    {
        Loc.Instance.Language = "it";
        var daws = new List<string> { "Ableton Live" };
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced) with { RunningDaws = () => daws };
        s.Settings.Save(s.Settings.Current with { ExperimentalFeatures = true });
        var u = new UtilitiesViewModel(s);
        var arc = new VoltMachyne.Titan.Core.Updates.WingetPackage("ARC System 4", "IKMultimedia.ARC4", "4.1", "4.2", "winget");

        await u.Upgrade(arc);
        Assert.Empty(d.Log); // refused before any confirmation
        daws.Clear();
        await u.Upgrade(arc);
        Assert.Empty(d.Log);
        Assert.Equal(Loc.F("winget.audio-by-vendor", "ARC System 4"), u.UpdatesStatus);

        await u.Upgrade(new VoltMachyne.Titan.Core.Updates.WingetPackage("7-Zip", "7zip.7zip", "23", "24", "winget"));
        Assert.Single(d.Log); // an ordinary package still gets its confirmation
    }
}

public sealed class RenameUndoTests
{
    [Fact]
    public Task A_batch_rename_can_be_undone_from_the_history() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        const string dir = @"C:\Users\Demo\Pictures\Viaggio";
        fs.AddFile(dir + @"\IMG_1.jpg", 10);
        fs.AddFile(dir + @"\IMG_2.jpg", 20);
        var shell = new ShellViewModel(s);
        var u = (UtilitiesViewModel)shell.Pages["utilities"];
        u.RenameFolder = dir;
        u.RenameFind = "IMG_";
        u.RenameReplace = "Roma_";
        await u.PreviewRename();
        await u.ApplyRename();
        Assert.True(fs.Exists(dir + @"\Roma_1.jpg"));
        Assert.False(fs.Exists(dir + @"\IMG_1.jpg"));

        var history = (HistoryViewModel)shell.Pages["history"];
        await history.ActivateAsync();
        var row = history.Rows.First(r => r.Entry.Undo == VoltMachyne.Titan.Core.History.UndoKind.RenameBack);
        await history.UndoCommand.ExecuteAsync(row);

        Assert.True(fs.Exists(dir + @"\IMG_1.jpg"));
        Assert.True(fs.Exists(dir + @"\IMG_2.jpg"));
        Assert.False(fs.Exists(dir + @"\Roma_1.jpg"));
        Assert.Equal(20, fs.Probe(dir + @"\IMG_2.jpg")!.Size);
    });
}

public sealed class RenamePreviewMatchesTheRenameTests
{
    [Fact]
    public Task A_file_the_user_protects_is_kept_in_the_preview_and_the_others_are_renamed() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        const string dir = @"C:\Users\Demo\Pictures\Viaggio";
        fs.AddFile(dir + @"\IMG_1.jpg", 10);
        fs.AddFile(dir + @"\IMG_2.jpg", 20);
        fs.AddFile(dir + @"\IMG_3.wav", 30);
        s.Policy.Exclusions.Add(VoltMachyne.Titan.Core.Exclusions.ExclusionRule.Parse("ext:.wav")!);
        var shell = new ShellViewModel(s);
        var u = (UtilitiesViewModel)shell.Pages["utilities"];
        u.RenameFolder = dir;
        u.RenameFind = "IMG_";
        u.RenameReplace = "Roma_";
        await u.PreviewRename();
        Assert.Equal(VoltMachyne.Titan.Core.Utilities.BatchRename.ProtectedFile, u.RenamePreview.Single(r => r.OldName.EndsWith(".wav", StringComparison.Ordinal)).ProblemCode);
        await u.ApplyRename();
        Assert.True(fs.Exists(dir + @"\Roma_1.jpg"));
        Assert.True(fs.Exists(dir + @"\Roma_2.jpg"));
        Assert.True(fs.Exists(dir + @"\IMG_3.wav"));
    });
}

public sealed class RenamePreviewKeepsUnusableFilesTests
{
    [Theory]
    [InlineData("hardlink")]
    [InlineData("cloud")]
    public Task A_file_the_rename_would_refuse_is_kept_and_the_others_are_renamed(string kind) => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        const string dir = @"C:\Users\Demo\Pictures\Viaggio";
        fs.AddFile(dir + @"\IMG_1.jpg", 10);
        fs.AddFile(dir + @"\IMG_2.jpg", 20, links: kind == "hardlink" ? 2 : 1, placeholder: kind == "cloud");
        var shell = new ShellViewModel(s);
        var u = (UtilitiesViewModel)shell.Pages["utilities"];
        u.RenameFolder = dir;
        u.RenameFind = "IMG_";
        u.RenameReplace = "Roma_";
        await u.PreviewRename();
        await u.ApplyRename();
        Assert.True(fs.Exists(dir + @"\Roma_1.jpg"));
        Assert.True(fs.Exists(dir + @"\IMG_2.jpg"));
    });

    [Theory]
    [InlineData(@"C:\Users\Demo\Pictures\Altro", "IMG_")]
    [InlineData(@"C:\Users\Demo\Pictures", "IMG_")]
    [InlineData(@"C:\Users\Demo\Pictures\Viaggio", "IMG")]
    public Task A_preview_still_reading_when_the_folder_or_rule_changes_is_thrown_away(string newFolder, string newFind) => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        const string a = @"C:\Users\Demo\Pictures\Viaggio";
        fs.AddFile(a + @"\IMG_1.jpg", 10);
        fs.AddFile(@"C:\Users\Demo\Pictures\Altro\x.jpg", 10);
        var entered = new TaskCompletionSource();
        using var gate = new ManualResetEventSlim(false);
        fs.OnEnumerate = p =>
        {
            if (p.EndsWith("Viaggio", StringComparison.OrdinalIgnoreCase))
            {
                entered.TrySetResult();
                gate.Wait(5000);
            }
        };
        var u = (UtilitiesViewModel)new ShellViewModel(s).Pages["utilities"];
        u.RenameFolder = a;
        u.RenameFind = "IMG_";
        u.RenameReplace = "Roma_";
        var t = u.PreviewRename();
        await entered.Task;
        u.RenameFolder = newFolder; // a slow USB disk: the user picks another folder (or edits the rule) meanwhile
        u.RenameFind = newFind;
        gate.Set();
        await t;
        fs.OnEnumerate = null;
        Assert.Empty(u.RenamePreview);
        await u.ApplyRename();
        Assert.Empty(d.Log);
        Assert.True(fs.Exists(a + @"\IMG_1.jpg"));
    });

    [Fact]
    public Task In_a_folder_over_the_limit_a_new_name_never_takes_the_name_of_a_file_left_out() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        const string dir = @"C:\Users\Demo\Pictures\Tante";
        for (var i = 0; i <= 5000; i++)
        {
            fs.AddFile(dir + $@"\f{i:D4}.jpg", 1);
        }

        var u = (UtilitiesViewModel)new ShellViewModel(s).Pages["utilities"];
        u.RenameFolder = dir;
        u.RenameFind = "f0000";
        u.RenameReplace = "f5000"; // the name of the one file beyond the first 5000
        await u.PreviewRename();
        Assert.Equal("rename.target-exists", u.RenamePreview.Single(r => r.OldName == "f0000.jpg").ProblemCode);
        Assert.Contains("5001", u.Status, StringComparison.Ordinal);
    });

    [Fact]
    public Task Changing_the_folder_after_a_preview_asks_for_a_new_preview() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        fs.AddFile(@"C:\Users\Demo\Pictures\Viaggio\IMG_1.jpg", 10);
        fs.AddFile(@"C:\Users\Demo\Pictures\Altro\x.jpg", 10);
        var u = (UtilitiesViewModel)new ShellViewModel(s).Pages["utilities"];
        u.RenameFolder = @"C:\Users\Demo\Pictures\Viaggio";
        u.RenameFind = "IMG_";
        u.RenameReplace = "Roma_";
        await u.PreviewRename();
        Assert.NotEmpty(u.RenamePreview);
        u.RenameFolder = @"C:\Users\Demo\Pictures\Altro";
        Assert.Empty(u.RenamePreview);
        await u.ApplyRename();
        Assert.Empty(d.Log); // no confirmation for a plan of another folder
    });
}

public sealed class ProtectedUninstallTests
{
    [Fact]
    public Task A_runtime_uninstall_asks_first_and_declining_launches_nothing() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        s.Settings.Save(s.Settings.Current with { ExperimentalFeatures = true });
        var u = new UtilitiesViewModel(s);
        var vc = new VoltMachyne.Titan.Core.SystemInfo.InstalledProgram("vc", "Microsoft Visual C++ 2015-2022 Redistributable (x64)", "Microsoft Corporation", "14.40", null, null,
            "MsiExec.exe /X{11111111-2222-3333-4444-555555555555}", "{11111111-2222-3333-4444-555555555555}", VoltMachyne.Titan.Core.SystemInfo.StartupScope.AllUsers, false);
        d.AnswerFor = t => t != Loc.F("uninstall.protected-title", vc.Name);

        await u.Uninstall(vc);

        Assert.Equal([$"confirm:{Loc.F("uninstall.protected-title", vc.Name)}:High"], d.Log);
        Assert.DoesNotContain(s.Audit.ReadRecent(50), e => e.Event == "tool.launch");
        Assert.Contains(s.Audit.ReadRecent(50), e => e.Outcome == "protected-declined");
    });

    [Fact]
    public Task Once_safe_mode_starts_mid_session_no_uninstaller_starts_and_the_buttons_follow() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        s.Settings.Save(s.Settings.Current with { ExperimentalFeatures = true });
        var u = new UtilitiesViewModel(s);
        var raised = new List<string?>();
        u.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        Assert.True(u.CanModify);

        s.Sentinel.ReportHang("ui", TimeSpan.FromSeconds(10)); // a hang: safe mode for the rest of this session

        Assert.False(u.CanModify);
        Assert.Contains(nameof(u.CanModify), raised);
        await u.Uninstall(new VoltMachyne.Titan.Core.SystemInfo.InstalledProgram("demo", "Demo", "Demo", "1.0", null, null,
            @"C:\Program Files\Demo\uninstall.exe", null, VoltMachyne.Titan.Core.SystemInfo.StartupScope.CurrentUser, false));
        Assert.Equal(u.ReadOnlyReason, u.Status);
        Assert.Empty(d.Log);
        Assert.DoesNotContain(s.Audit.ReadRecent(50), e => e.Event == "tool.launch");

        // The shared path itself (used by the plugin page too) refuses, whatever button called it.
        var page = new AnyPage(s);
        Assert.False(await page.Launch(new VoltMachyne.Titan.Core.SystemInfo.InstalledProgram("demo", "Demo", "Demo", "1.0", null, null,
            @"C:\Program Files\Demo\uninstall.exe", null, VoltMachyne.Titan.Core.SystemInfo.StartupScope.CurrentUser, false)));
        Assert.Equal(page.ReadOnlyReason, page.Status);
        Assert.Empty(d.Log);
    });

    [Fact]
    public Task Safe_mode_starting_while_a_confirmation_is_open_stops_the_action_at_the_last_moment() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        s.Settings.Save(s.Settings.Current with { ExperimentalFeatures = true });
        // The user confirms; meanwhile an unexpected error has started safe mode (as App.OnUnhandled does).
        d.AnswerFor = _ => { s.Sentinel.ForcedSafeMode = true; return true; };

        var u = new UtilitiesViewModel(s);
        await u.Uninstall(new VoltMachyne.Titan.Core.SystemInfo.InstalledProgram("demo", "Demo", "Demo", "1.0", null, null,
            "MsiExec.exe /X{11111111-2222-3333-4444-555555555555}", "{11111111-2222-3333-4444-555555555555}", VoltMachyne.Titan.Core.SystemInfo.StartupScope.CurrentUser, false));
        Assert.Equal(u.ReadOnlyReason, u.Status);

        s.Sentinel.ForcedSafeMode = false;
        var cleaner = new CleanerViewModel(s);
        await cleaner.EmptyRecycleBin();
        Assert.Equal(cleaner.ReadOnlyReason, cleaner.Status);

        s.Sentinel.ForcedSafeMode = false;
        var diag = new DiagnosticsViewModel(s);
        await diag.RunSfc();
        Assert.Equal(diag.ReadOnlyReason, diag.Status);

        var audit = s.Audit.ReadRecent(200);
        Assert.DoesNotContain(audit, e => e.Event is "tool.launch" or "recyclebin.empty");
        Assert.Equal(3, audit.Count(e => e.Event == "action.refused"));

        // Putting the Studio power plan back is a change too.
        var studio = new StudioViewModel(s);
        await studio.RevertTuning();
        Assert.Equal(studio.ReadOnlyReason, studio.TuningStatus);
        Assert.DoesNotContain(s.Audit.ReadRecent(200), e => e.Event == "studio.revert");

        // Behind every page: the services themselves refuse while changes are blocked; read-only tools still open.
        Assert.False(s.Tools.Launch(VoltMachyne.Titan.Core.Utilities.OfficialTools.SystemFileChecker()));
        Assert.False(s.RecycleBin.Empty().Success);
    });

    [Fact]
    public Task Safe_mode_set_after_an_unexpected_error_updates_every_page_at_once() => UiThread.RunAsync(() =>
    {
        Loc.Instance.Language = "it";
        var services = DemoServices.Create(new ScriptedDialogService(), null, AppMode.Advanced);
        var shell = new ShellViewModel(services);
        var raised = new Dictionary<string, List<string?>>();
        foreach (var (key, page) in shell.Pages)
        {
            var list = raised[key] = [];
            page.PropertyChanged += (_, e) => list.Add(e.PropertyName);
        }

        services.Sentinel.ForcedSafeMode = true; // what App.OnUnhandled does

        foreach (var (key, list) in raised)
        {
            Assert.True(list.Contains(nameof(PageViewModel.CanModify)), key);
        }

        Assert.All(shell.Pages.Values, p => Assert.False(p.CanModify));
        return Task.CompletedTask;
    });

    private sealed class AnyPage(TitanServices s) : PageViewModel(s, "plugins")
    {
        public Task<bool> Launch(VoltMachyne.Titan.Core.SystemInfo.InstalledProgram p) => LaunchOfficialUninstallerAsync(p);
    }
}

public sealed class SecuritySettingsLinkTests
{
    [Fact]
    public Task Each_status_line_opens_its_windows_page_and_changes_nothing() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var launched = new List<VoltMachyne.Titan.Core.Utilities.ToolCommand>();
        var s = DemoServices.Create(new ScriptedDialogService(), null, AppMode.Advanced) with { Tools = new Recorder(launched) };
        var sec = new SecurityViewModel(s);
        await sec.RefreshAsync();
        Assert.NotEmpty(sec.Lines);
        Assert.All(sec.Lines, l => Assert.True(l.HasSettings));
        Assert.All(sec.Lines, l => Assert.NotNull(VoltMachyne.Titan.Core.Utilities.OfficialTools.SettingsPage(l.SettingsUri!)));

        await sec.OpenSetting(sec.Lines.First(l => l.SettingsUri == "windowsdefender://network"));
        Assert.Equal("windowsdefender://network", Assert.Single(launched).FileName);
        await sec.OpenSetting(new StatusLine("x", "y", null, "ms-settings:nonexistent"));
        Assert.Single(launched); // not in the allowlist: nothing opened
    });

    private sealed class Recorder(List<VoltMachyne.Titan.Core.Utilities.ToolCommand> launched) : VoltMachyne.Titan.Core.Utilities.IToolLauncher
    {
        public bool Launch(VoltMachyne.Titan.Core.Utilities.ToolCommand command)
        {
            launched.Add(command);
            return true;
        }
    }
}

public sealed class RepairGuideTests
{
    [Fact]
    public async Task Each_repair_step_asks_first_names_the_power_note_and_opens_the_visible_official_window()
    {
        Loc.Instance.Language = "it";
        var launched = new List<VoltMachyne.Titan.Core.Utilities.ToolCommand>();
        var d = new ScriptedDialogService { Answer = false };
        var vm = new DiagnosticsViewModel(DemoServices.Create(d, null, AppMode.Advanced) with { Tools = new Recorder(launched) });
        await vm.RunDismRestore();
        Assert.Empty(launched); // declined: nothing started
        Assert.Contains(Loc.T("repair.power-note"), d.Summaries[^1], StringComparison.Ordinal);

        d.Answer = true;
        await vm.RunDism();
        await vm.RunDismRestore();
        await vm.RunSfc();
        Assert.Equal(
            [VoltMachyne.Titan.Core.Utilities.ToolKind.DismScanHealth, VoltMachyne.Titan.Core.Utilities.ToolKind.DismRestoreHealth, VoltMachyne.Titan.Core.Utilities.ToolKind.SystemFileChecker],
            launched.Select(l => l.Kind));
        Assert.All(launched, l => Assert.True(l.Elevated && l.ShellExecute && l.Arguments.StartsWith("/k ", StringComparison.Ordinal))); // window stays open
    }

    private sealed class Recorder(List<VoltMachyne.Titan.Core.Utilities.ToolCommand> launched) : VoltMachyne.Titan.Core.Utilities.IToolLauncher
    {
        public bool Launch(VoltMachyne.Titan.Core.Utilities.ToolCommand command)
        {
            launched.Add(command);
            return true;
        }
    }
}

public sealed class StudioTuningViewModelTests
{
    [Fact]
    public Task Turn_on_asks_first_then_undo_restores_and_the_page_shows_the_state() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = false };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var vm = new StudioViewModel(s);
        try
        {
            await vm.ApplyTuning();
            Assert.False(vm.TuningOn); // declined: nothing changed, no snapshot
            Assert.Equal(VoltMachyne.Titan.Core.Studio.StudioTuning.Balanced, s.Power.Active());

            d.Answer = true;
            await vm.ApplyTuning();
            Assert.True(vm.TuningOn, vm.TuningStatus);
            Assert.Equal(Loc.T("studio.applied"), vm.TuningStatus);
            Assert.Equal(VoltMachyne.Titan.Core.Studio.StudioTuning.HighPerformance, s.Power.Active());
            Assert.True(new StudioViewModel(s).TuningOn); // a new page (or a restart) still knows

            await vm.RevertTuning();
            Assert.False(vm.TuningOn);
            Assert.Equal(VoltMachyne.Titan.Core.Studio.StudioTuning.Balanced, s.Power.Active());
            Assert.Equal(1u, s.Power.ReadUsbSuspend(VoltMachyne.Titan.Core.Studio.StudioTuning.HighPerformance));
        }
        finally
        {
            File.Delete(s.StudioSnapshotFile);
        }
    });
}

public sealed class StartupBulkTests
{
    [Fact]
    public Task Several_startup_items_are_switched_off_with_one_question_and_system_ones_are_left_alone() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var vm = new PerformanceViewModel(s);
        await vm.RefreshAsync();
        var all = vm.Startup.ToList();
        Assert.Contains(all, r => !r.Item.CanToggle); // SecurityHealth
        var before = d.Log.Count;

        await vm.DisableSelectedAsync(all);

        Assert.Single(d.Log.Skip(before), l => l.StartsWith("confirm:", StringComparison.Ordinal));
        Assert.Contains(Loc.F("startup.bulk-skipped", 1), d.Summaries[^1], StringComparison.Ordinal);
        Assert.All(vm.Startup.Where(r => r.Item.CanToggle), r => Assert.False(r.Item.Enabled));
        Assert.True(vm.Startup.Single(r => !r.Item.CanToggle).Item.Enabled);

        await vm.EnableSelectedAsync(vm.Startup.ToList());
        Assert.All(vm.Startup.Where(r => r.Item.CanToggle), r => Assert.True(r.Item.Enabled));
    });
}

public sealed class HistoryUndoEveryActionTests
{
    [Fact]
    public Task Studio_mode_and_a_removed_plugin_are_undone_from_the_history() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var shell = new ShellViewModel(s);
        try
        {
            var studio = (StudioViewModel)shell.Pages["studio"];
            await studio.ApplyTuning();
            Assert.True(studio.TuningOn);

            var plugins = (PluginsViewModel)shell.Pages["plugins"];
            await plugins.ActivateAsync();
            var synth = plugins.Plugins.Single(p => p.Name == "Demo Synth");
            await plugins.Remove(synth);
            var fs = (InMemoryFileSystem)s.FileSystem;
            Assert.False(fs.Exists(synth.Path));

            var history = (HistoryViewModel)shell.Pages["history"];
            await history.ActivateAsync();
            var studioRow = history.Rows.Single(r => r.Entry.Module == "studio");
            Assert.True(studioRow.CanUndo);
            await history.UndoCommand.ExecuteAsync(studioRow);
            Assert.False(studio.TuningOn);
            Assert.Equal(VoltMachyne.Titan.Core.Studio.StudioTuning.Balanced, s.Power.Active());
            Assert.False(history.Rows.Single(r => r.Entry.Module == "studio").CanUndo); // not offered twice

            var pluginRow = history.Rows.First(r => r.Entry.Module == "plugins" && r.CanUndo);
            await history.UndoCommand.ExecuteAsync(pluginRow);
            Assert.True(fs.Exists(synth.Path));
            Assert.Empty(s.Quarantine.Items);
        }
        finally
        {
            File.Delete(s.StudioSnapshotFile);
        }
    });
}

public sealed class LockInspectorTruthTests
{
    private sealed class NoAnswer : VoltMachyne.Titan.Core.SystemInfo.IFileLockInspector
    {
        public IReadOnlyList<VoltMachyne.Titan.Core.SystemInfo.LockingProcess>? WhoLocks(string path) => null;
    }

    [Fact]
    public Task A_lock_check_that_could_not_run_is_never_reported_as_not_in_use() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { File = @"C:\Users\mario\Documents\a.txt" };
        var s = DemoServices.Create(d, null, AppMode.Advanced) with { Locks = new NoAnswer() };
        var u = new UtilitiesViewModel(s);
        await u.InspectLock();
        Assert.Equal(Loc.T("utilities.lock-check-failed"), u.Status);
        Assert.Empty(u.Lockers);
    });
}

public sealed class SavedPauseSwitchesTests
{
    private sealed class OnBatteryWithDaw : VoltMachyne.Titan.Core.Resources.IActivityMonitor
    {
        public VoltMachyne.Titan.Core.Resources.PauseReason CurrentConditions() =>
            VoltMachyne.Titan.Core.Resources.PauseReason.OnBattery | VoltMachyne.Titan.Core.Resources.PauseReason.DawRunning;
    }

    [Fact]
    public Task Pause_switches_turned_off_and_saved_apply_right_after_a_restart() => UiThread.RunAsync(() =>
    {
        Loc.Instance.Language = "it";
        var store = new InMemorySettingsStore(new AppSettings { Language = "it", FirstRunCompleted = true, PauseOnBattery = false, PauseOnDaw = false });
        var s = DemoServices.Create(new ScriptedDialogService(), store, AppMode.Advanced) with
        {
            Governor = new VoltMachyne.Titan.Core.Resources.ResourceGovernor(new OnBatteryWithDaw()),
        };
        Assert.NotEqual(VoltMachyne.Titan.Core.Resources.PauseReason.None, s.Governor.Evaluate()); // before TITAN reads the settings
        _ = new ShellViewModel(s);
        Assert.Equal(VoltMachyne.Titan.Core.Resources.PauseReason.None, s.Governor.Evaluate());       // scans run on battery, with the DAW open

        store.Save(store.Current with { PauseOnDaw = true });
        Assert.Equal(VoltMachyne.Titan.Core.Resources.PauseReason.DawRunning, s.Governor.Evaluate());
        return Task.CompletedTask;
    });
}

public sealed class UnknownLocationsTextTests
{
    [Fact]
    public Task Uncertain_settings_never_show_the_ok_chip() => UiThread.RunAsync(() =>
    {
        Loc.Instance.Language = "it";
        var dir = Directory.CreateTempSubdirectory("titan-chip-").FullName;
        try
        {
            var f = Path.Combine(dir, "settings.json");
            File.WriteAllText(f, "{ \"pathExclusions\": [\"C:\\\\Users\\\\mario\\\\Progetti\", \"C:\\\\Users\\\\mar"); // a list cut short
            var store = new VoltMachyne.Titan.Core.Settings.JsonSettingsStore(f);
            Assert.True(store.ProtectionsUncertain);
            var shell = new ShellViewModel(DemoServices.Create(new ScriptedDialogService(), store, AppMode.Advanced));
            Assert.False(shell.StatusOk);
            Assert.Equal(Loc.T("status.chip-read-only"), shell.StatusChipText);
        }
        finally
        {
            Directory.Delete(dir, true);
        }

        return Task.CompletedTask;
    });

    [Fact]
    public Task Disk_cleanup_is_windows_own_tool_and_opens_with_a_true_message() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var started = new List<VoltMachyne.Titan.Core.Utilities.ToolKind>();
        var s = DemoServices.Create(new ScriptedDialogService(), null, AppMode.Advanced) with { Tools = new Counting(started) };
        s.Sentinel.ForcedSafeMode = true;
        var cleaner = new CleanerViewModel(s);
        await cleaner.OpenDiskCleanup();
        Assert.Equal([VoltMachyne.Titan.Core.Utilities.ToolKind.DiskCleanup], started);
        Assert.Contains(s.Audit.ReadRecent(20), e => e.Event == "tool.launch" && e.Outcome == "ok");
        // A tool that changes Windows files is still refused underneath.
        Assert.False(s.Tools.Launch(VoltMachyne.Titan.Core.Utilities.OfficialTools.SystemFileChecker()));
        Assert.Single(started);
    });

    private sealed class Counting(List<VoltMachyne.Titan.Core.Utilities.ToolKind> started) : VoltMachyne.Titan.Core.Utilities.IToolLauncher
    {
        public bool Launch(VoltMachyne.Titan.Core.Utilities.ToolCommand command)
        {
            started.Add(command.Kind);
            return true;
        }
    }

    [Fact]
    public Task Unknown_windows_folders_are_explained_as_such_and_never_as_a_safe_mode_that_ends_on_restart() => UiThread.RunAsync(() =>
    {
        Loc.Instance.Language = "it";
        var s = DemoServices.Create(new ScriptedDialogService(), null, AppMode.Advanced) with { LocationsValid = false };
        var reason = Format.Reason(VoltMachyne.Titan.Core.Operations.RefusalCodes.LocationsUnknown);
        Assert.False(s.ModificationsAllowed);
        Assert.Equal(reason, s.ModificationRefusalText);
        Assert.NotEqual(Loc.T("mode.safe-mode-reason"), s.ModificationRefusalText);
        var shell = new ShellViewModel(s);
        Assert.False(shell.StatusOk);
        Assert.Equal(Loc.T("status.chip-read-only"), shell.StatusChipText);
        Assert.Equal(reason, new SettingsViewModel(s).SafeModeText);
        return Task.CompletedTask;
    });
}
