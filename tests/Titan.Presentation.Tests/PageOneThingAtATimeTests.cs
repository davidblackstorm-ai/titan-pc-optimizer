using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Presentation.Demo;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;
using VoltMachyne.Titan.Presentation.ViewModels;
using Xunit;

namespace VoltMachyne.Titan.Presentation.Tests;

public sealed class PageOneThingAtATimeTests
{
    [Fact]
    public Task A_cleanup_asked_for_while_a_rescan_reads_is_refused_and_the_list_stays_true() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var c = (CleanerViewModel)new ShellViewModel(s).Pages["cleaning"];
        await c.ScanAsync();
        var entered = new TaskCompletionSource();
        using var gate = new ManualResetEventSlim(false);
        var count = 0;
        fs.OnEnumerate = p => { if (Interlocked.Increment(ref count) == 3) { entered.TrySetResult(); gate.Wait(10000); } };
        var scan = c.ScanAsync();
        await entered.Task;
        // user clicks «Libera spazio» while «Analizza di nuovo» runs
        var exec = c.Execute();
        await Task.Delay(300);
        await exec;
        Assert.Empty(c.QuarantineItems); // refused: the scan on screen is still reading
        Assert.True(c.IsBusy && c.CanCancel); // the spinner and «Interrompi» still belong to the scan
        gate.Set();
        await scan;
        fs.OnEnumerate = null;
        foreach (var r in c.FileRows.Where(r => r.Finding is not null))
        {
            Assert.All(r.Finding!.Items, i => Assert.True(fs.Exists(i.Path)));
        }
    });

    private sealed class SlowStartup(VoltMachyne.Titan.Core.SystemInfo.IStartupProvider inner) : VoltMachyne.Titan.Core.SystemInfo.IStartupProvider
    {
        public ManualResetEventSlim? Gate;
        public TaskCompletionSource Entered = new();
        public IReadOnlyList<VoltMachyne.Titan.Core.SystemInfo.StartupItem> List()
        {
            var l = inner.List();
            if (Gate is { } g) { Entered.TrySetResult(); g.Wait(10000); }
            return l;
        }
        public VoltMachyne.Titan.Core.Safeguard.FsResult SetEnabled(string id, bool e) => inner.SetEnabled(id, e);
    }

    [Fact]
    public Task A_startup_entry_shows_its_real_state_after_a_change_made_during_a_refresh() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s0 = DemoServices.Create(d, null, AppMode.Advanced);
        var slow = new SlowStartup(s0.Startup);
        var s = s0 with { Startup = slow };
        var p = new PerformanceViewModel(s);
        await p.RefreshAsync();
        var row = p.Startup.First(r => r.Item.Name == "Chat App");
        using var gate = new ManualResetEventSlim(false);
        slow.Gate = gate;
        var refresh = p.RefreshAsync(); // page opened again / refresh clicked; registry slow
        await slow.Entered.Task;
        slow.Gate = null;
        var toggle = p.ToggleAsync(row);
        await Task.Delay(300);
        gate.Set();
        await toggle; await refresh;
        var now = p.Startup.First(r => r.Item.Name == "Chat App");
        Assert.Equal(s0.Startup.List().First(i => i.Name == "Chat App").Enabled, now.Item.Enabled);
    });

    [Fact]
    public Task A_plugin_removal_asked_for_while_a_rescan_reads_is_refused() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var p = (PluginsViewModel)new ShellViewModel(s).Pages["plugins"]; await Task.Delay(500);
        await p.Analyze();
        var row = p.Plugins.First(r => r.Name.Contains("Demo Synth"));
        var entered = new TaskCompletionSource();
        using var gate = new ManualResetEventSlim(false);
        var hits = 0;
        var seen = new System.Collections.Concurrent.ConcurrentQueue<string>(); fs.OnEnumerate = path => { seen.Enqueue(path); if (path.EndsWith("VST3", StringComparison.OrdinalIgnoreCase) && Interlocked.Increment(ref hits) == 1) { s.Governor.SetUserPaused(true); entered.TrySetResult(); } };
        var scan = p.Analyze();
        await entered.Task;
        var rm = p.Remove(row);
        await Task.Delay(500);
        await rm; s.Governor.SetUserPaused(false); gate.Set();
        await scan;
        fs.OnEnumerate = null;
        Assert.Empty(p.Quarantined); // refused while the rescan was reading
        Assert.Contains(p.Plugins, x => x.Name.Contains("Demo Synth"));
    });

    [Fact]
    public Task A_second_scan_on_the_files_page_waits_and_the_first_keeps_its_stop_button() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var shell = new ShellViewModel(s);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var dir = s.Locations.CurrentUserProfile + @"\Documents\DupP1";
        var content = Enumerable.Range(0, 4096).Select(i => (byte)(i % 251)).ToArray();
        foreach (var n in new[] { "a.wav", "b.wav", "c.wav" })
        {
            fs.AddFile(dir + "\\" + n, content.Length);
            fs.SetContent(dir + "\\" + n, content);
        }

        var files = (FilesViewModel)shell.Pages["files"];
        files.Folder = dir;
        files.MinSizeKb = 1;
        await files.AnalyzeAsync();
        var entered = new TaskCompletionSource();
        using var gate = new ManualResetEventSlim(false);
        var first = 0;
        fs.OnEnumerate = p => { if (Interlocked.Increment(ref first) == 1) { entered.TrySetResult(); gate.Wait(10000); } };
        var dup = files.FindDuplicatesAsync();
        await entered.Task;
        await files.AnalyzeAsync(); // refused: the duplicate search is running
        Assert.True(files.IsBusy && files.CanCancel);
        var row = files.Largest.First(f => f.Path.EndsWith("b.wav", StringComparison.OrdinalIgnoreCase));
        await files.QuarantineItemCommand.ExecuteAsync(row);
        Assert.True(fs.Exists(dir + @"\b.wav")); // no change while the page reads
        gate.Set();
        await dup;
        fs.OnEnumerate = null;
        Assert.False(files.IsBusy);
    });

    [Fact]
    public Task Apply_waits_while_a_new_rename_preview_is_reading() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var dir = s.Locations.CurrentUserProfile + @"\Documents\RenP3";
        foreach (var n in new[] { "a.txt", "b.txt" })
        {
            fs.AddFile(dir + "\\" + n, 10);
        }

        var u = (UtilitiesViewModel)new ShellViewModel(s).Pages["utilities"];
        u.RenameFolder = dir;
        u.RenamePrefix = "x_";
        await u.PreviewRename();
        var entered = new TaskCompletionSource();
        using var gate = new ManualResetEventSlim(false);
        fs.OnEnumerate = p => { if (p.EndsWith("RenP3", StringComparison.OrdinalIgnoreCase)) { fs.OnEnumerate = null; entered.TrySetResult(); gate.Wait(10000); } };
        var pv = u.PreviewRename();
        await entered.Task;
        await u.ApplyRename();
        Assert.True(fs.Exists(dir + @"\a.txt")); // refused while the preview reads
        gate.Set();
        await pv;
        await u.ApplyRename();
        Assert.True(fs.Exists(dir + @"\x_a.txt") && fs.Exists(dir + @"\x_b.txt"));
    });

    [Fact]
    public Task A_folder_over_the_limit_is_finished_by_previewing_again() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var dir = s.Locations.CurrentUserProfile + @"\Pictures\Molte";
        for (var i = 0; i < 5100; i++)
        {
            fs.AddFile(dir + $@"\IMG_{i:D4}.jpg", 1);
        }

        var u = (UtilitiesViewModel)new ShellViewModel(s).Pages["utilities"];
        u.RenameFolder = dir;
        u.RenameFind = "IMG_";
        u.RenameReplace = "Foto_";
        await u.PreviewRename();
        await u.ApplyRename();
        await u.PreviewRename();
        Assert.Equal(100, u.RenamePreview.Count(r => r.Changes));
        await u.ApplyRename();
        Assert.Equal(0, fs.Enumerate(dir, false, CancellationToken.None).Count(e => e.Path.Contains("IMG_", StringComparison.Ordinal)));
    });

    [Fact]
    public Task Deleting_the_quarantine_after_an_undo_elsewhere_asks_nothing() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var shell = new ShellViewModel(s);
        var c = shell.Cleaner;
        await c.ScanAsync();
        c.Review();
        await c.Execute();
        Assert.NotEmpty(c.QuarantineItems);
        var h = (HistoryViewModel)shell.Pages["history"];
        await h.RefreshAsync();
        await h.UndoAsync(h.Rows.First(r => r.CanUndo));
        var before = d.Log.Count;
        await c.PurgeQuarantine();
        await c.RestoreAll();
        Assert.Equal(before, d.Log.Count); // no confirmation for files already back home
        Assert.Empty(c.QuarantineItems);
    });

    [Theory]
    [InlineData("x_", "")]
    [InlineData("", "_v2")]
    public Task A_prefix_or_suffix_over_the_limit_is_never_added_twice(string prefix, string suffix) => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var dir = s.Locations.CurrentUserProfile + @"\Pictures\Tantissime";
        for (var i = 0; i < 5100; i++)
        {
            fs.AddFile(dir + $@"\f{i:D4}.jpg", 1);
        }

        var u = (UtilitiesViewModel)new ShellViewModel(s).Pages["utilities"];
        u.RenameFolder = dir;
        u.RenamePrefix = prefix;
        u.RenameSuffix = suffix;
        for (var round = 0; round < 3; round++)
        {
            await u.PreviewRename();
            await u.ApplyRename();
        }

        var names = fs.Enumerate(dir, false, CancellationToken.None).Select(e => e.Path[(dir.Length + 1)..]).ToList();
        Assert.Equal(5100, names.Count);
        Assert.All(names, n => Assert.Equal(prefix + "f" + n.Substring(prefix.Length + 1, 4) + suffix + ".jpg", n));
    });

    [Fact]
    public Task Checking_for_updates_while_the_programs_load_says_to_wait() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var u = (UtilitiesViewModel)new ShellViewModel(s).Pages["utilities"];
        var load = u.LoadProgramsAsync();
        if (!load.IsCompleted)
        {
            await u.LoadUpgradesAsync();
            Assert.Equal(Loc.T("page.busy-wait"), u.UpdatesStatus);
        }

        await load;
        await u.LoadUpgradesAsync();
        Assert.NotEqual(Loc.T("page.busy-wait"), u.UpdatesStatus);
    });

    [Fact]
    public Task Another_folder_in_between_does_not_make_a_prefix_come_twice() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var a = s.Locations.CurrentUserProfile + @"\Pictures\A";
        var b = s.Locations.CurrentUserProfile + @"\Pictures\B";
        for (var i = 0; i < 5100; i++)
        {
            fs.AddFile(a + $@"\f{i:D4}.jpg", 1);
        }

        fs.AddFile(b + @"\one.jpg", 1);
        var u = (UtilitiesViewModel)new ShellViewModel(s).Pages["utilities"];
        u.RenamePrefix = "x_";
        u.RenameFolder = a;
        await u.PreviewRename();
        await u.ApplyRename();
        u.RenameFolder = b;
        await u.PreviewRename();
        await u.ApplyRename();
        u.RenameFolder = a;
        await u.PreviewRename();
        await u.ApplyRename();
        var names = fs.Enumerate(a, false, CancellationToken.None).Select(e => e.Path[(a.Length + 1)..]).ToList();
        Assert.All(names, n => Assert.StartsWith("x_f", n, StringComparison.Ordinal));
    });

    [Fact]
    public Task Numbering_goes_on_across_batches() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var dir = s.Locations.CurrentUserProfile + @"\Pictures\Num";
        for (var i = 0; i < 5100; i++)
        {
            fs.AddFile(dir + $@"\f{i:D4}.jpg", 1);
        }

        var u = (UtilitiesViewModel)new ShellViewModel(s).Pages["utilities"];
        u.RenameFolder = dir;
        u.RenameNumbering = true;
        await u.PreviewRename();
        await u.ApplyRename();
        await u.PreviewRename();
        await u.ApplyRename();
        var names = fs.Enumerate(dir, false, CancellationToken.None).Select(e => WindowsPathName(e.Path)).ToList();
        var numbers = names.Select(n => System.Text.RegularExpressions.Regex.Match(n, @"(\d+)\.jpg$").Groups[1].Value).ToList();
        Assert.Equal(5100, numbers.Distinct().Count());
    });

    private static string WindowsPathName(string p) => p[(p.LastIndexOf('\\') + 1)..];
}
