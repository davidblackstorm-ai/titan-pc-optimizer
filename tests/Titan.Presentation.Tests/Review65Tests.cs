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

public sealed class Review66Tests
{
    [Fact]
    public Task Months_of_small_changes_never_draw_thousands_of_rows_at_once() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var s = DemoServices.Create(new ScriptedDialogService { Answer = true }, null, AppMode.Advanced);
        for (var i = 0; i < 1000; i++)
        {
            s.Audit.Write("items", "operation.start", "approved", "o" + i, detail: "Item actions");
            s.Audit.Write("items", "action.QuarantineFile", "Succeeded:ok", "o" + i, $@"C:\Users\Demo\{i}.txt", "q" + i);
        }

        var h = (HistoryViewModel)new ShellViewModel(s).Pages["history"];
        await h.RefreshAsync();
        Assert.Equal(HistoryViewModel.PageSize, h.Rows.Count);
        Assert.Equal("o999", h.Rows[0].Entry.OperationId); // newest first
        Assert.True(h.HasMore);
        h.ShowMore();
        Assert.Equal(2 * HistoryViewModel.PageSize, h.Rows.Count);
    });
}

public sealed class Review66BTests
{
    [Fact]
    public Task A_copy_deleted_outside_titan_never_lets_the_last_real_copy_go() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var shell = new ShellViewModel(s);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var dir = s.Locations.CurrentUserProfile + @"\Documents\Dup3";
        var content = Enumerable.Range(0, 4096).Select(i => (byte)(i % 251)).ToArray();
        foreach (var n in new[] { "a.wav", "b.wav", "c.wav" })
        {
            fs.AddFile(dir + "\\" + n, content.Length);
            fs.SetContent(dir + "\\" + n, content);
        }

        var files = (FilesViewModel)shell.Pages["files"];
        files.Folder = dir;
        files.MinSizeKb = 1;
        await files.FindDuplicatesAsync();
        var group = Assert.Single(files.Groups);
        var others = group.Group.Files.Select(f => f.Path).Where(p => !p.Equals(group.Keep, StringComparison.OrdinalIgnoreCase)).ToList();
        fs.RemoveOutside(others[1]); // deleted in Explorer after the analysis
        group.IsSelected = true;
        await files.RecycleSelected();
        Assert.False(fs.Exists(others[0]));
        Assert.Empty(files.Groups); // nothing phantom left listed

        // Same group found again: only the kept copy and a phantom row would be left. The last real copy is refused.
        fs.AddFile(others[0], content.Length);
        fs.SetContent(others[0], content);
        await files.FindDuplicatesAsync();
        var again = Assert.Single(files.Groups);
        var phantom = again.Group.Files.Select(f => f.Path).First(p => !p.Equals(again.Keep, StringComparison.OrdinalIgnoreCase));
        fs.RemoveOutside(phantom);
        await files.QuarantineItemCommand.ExecuteAsync(again.Keep);
        Assert.Equal(Loc.T("files.last-copy"), files.Status);
        Assert.True(fs.Exists(again.Keep));
    });

    [Fact]
    public Task A_file_that_cannot_be_read_never_shows_the_previous_hash_or_a_match() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var dir = Path.Combine(Path.GetTempPath(), "titan-sum-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var a = Path.Combine(dir, "a.txt");
            File.WriteAllText(a, "hello");
            var d = new ScriptedDialogService { Answer = true, File = a };
            var u = (UtilitiesViewModel)new ShellViewModel(DemoServices.Create(d, null, AppMode.Advanced)).Pages["utilities"];
            await u.ComputeChecksumAsync();
            var hashA = u.ComputedHash;
            Assert.False(string.IsNullOrEmpty(hashA));
            d.File = Path.Combine(dir, "missing.txt");
            await u.ComputeChecksumAsync();
            Assert.Equal(string.Empty, u.ComputedHash);
            u.ExpectedHash = hashA;
            Assert.NotEqual(Loc.T("utilities.hash-match"), u.ChecksumResult);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    });

    [Fact]
    public Task A_lock_check_that_fails_never_shows_the_previous_files_programs() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true, File = @"C:\Users\Demo\Music\a.wav" };
        var s = DemoServices.Create(d, null, AppMode.Advanced) with { Locks = new OneLockThenFail() };
        var u = (UtilitiesViewModel)new ShellViewModel(s).Pages["utilities"];
        await u.InspectLockCommand.ExecuteAsync(null);
        Assert.Single(u.Lockers);
        d.File = @"C:\Users\Demo\Videos\big.mkv";
        await u.InspectLockCommand.ExecuteAsync(null);
        Assert.Empty(u.Lockers);
    });

    private sealed class OneLockThenFail : VoltMachyne.Titan.Core.SystemInfo.IFileLockInspector
    {
        private int _n;

        public IReadOnlyList<VoltMachyne.Titan.Core.SystemInfo.LockingProcess>? WhoLocks(string path) =>
            _n++ == 0 ? [new(4242, "Ableton Live", "app")] : throw new InvalidOperationException("provider error");
    }
}

