using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Presentation.Demo;
using VoltMachyne.Titan.Presentation.Services;
using VoltMachyne.Titan.Presentation.ViewModels;
using Xunit;

namespace VoltMachyne.Titan.Presentation.Tests;

public sealed class PluginsViewModelTests
{
    private static (PluginsViewModel Vm, TitanServices S, ScriptedDialogService D) Make(AppMode mode)
    {
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, new InMemorySettingsStore(new AppSettings { Mode = mode, Language = "it" }), mode);
        return (new PluginsViewModel(s), s, d);
    }

    [Fact]
    public async Task Page_lists_demo_plugins_and_arc_is_protected()
    {
        var (vm, _, _) = Make(AppMode.Simple);
        await vm.ActivateAsync();
        Assert.Equal(2, vm.Plugins.Count);
        Assert.True(vm.Plugins.Single(p => p.Name == "ARC System 3").IsProtected);
        Assert.Equal("IK Multimedia", vm.Plugins.Single(p => p.Name == "ARC System 3").Vendor);
        Assert.False(vm.Plugins.Single(p => p.Name == "Demo Synth").IsProtected);
        Assert.Equal("64 bit", vm.Plugins.Single(p => p.Name == "Demo Synth").BitsText);
        vm.Filter = "synth";
        Assert.Single(vm.Plugins);
    }

    [Fact]
    public async Task A_plugin_restore_that_rolled_back_is_never_called_restored()
    {
        Localization.Loc.Instance.Language = "it";
        var (vm, s, _) = Make(AppMode.Advanced);
        await vm.ActivateAsync();
        await vm.Remove(vm.Plugins.Single(p => p.Name == "Demo Synth"));
        var q = Assert.Single(vm.Quarantined);
        Assert.True(s.Running.StopAndWait(TimeSpan.Zero)); // everything is being stopped (TITAN closing)
        await vm.RestoreQuarantined(q);
        Assert.Equal(Localization.Loc.F("plugins.restore-kept", q.Name), vm.Status.Split('\n')[0]);
        Assert.Single(vm.Quarantined);                      // still all in the quarantine
    }

    [Fact]
    public async Task A_music_program_opened_during_a_restore_is_told_with_the_files_already_back()
    {
        Localization.Loc.Instance.Language = "it";
        Func<bool> dawOpen = () => false;
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, new InMemorySettingsStore(new AppSettings { Mode = AppMode.Advanced, Language = "it" }), AppMode.Advanced,
            runningDaws: () => dawOpen() ? ["Ableton Live"] : []);
        var vm = new PluginsViewModel(s);
        await vm.ActivateAsync();
        await vm.Remove(vm.Plugins.Single(p => p.Name == "Demo Synth"));
        var q = Assert.Single(vm.Quarantined);
        Assert.True(q.Items.Count >= 2);
        dawOpen = () => s.FileSystem.Probe(q.Items[0].OriginalPath) is not null; // opens once the first file is back
        await vm.RestoreQuarantined(q);
        var back = q.Items.Count(i => s.FileSystem.Probe(i.OriginalPath) is not null);
        Assert.Equal(1, back); // the first file is back and could not go into the quarantine again
        Assert.StartsWith(Localization.Loc.F("plugins.restore-half", q.Name, back).Split(':')[0], vm.Status, StringComparison.Ordinal);
        Assert.Contains(q.Items[0].OriginalPath, vm.Status, StringComparison.Ordinal);
    }

    [Fact]
    public void Entries_typed_by_hand_that_protect_nothing_are_shown_in_settings()
    {
        Localization.Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, new InMemorySettingsStore(new AppSettings { PathExclusions = ["\\\\NAS\\Musica", "path:C:\\Users\\Demo\\Music"] }), AppMode.Advanced);
        var vm = new SettingsViewModel(s);
        Assert.True(vm.HasUnreadExclusions);
        Assert.Contains(@"\\NAS\Musica", vm.UnreadExclusionsText, StringComparison.Ordinal);
        Assert.DoesNotContain(@"Users\Demo\Music", vm.UnreadExclusionsText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_plugin_goes_to_quarantine_only_after_confirmation_and_ARC_never()
    {
        var (vm, s, d) = Make(AppMode.Simple);
        await vm.ActivateAsync();
        await vm.Remove(vm.Plugins.Single(p => p.Name == "ARC System 3"));
        Assert.Empty(s.Quarantine.Items); // ARC is always protected, in every mode
        await vm.Remove(vm.Plugins.Single(p => p.Name == "Demo Synth"));
        Assert.Contains(d.Log, l => l.StartsWith("confirm:", StringComparison.Ordinal));
        Assert.Equal(2, s.Quarantine.Items.Count); // recoverable: the quarantine, never deleted
    }

    [Fact]
    public async Task Advanced_mode_moves_the_bundle_to_quarantine_after_confirmation_and_refuses_arc()
    {
        var (vm, s, d) = Make(AppMode.Advanced);
        await vm.ActivateAsync();
        await vm.Remove(vm.Plugins.Single(p => p.Name == "ARC System 3"));
        Assert.Empty(s.Quarantine.Items);

        var synth = vm.Plugins.Single(p => p.Name == "Demo Synth");
        await vm.Remove(synth);
        Assert.Contains(d.Log, l => l.StartsWith("confirm:", StringComparison.Ordinal));
        Assert.Equal(2, s.Quarantine.Items.Count);
        Assert.False(((InMemoryFileSystem)s.FileSystem).Exists(synth.Path));
        Assert.DoesNotContain(vm.Plugins, p => p.Name == "Demo Synth");
    }

    [Fact]
    public async Task Declining_the_confirmation_changes_nothing()
    {
        var (vm, s, d) = Make(AppMode.Advanced);
        d.Answer = false;
        await vm.ActivateAsync();
        await vm.Remove(vm.Plugins.Single(p => p.Name == "Demo Synth"));
        Assert.Empty(s.Quarantine.Items);
        Assert.Equal(2, vm.PendingFiles.Count);
    }

    [Fact]
    public async Task User_protection_blocks_removal_and_export_writes_every_row()
    {
        var (vm, s, d) = Make(AppMode.Advanced);
        await vm.ActivateAsync();
        var synth = vm.Plugins.Single(p => p.Name == "Demo Synth");
        vm.Protect(synth);
        Assert.True(synth.IsProtected);
        await vm.Remove(synth);
        Assert.Empty(s.Quarantine.Items);
        await vm.ExportCsv();
        Assert.Equal(3, d.Saved["plugin-audio.csv"].Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        vm.Unprotect(synth);
        Assert.False(synth.IsProtected);
    }

    [Fact]
    public Task Remove_then_restore_from_the_plugin_page_puts_every_file_back() => UiThread.RunAsync(async () =>
    {
        var (vm, s, d) = Make(AppMode.Advanced);
        await vm.ActivateAsync();
        var synth = vm.Plugins.Single(p => p.Name == "Demo Synth");
        var fs = (InMemoryFileSystem)s.FileSystem;
        await vm.Remove(synth);
        Assert.False(fs.Exists(synth.Path));
        var q = Assert.Single(vm.Quarantined);
        Assert.Equal("Demo Synth", q.Name);
        Assert.Equal(synth.Path, q.OriginalPath);
        await vm.RestoreQuarantined(q);
        Assert.True(fs.Exists(synth.Path));
        Assert.Empty(vm.Quarantined);
        Assert.Empty(s.Quarantine.Items);
    });

    [Fact]
    public Task Copy_path_details_and_html_export() => UiThread.RunAsync(async () =>
    {
        var (vm, _, d) = Make(AppMode.Simple);
        await vm.ActivateAsync();
        var synth = vm.Plugins.Single(p => p.Name == "Demo Synth");
        vm.Selected = synth;
        vm.CopyPath(null);
        Assert.Equal(synth.Path, Assert.Single(d.Copied));
        Assert.Contains(synth.Path, vm.Status, StringComparison.Ordinal);
        Assert.Contains("VST3", synth.DetailText, StringComparison.Ordinal);
        Assert.Contains(synth.KindText, synth.DetailText, StringComparison.Ordinal);
        Assert.Contains(synth.FolderText, synth.DetailText, StringComparison.Ordinal);
        Assert.False(synth.HasDuplicates);
        await vm.ExportHtml();
        var html = d.Saved["plugin-audio.html"];
        Assert.Contains("Demo Synth", html, StringComparison.Ordinal);
        Assert.Contains("ARC System 3", html, StringComparison.Ordinal);
    });

    [Fact]
    public Task Sorting_and_filters_apply_to_the_whole_list() => UiThread.RunAsync(async () =>
    {
        var (vm, _, _) = Make(AppMode.Simple);
        await vm.ActivateAsync();
        Assert.Equal("ARC System 3", vm.Plugins[0].Name); // default: name, A→Z
        vm.Sort("name"); // the active column again: reverse
        Assert.True(vm.SortDescending);
        Assert.Equal("Demo Synth", vm.Plugins[0].Name);
        vm.Sort("not-a-column");
        Assert.Equal("name", vm.SortBy);
        vm.SortChoice = vm.SortChoices.Single(c => c.Value == "vendor");
        Assert.Equal("vendor", vm.SortBy);
        Assert.Contains("IK Multimedia", vm.Vendors);
        vm.VendorFilter = "IK Multimedia";
        Assert.Equal("ARC System 3", Assert.Single(vm.Plugins).Name);
        vm.VendorFilter = "*";
        Assert.Equal(2, vm.Plugins.Count);
        Assert.True(vm.PluginFolders.Count >= 2);
        vm.FolderFilter = vm.PluginFolders[1];
        Assert.All(vm.Plugins, p => Assert.Equal(vm.PluginFolders[1], p.FolderText, ignoreCase: true));
        vm.FolderFilter = "*";
        vm.GroupByFolder = true;
        Assert.Equal(2, vm.Plugins.Count);
    });

    [Fact]
    public async Task Removing_several_at_once_leaves_out_the_protected_one_and_names_it()
    {
        var (vm, s, d) = Make(AppMode.Advanced);
        await vm.ActivateAsync();
        var synth = vm.Plugins.Single(p => p.Name == "Demo Synth");
        await vm.RemoveSelected(vm.Plugins.ToList());
        var summary = d.Summaries[^1];
        Assert.Contains("ARC System 3", summary, StringComparison.Ordinal); // named as left out
        Assert.Contains("Demo Synth", summary, StringComparison.Ordinal);
        Assert.Equal(2, s.Quarantine.Items.Count); // the synth's two files only
        Assert.All(s.Quarantine.Items, q => Assert.StartsWith(synth.Path, q.OriginalPath, StringComparison.OrdinalIgnoreCase));
        Assert.Single(vm.Plugins);
    }

    [Fact]
    public async Task Removing_several_at_once_asks_once_and_declining_moves_nothing()
    {
        var (vm, s, d) = Make(AppMode.Advanced);
        d.Answer = false;
        await vm.ActivateAsync();
        await vm.RemoveSelected(vm.Plugins.ToList());
        Assert.Single(d.Log, l => l.StartsWith("confirm:", StringComparison.Ordinal));
        Assert.Empty(s.Quarantine.Items);
    }
}
