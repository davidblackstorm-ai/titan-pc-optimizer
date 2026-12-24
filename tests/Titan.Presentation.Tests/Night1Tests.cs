using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Presentation.Demo;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;
using VoltMachyne.Titan.Presentation.ViewModels;
using Xunit;

namespace VoltMachyne.Titan.Presentation.Tests;

/// <summary>Files page: «Per tipo», the 100 largest files, live progress, duplicates to quarantine.</summary>
public sealed class Night1FilesTests
{
    [Fact]
    public Task The_analysis_shows_space_by_type_and_the_100_largest_files() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var s = DemoServices.Create(new ScriptedDialogService { Answer = true }, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var dir = s.Locations.CurrentUserProfile + @"\Documents\Tanti";
        for (var i = 0; i < 150; i++)
        {
            fs.AddFile(dir + @"\foto" + i + ".jpg", 1000 + i);
        }

        fs.AddFile(dir + @"\film.mp4", 900_000);
        var files = (FilesViewModel)new ShellViewModel(s).Pages["files"];
        files.Folder = dir;
        await files.AnalyzeAsync();
        Assert.Equal(FilesViewModel.LargestCount, files.Largest.Count);
        Assert.Equal(dir + @"\film.mp4", files.Largest[0].Path);
        var video = Assert.Single(files.CategoryRows, r => r.Name == "Video");
        var pics = Assert.Single(files.CategoryRows, r => r.Name == "Immagini");
        Assert.Equal(150, pics.Files);
        Assert.True(video.Percent > pics.Percent);
        Assert.InRange(files.CategoryRows.Sum(r => r.Percent), 99.5, 100.5);
        Assert.Equal(string.Empty, files.ProgressText);
    });

    [Fact]
    public Task Chosen_duplicate_groups_go_to_quarantine_and_the_kept_copy_stays() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var s = DemoServices.Create(new ScriptedDialogService { Answer = true }, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var dir = s.Locations.CurrentUserProfile + @"\Documents\DupQ";
        var content = Enumerable.Range(0, 4096).Select(i => (byte)(i % 251)).ToArray();
        foreach (var n in new[] { "a.wav", "b.wav", "c.wav" })
        {
            fs.AddFile(dir + "\\" + n, content.Length);
            fs.SetContent(dir + "\\" + n, content);
        }

        var files = (FilesViewModel)new ShellViewModel(s).Pages["files"];
        files.Folder = dir;
        files.MinSizeKb = 1;
        await files.FindDuplicatesAsync();
        var g = Assert.Single(files.Groups);
        g.IsSelected = true;
        var keep = g.Keep!;
        await files.QuarantineSelectedGroupsCommand.ExecuteAsync(null);
        Assert.True(fs.Exists(keep));
        Assert.Equal(1, new[] { "a.wav", "b.wav", "c.wav" }.Count(n => fs.Exists(dir + "\\" + n)));
        Assert.Equal(2, s.Quarantine.Items.Count(q => q.OriginalPath.StartsWith(dir, StringComparison.OrdinalIgnoreCase)));
    });

    [Fact]
    public Task Throttled_progress_shows_the_last_value_and_not_every_one() => UiThread.RunAsync(async () =>
    {
        var shown = new List<int>();
        var p = new ThrottledProgress<int>(shown.Add, TimeSpan.FromMilliseconds(100));
        await Task.Run(() =>
        {
            for (var i = 1; i <= 100_000; i++)
            {
                ((IProgress<int>)p).Report(i);
            }
        });
        await Task.Delay(50);
        Assert.InRange(shown.Count, 1, 20);
        Assert.All(shown, v => Assert.InRange(v, 1, 100_000));
    });
}

public sealed class Night1QuarantineTests
{
    [Theory]
    [InlineData("it")]
    [InlineData("en")]
    public void Every_quarantine_source_has_a_reason_in_words(string lang)
    {
        Loc.Instance.Language = lang;
        Assert.Equal(Loc.T("quarantine.why-plugin"), QuarantineReason.Text("plugins"));
        Assert.Equal(Loc.T("quarantine.why-user"), QuarantineReason.Text("items"));
        Assert.Equal(Loc.T("quarantine.why-user"), QuarantineReason.Text(null));
        foreach (var r in VoltMachyne.Titan.Core.Cleaning.CleanerRuleSet.LoadEmbedded().Rules)
        {
            var t = QuarantineReason.Text(r.Id);
            Assert.Contains(r.Name.Get(lang), t, StringComparison.Ordinal);
            Assert.DoesNotContain("⟦", t, StringComparison.Ordinal);
        }
    }
}

