using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Presentation.Demo;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;
using VoltMachyne.Titan.Presentation.ViewModels;
using Xunit;

namespace VoltMachyne.Titan.Presentation.Tests;

public sealed class TrayViewModelTests
{
    private sealed class FakeDrives : IDriveSource
    {
        public List<DriveEntry> Fixed { get; } =
        [
            new(@"C:\", "Sistema", "fixed", 500L << 30, 40L << 30, true),
            new(@"D:\", "Dati", "fixed", 1000L << 30, 500L << 30, true),
            new(@"E:\", "USB", "removable", 0, 0, false),
        ];

        public List<DriveEntry> Network { get; } = [new(@"Z:\", "NAS", "network", 2000L << 30, 1000L << 30, true)];

        public int Calls { get; private set; }

        public IReadOnlyList<DriveEntry> List(bool includeNetwork)
        {
            Calls++;
            return includeNetwork ? [.. Fixed, .. Network] : Fixed;
        }
    }

    private static (TrayViewModel Vm, TitanServices S, ShellViewModel Shell, FakeDrives Drives, ScriptedDialogService D) Make(AppSettings? settings = null)
    {
        Loc.Instance.Language = "it";
        var d = new ScriptedDialogService { Answer = true };
        var drives = new FakeDrives();
        var s = DemoServices.Create(d, new InMemorySettingsStore(settings ?? new AppSettings { Language = "it" })) with { Drives = drives };
        var shell = new ShellViewModel(s);
        shell.Tick();
        return (new TrayViewModel(s, shell), s, shell, drives, d);
    }

    [Fact]
    public Task Panel_shows_measured_values_and_marks_demo_data() => UiThread.RunAsync(async () =>
    {
            var (vm, _, shell, _, _) = Make();
            shell.Tick();
            await vm.RefreshAsync();
            Assert.True(vm.IsDemo);
            Assert.NotEqual("—", vm.CpuText);
            Assert.NotEqual("—", vm.RamText);
            Assert.Contains("↑", vm.NetText, StringComparison.Ordinal);
            Assert.NotEmpty(vm.CpuHistory);
            Assert.Equal(Loc.T("tray.never"), vm.LastCleanupText);
            Assert.Contains("0 B", vm.QuarantineText, StringComparison.Ordinal);
    });

    [Fact]
    public Task Drive_selector_lists_all_drives_remembers_the_choice_and_warns_under_10_percent() => UiThread.RunAsync(async () =>
    {
            var (vm, s, _, _, _) = Make();
            await vm.RefreshDrivesAsync();
            Assert.Equal(3, vm.Drives.Count);
            vm.SelectedDrive = vm.Drives.Single(d => d.Name == @"C:\");
            Assert.True(vm.DriveLow);
            Assert.Equal(Loc.T("tray.drive-low"), vm.DriveWarningText);
            vm.SelectedDrive = vm.Drives.Single(d => d.Name == @"D:\");
            Assert.False(vm.DriveLow);
            Assert.Equal(@"D:\", s.Settings.Current.TrayDrive);

            // Remembered by a new panel (next start).
            var again = new TrayViewModel(s, new ShellViewModel(s));
            await again.RefreshDrivesAsync();
            Assert.Equal(@"D:\", again.SelectedDrive?.Name);
    });

    [Fact]
    public Task A_drive_that_does_not_answer_is_shown_as_not_available() => UiThread.RunAsync(async () =>
    {
            var (vm, _, _, _, _) = Make(new AppSettings { Language = "it", TrayDrive = @"E:\" });
            await vm.RefreshDrivesAsync();
            Assert.Equal(Loc.T("tray.not-available"), vm.DriveText);
            Assert.Contains(Loc.T("tray.not-available"), vm.Drives.Single(d => d.Name == @"E:\").Display, StringComparison.Ordinal);
            Assert.False(vm.DriveLow);
    });

    [Fact]
    public Task Network_drives_only_when_enabled_and_the_list_follows_device_changes() => UiThread.RunAsync(async () =>
    {
            var (vm, _, _, drives, _) = Make();
            await vm.RefreshDrivesAsync();
            Assert.DoesNotContain(vm.Drives, d => d.Name == @"Z:\");
            vm.IncludeNetworkDrives = true;
            await vm.RefreshDrivesAsync();
            Assert.Contains(vm.Drives, d => d.Name == @"Z:\");

            // A USB stick plugged in (WM_DEVICECHANGE → refresh).
            drives.Fixed.Add(new(@"F:\", "Chiavetta", "removable", 64L << 30, 60L << 30, true));
            await vm.RefreshDrivesAsync();
            Assert.Contains(vm.Drives, d => d.Name == @"F:\");
    });

    [Fact]
    public void Tray_buttons_never_modify_the_pc_and_only_open_the_main_window()
    {
        var (vm, s, _, _, d) = Make(new AppSettings { Language = "it", Mode = AppMode.Advanced });
        var opened = new List<string?>();
        var exited = 0;
        vm.ShowMain = opened.Add;
        vm.ExitApp = () => exited++;
        vm.OpenCommand.Execute(null);
        vm.AnalyzeCleaningCommand.Execute(null);
        vm.OpenSettingsCommand.Execute(null);
        vm.ExitCommand.Execute(null);
        Assert.Equal([null, "cleaning:scan", "settings"], opened);
        Assert.Equal(1, exited);
        Assert.Empty(s.Quarantine.Items);
        Assert.DoesNotContain(d.Log, l => l.StartsWith("confirm:", StringComparison.Ordinal));
    }

    [Fact]
    public void Pause_and_studio_mode_toggle_only_titans_own_settings()
    {
        var (vm, s, _, _, _) = Make();
        Assert.False(vm.IsPaused);
        vm.TogglePause();
        Assert.True(s.Governor.LastPauseReason.HasFlag(PauseReason.User));
        vm.TogglePause();
        Assert.False(s.Governor.LastPauseReason.HasFlag(PauseReason.User));
        var before = vm.StudioOn;
        vm.ToggleStudio();
        Assert.Equal(!before, s.Settings.Current.PauseOnDaw);
        Assert.Equal(!before, s.Governor.EnabledPauseReasons.HasFlag(PauseReason.DawRunning));
    }

    private sealed class Daw : IActivityMonitor
    {
        public PauseReason Now { get; set; } = PauseReason.DawRunning;

        public PauseReason CurrentConditions() => Now;
    }

    [Fact]
    public void Pausing_while_a_music_program_pauses_analysis_is_the_users_own_choice_and_resuming_works()
    {
        var (_, s0, _, _, _) = Make(new AppSettings { Language = "it", PauseOnDaw = true });
        var daw = new Daw();
        var s = s0 with { Governor = new ResourceGovernor(daw) { EnabledPauseReasons = s0.Settings.Current.EnabledPauseReasons } };
        var vm = new TrayViewModel(s, new ShellViewModel(s));
        s.Governor.Evaluate();
        Assert.True(vm.IsPaused);      // automatic: a music program is open
        Assert.False(vm.UserPaused);   // the menu offers «Pausa analisi», not «Riprendi»
        vm.TogglePause();
        Assert.True(vm.UserPaused);
        vm.TogglePause();
        Assert.False(vm.UserPaused);
        daw.Now = PauseReason.None;    // the music program closes
        s.Governor.Evaluate();
        Assert.False(vm.IsPaused);     // nothing left paused by the menu
    }

    [Fact]
    public void Security_summary_never_claims_protection_it_cannot_see()
    {
        Loc.Instance.Language = "it";
        Assert.Equal(Loc.T("tray.not-available"), TrayViewModel.SecuritySummary(new SecurityStatus(null, "security.unavailable", null, null, null, [], null)));
        Assert.Equal(Loc.T("tray.security-off"), TrayViewModel.SecuritySummary(new SecurityStatus([new AntivirusProduct("X", false, true)], null, null, null, null, [], null)));
        Assert.Contains("Defender", TrayViewModel.SecuritySummary(new SecurityStatus(null, null, true, true, null, [], null)), StringComparison.Ordinal);
    }

    [Fact]
    public void Close_with_x_defaults_to_tray_and_autostart_defaults_off()
    {
        var settings = new AppSettings();
        Assert.True(settings.CloseToTray);
        Assert.False(settings.TrayNetworkDrives);
        var (_, s, _, _, _) = Make();
        var vm = new SettingsViewModel(s);
        Assert.False(vm.StartWithWindows);
        Assert.True(vm.CloseBehavior.Value);
        vm.StartWithWindows = true;
        Assert.True(s.Autostart.IsEnabled);
        vm.StartWithWindows = false;
        Assert.False(s.Autostart.IsEnabled);
        vm.CloseBehavior = vm.CloseChoices.Single(c => !c.Value);
        Assert.False(s.Settings.Current.CloseToTray);
    }

    [Fact]
    public Task The_last_cleanup_stays_known_after_many_other_log_entries() => UiThread.RunAsync(async () =>
    {
        var (vm, s, shell, _, _) = Make();
        await shell.Cleaner.ScanAsync();
        shell.Cleaner.Review();
        await shell.Cleaner.Execute();
        for (var i = 0; i < 501; i++)
        {
            s.Audit.Write("other", "noise", "ok");
        }

        await vm.RefreshAsync();
        Assert.NotEqual(Loc.T("tray.never"), vm.LastCleanupText);
        Assert.Equal(Format.Date(s.Settings.Current.LastCleanupUtc!.Value), vm.LastCleanupText);
    });
}