public sealed class Review67Tests
{
    [Fact]
    public Task Moving_a_duplicate_never_asks_the_disk_from_the_window() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var s = DemoServices.Create(new ScriptedDialogService { Answer = true }, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var dir = s.Locations.CurrentUserProfile + @"\Documents\DupUi";
        var content = Enumerable.Range(0, 4096).Select(i => (byte)(i % 251)).ToArray();
        foreach (var n in new[] { "a.wav", "b.wav" })
        {
            fs.AddFile(dir + "\\" + n, content.Length);
            fs.SetContent(dir + "\\" + n, content);
        }

        var files = (FilesViewModel)new ShellViewModel(s).Pages["files"];
        files.Folder = dir;
        files.MinSizeKb = 1;
        await files.FindDuplicatesAsync();
        var group = Assert.Single(files.Groups);
        var ui = Environment.CurrentManagedThreadId;
        var onUi = 0;
        fs.OnProbe = _ => { if (Environment.CurrentManagedThreadId == ui) Interlocked.Increment(ref onUi); };
        await files.QuarantineItemCommand.ExecuteAsync(group.Copies.First(c => !c.IsKeep));
        fs.OnProbe = null;
        Assert.Equal(0, onUi);
    });

    [Fact]
    public Task The_recycle_bin_card_shows_it_empty_after_emptying() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var bin = new EmptyingBin();
        var s = DemoServices.Create(new ScriptedDialogService { Answer = true }, null, AppMode.Advanced) with { RecycleBin = bin };
        s.Settings.Save(s.Settings.Current with { ExperimentalFeatures = true });
        var c = new ShellViewModel(s).Cleaner;
        await c.ScanAsync();
        Assert.Equal(Format.Bytes(750_000_000), c.RecycleRow!.CardSizeText);
        await c.EmptyRecycleBin();
        Assert.Equal(Format.Bytes(0), c.RecycleRow!.CardSizeText);
    });

    private sealed class EmptyingBin : VoltMachyne.Titan.Core.SystemInfo.IRecycleBin
    {
        private bool _empty;

        public (long Bytes, long Items)? Query() => _empty ? (0, 0) : (750_000_000, 12);

        public VoltMachyne.Titan.Core.Safeguard.FsResult Empty()
        {
            _empty = true;
            return VoltMachyne.Titan.Core.Safeguard.FsResult.Ok;
        }
    }
}

public sealed class Review68Tests
{
    [Fact]
    public Task A_restore_is_never_called_a_permanent_deletion_in_history() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var s = DemoServices.Create(new ScriptedDialogService { Answer = true }, null, AppMode.Advanced);
        var shell = new ShellViewModel(s);
        var c = shell.Cleaner;
        await c.ScanAsync();
        c.Review();
        await c.Execute();
        await c.RestoreAll();
        var h = (HistoryViewModel)shell.Pages["history"];
        await h.RefreshAsync();
        var restore = Assert.Single(h.Rows, r => r.Entry.Actions.Any(a => a.Kind == "RestoreQuarantineItem"));
        Assert.Equal(Loc.T("history.restored-back"), restore.UndoText);
        Assert.Equal(Loc.T("history.what-restore"), restore.What);
        Assert.DoesNotContain(h.Rows, r => r.UndoText == Loc.T("history.not-reversible"));
    });
}

public sealed class Review69Tests
{
    [Fact]
    public Task After_a_batch_rename_no_file_is_checked_on_the_window_thread() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var s = DemoServices.Create(new ScriptedDialogService { Answer = true }, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        const string dir = @"C:\Users\Demo\Pictures\Molte";
        for (var i = 0; i < 300; i++)
        {
            fs.AddFile(dir + @"\IMG_" + i + ".jpg", 10);
        }

        var u = (UtilitiesViewModel)new ShellViewModel(s).Pages["utilities"];
        u.RenameFolder = dir;
        u.RenameFind = "IMG_";
        u.RenameReplace = "Roma_";
        await u.PreviewRename();
        var ui = Environment.CurrentManagedThreadId;
        var onUi = 0;
        fs.OnProbe = _ => { if (Environment.CurrentManagedThreadId == ui) Interlocked.Increment(ref onUi); };
        await u.ApplyRename();
        fs.OnProbe = null;
        Assert.True(fs.Exists(dir + @"\Roma_7.jpg"));
        Assert.Equal(0, onUi);
    });

    [Theory]
    [InlineData("it")]
    [InlineData("en")]
    public void Every_service_word_of_Windows_has_a_translation(string lang)
    {
        // The names of ServiceControllerStatus and ServiceStartMode, as Windows gives them.
        foreach (var st in new[] { "Running", "Stopped", "Paused", "StartPending", "StopPending", "PausePending", "ContinuePending" })
        {
            Assert.True(Loc.Has(lang, new VoltMachyne.Titan.Core.SystemInfo.ServiceEntry("x", "x", st, "Manual").StatusKey), st);
        }

        foreach (var m in new[] { "Automatic", "Manual", "Disabled", "Boot", "System" })
        {
            Assert.True(Loc.Has(lang, new VoltMachyne.Titan.Core.SystemInfo.ServiceEntry("x", "x", "Running", m).StartKey), m);
        }
    }
}