public sealed class Night1ExclusionTests
{
    [Fact]
    public Task A_folder_or_file_type_typed_in_settings_is_never_touched_again() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var s = DemoServices.Create(new ScriptedDialogService { Answer = true }, null, AppMode.Advanced);
        var shell = new ShellViewModel(s);
        var set = (SettingsViewModel)shell.Pages["settings"];
        var dir = s.Locations.CurrentUserProfile + @"\Music\Progetti";
        set.NewExclusion = dir;
        set.AddExclusion();
        Assert.Equal(Loc.T("settings.exclusion-added"), set.Status);
        Assert.Equal(string.Empty, set.NewExclusion);
        set.NewExclusion = "*.als";
        set.AddExclusion();
        set.NewExclusion = dir;
        set.AddExclusion();
        Assert.Equal(Loc.T("settings.exclusion-already"), set.Status);
        set.NewExclusion = "non è un percorso";
        set.AddExclusion();
        Assert.Equal(Loc.T("settings.exclusion-not-understood"), set.Status);
        Assert.Equal(2, set.ExclusionRules.Count);

        var fs = (InMemoryFileSystem)s.FileSystem;
        fs.AddFile(dir + @"\brano.wav", 10);
        fs.AddFile(s.Locations.CurrentUserProfile + @"\Documents\set.als", 10);
        var files = (FilesViewModel)shell.Pages["files"];
        await files.QuarantineItemCommand.ExecuteAsync(new[] { dir + @"\brano.wav", s.Locations.CurrentUserProfile + @"\Documents\set.als" });
        Assert.True(fs.Exists(dir + @"\brano.wav"));
        Assert.True(fs.Exists(s.Locations.CurrentUserProfile + @"\Documents\set.als"));
        await Task.CompletedTask;
    });
}

public sealed class Night1MenuTests
{
    [Fact]
    public Task The_row_menu_copies_path_and_name_and_opens_the_windows_properties() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var path = s.Locations.CurrentUserProfile + @"\Documents\nota.txt";
        fs.AddFile(path, 10);
        var files = (FilesViewModel)new ShellViewModel(s).Pages["files"];
        files.CopyItemPath(path);
        Assert.Equal(path, d.Copied[^1]);
        files.CopyItemName(path);
        Assert.Equal("nota.txt", d.Copied[^1]);
        await files.ItemPropertiesCommand.ExecuteAsync(path);
        Assert.Contains(("properties", path), ((VoltMachyne.Titan.Core.Items.RecordingShellLauncher)s.Shell).Calls);
        await files.ItemPropertiesCommand.ExecuteAsync(@"\\server\share\x.txt");
        Assert.DoesNotContain(((VoltMachyne.Titan.Core.Items.RecordingShellLauncher)s.Shell).Calls, c => c.Path.StartsWith(@"\\", StringComparison.Ordinal));
    });
}

public sealed class Night1ProgramsTests
{
    [Theory]
    [InlineData("20240315", "it", "15/03/2024")]
    [InlineData("2024-03-15", "en", "3/15/2024")]
    [InlineData("", "it", "—")]
    [InlineData("ieri", "it", "—")]
    [InlineData("19700101", "it", "—")]
    public void Install_dates_are_shown_in_the_language_or_not_at_all(string raw, string lang, string expected)
    {
        Loc.Instance.Language = lang;
        Assert.Equal(expected, Format.InstallDate(raw));
    }

