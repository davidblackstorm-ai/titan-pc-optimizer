using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Core.Updates;
using VoltMachyne.Titan.Core.Sentinel;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Presentation.Demo;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;
using VoltMachyne.Titan.Presentation.ViewModels;
using Xunit;

namespace VoltMachyne.Titan.Presentation.Tests;

/// <summary>Checks required before a public release: safe defaults, first-run notice, every page loads, safe mode after crashes.</summary>
public sealed class ReleaseGateTests
{
    [Fact]
    public Task Defaults_are_the_most_conservative() => UiThread.RunAsync(async () =>
    {
        var s = new AppSettings();
        Assert.False(s.FirstRunCompleted);
        Assert.Null(s.PluginFolder);
        Assert.False(s.ExperimentalFeatures);

        // One interface: changes are possible, but opening every page and analysing changes nothing by itself.
        var services = DemoServices.Create(new ScriptedDialogService { Answer = true }, new InMemorySettingsStore(new AppSettings()));
        var shell = new ShellViewModel(services);
        foreach (var page in shell.Pages.Values)
        {
            await page.ActivateAsync();
        }

        await shell.Cleaner.ScanAsync();
        Assert.Empty(((VoltMachyne.Titan.Core.Demo.InMemoryFileSystem)services.FileSystem).Mutations);
        Assert.DoesNotContain(services.Audit.ReadRecent(1000), e => e.Event == "operation.start");
    });

    [Fact]
    public Task Experimental_changes_stay_off_until_turned_on_even_in_advanced_mode() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "it";
        Assert.False(new AppSettings().ExperimentalFeatures);
        var store = new InMemorySettingsStore(new AppSettings { Language = "it", Mode = AppMode.Advanced, FirstRunCompleted = true });
        var dialogs = new ScriptedDialogService { Answer = true };
        var shell = new ShellViewModel(DemoServices.Create(settings: store, dialogs: dialogs));
        var utilities = (UtilitiesViewModel)shell.Pages["utilities"];

        await shell.Cleaner.EmptyRecycleBin();
        Assert.Equal(Loc.T("experimental.reason"), shell.Cleaner.Status);
        await utilities.Upgrade(new WingetPackage("Demo Browser", "Demo.Browser", "120.0", "121.0", "winget"));
        Assert.Equal(Loc.T("experimental.reason"), utilities.UpdatesStatus);
        await utilities.Uninstall(new InstalledProgram("demo", "Demo", "Demo", "1.0", null, null, @"C:\Program Files\Demo\uninstall.exe", null, StartupScope.CurrentUser, false));
        Assert.Equal(Loc.T("experimental.reason"), utilities.Status);
        Assert.Empty(dialogs.Log);
        Assert.NotEmpty(shell.Cleaner.ExperimentalNote);

        // Turned on in Settings: the confirmation is asked (and the demo Recycle Bin refuses honestly).
        store.Save(store.Current with { ExperimentalFeatures = true });
        Assert.Empty(shell.Cleaner.ExperimentalNote);
        await shell.Cleaner.EmptyRecycleBin();
        Assert.NotEmpty(dialogs.Log);
        Assert.NotEqual(Loc.T("experimental.reason"), shell.Cleaner.Status);
    });

    [Fact]
    public void First_run_notice_shows_once_and_is_remembered()
    {
        // Italian on purpose (the app sets the language at start; other tests may have left English on).
        Loc.Instance.Language = "it";
        var store = new InMemorySettingsStore(new AppSettings { Language = "it" });
        var shell = new ShellViewModel(DemoServices.Create(settings: store));
        Assert.True(shell.ShowFirstRunNotice());
        Assert.True(shell.FirstRunVisible);
        Assert.Contains("quarantena", shell.FirstRunText, StringComparison.Ordinal);
        shell.DismissFirstRun();
        Assert.True(store.Current.FirstRunCompleted);
        Assert.False(new ShellViewModel(DemoServices.Create(settings: store)).ShowFirstRunNotice());
    }

    [Theory]
    [InlineData("it", AppMode.Simple)]
    [InlineData("en", AppMode.Simple)]
    [InlineData("it", AppMode.Advanced)]
    [InlineData("en", AppMode.Advanced)]
    public Task Every_page_loads_with_zero_unhandled_exceptions(string lang, AppMode mode) => UiThread.RunAsync(async () =>
    {
            var errors = new List<Exception>();
            void OnUnobserved(object? s, UnobservedTaskExceptionEventArgs e) => errors.Add(e.Exception);
            TaskScheduler.UnobservedTaskException += OnUnobserved;
            try
            {
                Loc.Instance.Language = lang;
                var shell = new ShellViewModel(DemoServices.Create(new ScriptedDialogService(), new InMemorySettingsStore(new AppSettings { Mode = mode, Language = lang }), mode));
                foreach (var (key, page) in shell.Pages)
                {
                    shell.NavigateTo(key);
                    await page.ActivateAsync();
                    page.RefreshTexts();
                    Assert.False(string.IsNullOrWhiteSpace(page.Title), key);
                    Assert.False(string.IsNullOrWhiteSpace(page.HelpText), key);
                    Assert.False(page.LoadFailed, key + ": " + page.UnavailableText);
                }

                await shell.TickAsync();
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            finally
            {
                TaskScheduler.UnobservedTaskException -= OnUnobserved;
                Loc.Instance.Language = "it";
            }

            Assert.Empty(errors);
    });

    [Fact]
    public void Safe_mode_kicks_in_after_repeated_crashes_and_blocks_every_change()
    {
        var dir = Path.Combine(Path.GetTempPath(), "titan-gate-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var state = Path.Combine(dir, "sentinel.json");
            new SentinelEngine(state).BeginSession(); // crash (session never ended)
            new SentinelEngine(state).BeginSession(); // crash again
            var sentinel = new SentinelEngine(state);
            sentinel.BeginSession();
            Assert.True(sentinel.InSafeMode);
            var store = new InMemorySettingsStore(new AppSettings { Mode = AppMode.Advanced });
            Assert.Equal(RefusalCodes.SafeMode, new ModificationGate(store, () => sentinel.InSafeMode, () => true).CheckModificationsAllowed());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
