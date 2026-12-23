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
}