    [Fact]
    public Task Open_folder_shows_the_install_folder_and_explains_when_there_is_none() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var s = DemoServices.Create(new ScriptedDialogService { Answer = true }, null, AppMode.Advanced);
        var u = (UtilitiesViewModel)new ShellViewModel(s).Pages["utilities"];
        var dir = @"C:\Program Files\Demo App";
        await u.OpenInstallFolderCommand.ExecuteAsync(new VoltMachyne.Titan.Core.SystemInfo.InstalledProgram("x", "Demo", null, null, null, null, null, null, VoltMachyne.Titan.Core.SystemInfo.StartupScope.AllUsers, false, dir));
        Assert.Contains(("reveal", dir), ((VoltMachyne.Titan.Core.Items.RecordingShellLauncher)s.Shell).Calls);
        await u.OpenInstallFolderCommand.ExecuteAsync(new VoltMachyne.Titan.Core.SystemInfo.InstalledProgram("y", "Senza", null, null, null, null, null, null, VoltMachyne.Titan.Core.SystemInfo.StartupScope.AllUsers, false));
        Assert.Equal(Loc.T("utilities.no-install-folder"), u.Status);
    });
}

public sealed class Night2StartupTests
{
    [Fact]
    public Task A_logon_task_is_listed_with_where_it_is_and_switched_off_and_back_from_the_history() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var s = DemoServices.Create(new ScriptedDialogService { Answer = true }, null, AppMode.Advanced);
        var shell = new ShellViewModel(s);
        var perf = (PerformanceViewModel)shell.Pages["performance"];
        await perf.RefreshCommand.ExecuteAsync(null);
        var task = Assert.Single(perf.Startup, r => r.Item.Kind == "task");
        Assert.Equal(Loc.F("startup.where-task", @"\Demo\Sync at sign-in"), task.LocationText);
        Assert.Equal(Loc.F("startup.where-run", "HKCU\\Run"), perf.Startup.First(r => r.Item.Name == "Chat App").LocationText);
        await perf.ToggleCommand.ExecuteAsync(task);
        Assert.False(s.Startup.List().Single(i => i.Kind == "task").Enabled);

        var history = (HistoryViewModel)shell.Pages["history"];
        await history.ActivateAsync();
        var row = history.Rows.First(r => r.Entry.Undo == VoltMachyne.Titan.Core.History.UndoKind.StartupBack);
        await history.UndoCommand.ExecuteAsync(row);
        Assert.True(s.Startup.List().Single(i => i.Kind == "task").Enabled);
    });
}

public sealed class Night2WingetTests
{
    private sealed class FakeWinget : VoltMachyne.Titan.Core.Updates.IWingetClient
    {
        public List<string> Upgraded { get; } = [];

        public Dictionary<string, int> Codes { get; } = [];

        public Action<string>? During { get; set; }

        public Task<IReadOnlyList<VoltMachyne.Titan.Core.Updates.WingetPackage>?> ListUpgradesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<VoltMachyne.Titan.Core.Updates.WingetPackage>?>(
            [
                new("Demo Browser", "Demo.Browser", "120.0", "121.0", "winget"),
                new("Demo Archiver", "Demo.Archiver", "23.01", "24.08", "winget"),
                new("Demo Editor", "Demo.Editor", "1.0", "1.1", "winget"),
                new("ARC System 4", "IKMultimedia.ARC4", "4.1", "4.2", "winget"),
            ]);

        public Task<int?> UpgradeAsync(string packageId, CancellationToken cancellationToken)
        {
            Upgraded.Add(packageId);
            During?.Invoke(packageId);
            return Task.FromResult<int?>(Codes.TryGetValue(packageId, out var c) ? c : 0);
        }
    }

    private static (UtilitiesViewModel U, FakeWinget W, ScriptedDialogService D, List<string> Daws, TitanServices S) Make()
    {
        Loc.Instance.Language = "it";
        var w = new FakeWinget();
        var d = new ScriptedDialogService { Answer = true };
        var daws = new List<string>();
        var s = DemoServices.Create(d, null, AppMode.Advanced) with { Winget = w, RunningDaws = () => daws };
        s.Settings.Save(s.Settings.Current with { ExperimentalFeatures = true });
        return (new UtilitiesViewModel(s), w, d, daws, s);
    }

    [Fact]
    public Task Chosen_updates_run_one_after_the_other_with_their_result_in_italian() => UiThread.RunAsync(async () =>
    {
        var (u, w, d, _, _) = Make();
        await u.LoadUpgradesAsync();
        Assert.Equal(4, u.Upgrades.Count);
        u.ChooseAllUpgrades();
        Assert.Equal(Loc.F("winget.chosen-count", 3), u.ChosenText); // the audio chain can't be chosen
        Assert.False(u.Upgrades.Single(r => r.Id == "IKMultimedia.ARC4").IsChosen);
        u.InvertChosenUpgrades();
        Assert.Equal(Loc.F("winget.chosen-count", 0), u.ChosenText);
        u.ChooseAllUpgrades();

        w.Codes["Demo.Archiver"] = unchecked((int)0x8A150101);
        w.Codes["Demo.Editor"] = unchecked((int)0x8A150109);
        await u.UpgradeChosenAsync();
        Assert.Single(d.Log); // one confirmation for the whole series
        Assert.Equal(["Demo.Browser", "Demo.Archiver", "Demo.Editor"], w.Upgraded);
        Assert.Equal(Loc.T("winget.code.ok"), u.Upgrades.Single(r => r.Id == "Demo.Browser").Result);
        Assert.Equal(Loc.T("winget.code.in-use"), u.Upgrades.Single(r => r.Id == "Demo.Archiver").Result);
        Assert.Equal(Loc.T("winget.code.restart-to-finish"), u.Upgrades.Single(r => r.Id == "Demo.Editor").Result);
        Assert.Equal(Loc.F("winget.finished", 2, 1), u.UpdatesStatus);
        Assert.True(u.Upgrades.Single(r => r.Id == "Demo.Archiver").IsChosen); // the failed one stays chosen, to try again
        Assert.DoesNotContain("IKMultimedia.ARC4", w.Upgraded);
    });

    [Fact]
    public Task Stop_waits_for_the_current_one_and_a_daw_opening_stops_the_series() => UiThread.RunAsync(async () =>
    {
        var (u, w, _, daws, _) = Make();
        await u.LoadUpgradesAsync();
        u.ChooseAllUpgrades();
        w.During = id => { if (id == "Demo.Browser") { u.StopUpgrades(); } };
        await u.UpgradeChosenAsync();
        Assert.Equal(["Demo.Browser"], w.Upgraded);
        Assert.Equal(Loc.F("winget.stopped", 1, 3), u.UpdatesStatus);

        w.Upgraded.Clear();
        w.During = id => daws.Add("Ableton Live");
        u.ChooseAllUpgrades();
        await u.UpgradeChosenAsync();
        Assert.Single(w.Upgraded);
        Assert.Equal(Loc.F("winget.daw-opened", "Ableton Live"), u.UpdatesStatus);
    });

    [Fact]
    public Task Nothing_starts_with_experimental_off_and_ignored_packages_stay_hidden_until_shown_again() => UiThread.RunAsync(async () =>
    {
        var (u, w, d, _, s) = Make();
        await u.LoadUpgradesAsync();
        u.IgnoreUpgrade(u.Upgrades.Single(r => r.Id == "Demo.Editor"));
        await u.LoadUpgradesAsync();
        Assert.DoesNotContain(u.Upgrades, r => r.Id == "Demo.Editor");
        Assert.Contains(Loc.F("winget.hidden-count", 1), u.UpdatesStatus, StringComparison.Ordinal);
        Assert.True(u.HasIgnored);

        s.Settings.Save(s.Settings.Current with { ExperimentalFeatures = false });
        u.ChooseAllUpgrades();
        await u.UpgradeChosenAsync();
        Assert.Empty(w.Upgraded);
        Assert.Empty(d.Log);

        await u.ShowIgnoredAgainAsync();
        Assert.Contains(u.Upgrades, r => r.Id == "Demo.Editor");
        Assert.False(u.HasIgnored);
    });

    [Theory]
    [InlineData(0, "ok")]
    [InlineData(unchecked((int)0x8A150105), "disk-full")]
    [InlineData(unchecked((int)0x8A15002B), "not-applicable")]
    [InlineData(1603, "other")]
    public void Exit_codes_have_a_text_in_both_languages(int code, string key)
    {
        Assert.Equal(key, VoltMachyne.Titan.Core.Updates.WingetCodes.KeyOf(code));
        Assert.True(Loc.Has("it", "winget.code." + key));
        Assert.True(Loc.Has("en", "winget.code." + key));
    }
}

public sealed class Night2MenuTests
{
    [Fact]
    public void Programs_and_processes_point_at_their_folder_or_file_for_the_row_menu()
    {
        var prog = new VoltMachyne.Titan.Core.SystemInfo.InstalledProgram("id", "App", "Maker", "1.0", null, null, "x", null, VoltMachyne.Titan.Core.SystemInfo.StartupScope.CurrentUser, false, @"C:\Program Files\App");
        Assert.Equal([@"C:\Program Files\App"], PageViewModel.PathsOf(prog));
        Assert.Empty(PageViewModel.PathsOf(prog with { InstallLocation = null }));
        var proc = new VoltMachyne.Titan.Core.SystemInfo.ProcessEntry(42, "app", 1, @"C:\Program Files\App\app.exe", null);
        Assert.Equal([@"C:\Program Files\App\app.exe"], PageViewModel.PathsOf(proc));
        Assert.Empty(PageViewModel.PathsOf(proc with { Path = null }));
    }
}

public sealed class Night2ReferenceTests
{
    [Fact]
    public Task Files_in_a_reference_folder_are_never_moved_even_when_their_group_is_chosen() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(d, null, AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var dir = s.Locations.CurrentUserProfile + @"\Documents\DupR";
        var content = Enumerable.Range(0, 4096).Select(i => (byte)(i % 249)).ToArray();
        foreach (var n in new[] { @"Archivio\a.wav", @"Archivio\b.wav", @"Altro\c.wav", @"Altro\d.wav" })
        {
            fs.AddFile(dir + "\\" + n, content.Length);
            fs.SetContent(dir + "\\" + n, content);
        }

        var files = (FilesViewModel)new ShellViewModel(s).Pages["files"];
        files.Folder = dir;
        files.MinSizeKb = 1;
        await files.FindDuplicatesAsync();
        var g = Assert.Single(files.Groups);
        d.Folder = dir + @"\Archivio";
        files.KeepInFolder();
        Assert.Single(files.ReferenceFolders);
        Assert.StartsWith(dir + @"\Archivio\", g.Keep!, StringComparison.OrdinalIgnoreCase);
        g.IsSelected = true;
        await files.QuarantineSelectedGroupsCommand.ExecuteAsync(null);
        Assert.True(fs.Exists(dir + @"\Archivio\a.wav"));
        Assert.True(fs.Exists(dir + @"\Archivio\b.wav")); // the second copy in the reference folder stays too
        Assert.False(fs.Exists(dir + @"\Altro\c.wav"));
        Assert.False(fs.Exists(dir + @"\Altro\d.wav"));

        files.RemoveReferenceFolder(files.ReferenceFolders[0]);
        Assert.Empty(files.ReferenceFolders);
    });

    [Fact]
    public void The_plan_leaves_out_every_file_under_a_reference_folder()
    {
        var id = default(VoltMachyne.Titan.Core.Safeguard.FileIdentity);
        var t = DateTime.UtcNow;
        var g = new VoltMachyne.Titan.Core.Duplicates.DuplicateGroup("h", 10,
            [new(@"C:\U\Ref\a", 10, t, id), new(@"C:\U\Ref\b", 10, t, id), new(@"C:\U\Refx\c", 10, t, id), new(@"C:\U\o\d", 10, t, id)], false);
        var plan = VoltMachyne.Titan.Core.Duplicates.DuplicateFinder.CreatePlan(@"C:\U", [(g, @"C:\U\Ref\a")], DateTimeOffset.UtcNow, [@"C:\U\Ref"]);
        Assert.Equal([@"C:\U\Refx\c", @"C:\U\o\d"], plan.Actions.Select(a => a.Target));
    }
}

public sealed class Night2LeftOutTests
{
    [Theory]
    [InlineData("it")]
    [InlineData("en")]
    public void Every_feature_left_out_of_1_1_0_has_a_reason_in_both_languages(string lang)
    {
        foreach (var k in SettingsViewModel.LeftOutKeys)
        {
            Assert.True(Loc.Has(lang, "v110.out." + k), k);
            Assert.True(Loc.Has(lang, "v110.out." + k + ".why"), k);
        }

        Loc.Instance.Language = lang;
        var s = DemoServices.Create(new ScriptedDialogService(), null, AppMode.Advanced);
        var settings = (SettingsViewModel)new ShellViewModel(s).Pages["settings"];
        Assert.Equal(SettingsViewModel.LeftOutKeys.Length, settings.LeftOut.Count);
        Assert.DoesNotContain(settings.LeftOut, t => t.Contains('⟦', StringComparison.Ordinal));
    }
}
