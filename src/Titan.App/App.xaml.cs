using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using VoltMachyne.Titan.App.Infrastructure;
using VoltMachyne.Titan.App.Services;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;
using VoltMachyne.Titan.Presentation.ViewModels;

namespace VoltMachyne.Titan.App;

/// <summary>
/// Arguments: --demo (labelled sample data, in-memory files only), --safe-mode (analysis only),
/// --smoke-test &lt;file.json&gt; (opens every page read-only, writes timings and problems, exits),
/// --perf-probe &lt;folder&gt; &lt;file.json&gt; and --soak &lt;seconds&gt; &lt;folder&gt; &lt;file.json&gt; (CI measurements, read-only).
/// </summary>
public partial class App : Application
{
    private DispatcherTimer? _timer;
    private TitanServices? _services;
    private ShellViewModel? _shell;
    private UiWatchdog? _watchdog;

    /// <summary>Lets the uninstaller see that the app is open (and ask it to close) instead of leaving files behind.</summary>
    private Mutex? _runningMarker;

    /// <summary>One TITAN per user session: a second start shows the running one; "--exit" asks it to quit.</summary>
    private Mutex? _instance;
    private EventWaitHandle? _showSignal;
    private EventWaitHandle? _exitSignal;
    private RegisteredWaitHandle? _showWait;
    private RegisteredWaitHandle? _exitWait;
    private TrayController? _tray;
    private MainWindow? _window;
    private bool _exiting;

    private const string ShowSignalName = @"Local\VoltMachyneTitanEdition.Show";
    private const string ExitSignalName = @"Local\VoltMachyneTitanEdition.Exit";

    public static ThemeChoice ThemeSetting { get; private set; } = ThemeChoice.System;

    public static void ApplyTheme(ThemeChoice choice)
    {
        ThemeSetting = choice;
        if (Current is not null)
        {
            ThemeManager.Apply(Current.Resources, ThemeManager.Resolve(choice));
        }
    }

    /// <summary>
    /// On a PC with 1 or 2 cores, the window's thread (only that one) runs one step above normal priority, so a click is
    /// answered at once even while other programs at normal priority (antivirus, updates) hold the processor. Windows
    /// 10/11 gives a similar boost to the window in front; Windows Server does not (measured in CI: up to 475 ms of
    /// waiting with 1 core). The window's thread is idle almost all the time, and heavy work never runs on it (it runs
    /// below normal priority, see ResourceGovernor), so other programs are not slowed down. Never real-time priority.
    /// </summary>
    private static void RaiseWindowThreadOnWeakPcs()
    {
        if (Environment.ProcessorCount <= 2)
        {
            Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        }
    }

    /// <summary>True only on a GitHub Actions Windows runner (both variables are set by the runner for every step).</summary>
    internal static bool IsCiRunner() =>
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true"
        && Environment.GetEnvironmentVariable("RUNNER_OS") == "Windows"
        && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RUNNER_TEMP"));

    protected override void OnStartup(StartupEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnStartup(e);
        var started = Stopwatch.StartNew();
        RaiseWindowThreadOnWeakPcs();
        var args = e.Args;
        var demo = args.Contains("--demo");
        var smokeIndex = Array.IndexOf(args, "--smoke-test");
        var smokeFile = smokeIndex >= 0 && smokeIndex + 1 < args.Length ? args[smokeIndex + 1] : null;
        var probeIndex = Array.IndexOf(args, "--perf-probe");
        var soakIndex = Array.IndexOf(args, "--soak");
        var lowEndIndex = Array.IndexOf(args, "--lowend-probe");
        if (lowEndIndex >= 0 && !IsCiRunner())
        {
            // This probe cleans for real with every confirmation answered "yes": it exists only for the CI runner.
            // Started anywhere else (shortcut, Run box, another program) it does nothing at all.
            Shutdown(2);
            return;
        }

        var testMode = smokeFile is not null || probeIndex >= 0 || soakIndex >= 0 || lowEndIndex >= 0;
        var startInTray = args.Contains("--tray");
        if (!testMode && !ClaimSingleInstance(args.Contains("--exit")))
        {
            Shutdown(0);
            return;
        }

        _runningMarker = new Mutex(false, "VoltMachyneTitanEdition");

        // Never compete with what the user is doing: the whole app runs below normal priority.
        try
        {
            using var self = Process.GetCurrentProcess();
            self.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // keep the default priority if Windows refuses
        }
        // CI only (--lowend-probe, refused above unless on the runner): the cleanup confirmation is answered "yes" by the test.
        IDialogService dialogs = lowEndIndex >= 0 ? new ScriptedDialogService { Answer = true } : new WpfDialogService();
        _services = demo ? CompositionRoot.CreateDemo(dialogs) : CompositionRoot.Create(dialogs, args.Contains("--safe-mode"));
        _services.Sentinel.BeginSession();
        DispatcherUnhandledException += OnUnhandled;

        Loc.Instance.Language = Loc.Resolve(_services.Settings.Current.Language);
        ApplyTheme(_services.Settings.Current.Theme);
        _services.Settings.Changed += (_, s) => Dispatcher.Invoke(() =>
        {
            ApplyTheme(s.Theme);
            Loc.Instance.Language = Loc.Resolve(s.Language);
        });
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        _shell = new ShellViewModel(_services);
        var window = new MainWindow { DataContext = _shell };
        _window = window;
        MainWindow = window;
        _watchdog = new UiWatchdog(Dispatcher, _services.Sentinel, probeIndex >= 0 || soakIndex >= 0 || lowEndIndex >= 0 ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromSeconds(1));
        window.Closing += OnMainWindowClosing;
        window.Closed += (_, _) => ExitApp();
        window.IsVisibleChanged += (_, _) => UpdateSensorInterval();
        // The 1-core probe also sends real clicks to the notification-area panel, so it needs the icon.
        if (!testMode || lowEndIndex >= 0)
        {
            StartTray();
        }

        // "--tray" (Start with Windows): start hidden in the notification area, if Windows has one for this session.
        if (!(startInTray && _tray?.Icon.IsAdded == true))
        {
            window.Show();
        }

        // First sensor reading in the background (WMI can take seconds): the window never waits for it.
        _ = _shell.TickAsync();
        if (!testMode)
        {
            // After a crash or power loss: tell the user about interrupted operations and offer to roll them back.
            // Started hidden (with Windows): the questions wait for the first time the window is opened.
            _startupChecksPending = true;
            if (window.IsVisible)
            {
                QueueStartupChecks();
            }
        }

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = ResourceGovernor.SensorInterval(_services.Governor.Profile) };
        _services.Settings.Changed += (_, _) => Dispatcher.BeginInvoke(UpdateSensorInterval);
        UpdateSensorInterval();
        _timer.Tick += async (_, _) => await _shell.TickAsync();
        _timer.Start();

        if (smokeFile is not null)
        {
            _ = RunSmokeTestAsync(window, smokeFile, started.Elapsed);
        }
        else if (probeIndex >= 0 && probeIndex + 2 < args.Length)
        {
            _watchdog.ExplainSlowSamples = true;
            _ = RunAndExit(PerfProbe.RunProbeAsync(Dispatcher, _shell, _watchdog, args[probeIndex + 1], args[probeIndex + 2]));
        }
        else if (lowEndIndex >= 0 && lowEndIndex + 2 < args.Length)
        {
            _watchdog.ExplainSlowSamples = true;
            _ = RunAndExit(PerfProbe.RunLowEndAsync(Dispatcher, _shell, _watchdog, started, args[lowEndIndex + 1], args[lowEndIndex + 2], _tray));
        }
        else if (soakIndex >= 0 && soakIndex + 3 < args.Length)
        {
            var secs = int.Parse(args[soakIndex + 1], System.Globalization.CultureInfo.InvariantCulture);
            _ = RunAndExit(PerfProbe.RunSoakAsync(Dispatcher, _shell, _watchdog, args[soakIndex + 2], secs, args[soakIndex + 3]));
        }
    }

    private async Task RunAndExit(Task<bool> probe)
    {
        var ok = await probe;
        ExitWith(ok ? 0 : 1);
    }

    /// <summary>
    /// Sensors: every second (5 s on the very-low tier) while the window is open, every 2 s while only the tray panel
    /// is open, every 10 s while TITAN is hidden, so it stays well under 1% CPU in the background.
    /// </summary>
    private void UpdateSensorInterval()
    {
        if (_timer is null || _services is null)
        {
            return;
        }

        var interval = _window?.IsVisible == true ? ResourceGovernor.SensorInterval(_services.Settings.Current.Profile)
            : _tray?.IsFlyoutOpen == true ? TrayViewModel.OpenInterval
            : TrayViewModel.HiddenInterval;
        if (_timer.Interval != interval)
        {
            _timer.Interval = interval;
        }
    }

    private bool ClaimSingleInstance(bool exitRequest)
    {
        _instance = new Mutex(true, @"Local\VoltMachyneTitanEdition.Instance", out var first);
        if (!first || exitRequest)
        {
            using var signal = EventWaitHandle.TryOpenExisting(exitRequest ? ExitSignalName : ShowSignalName, out var h) ? h : null;
            signal?.Set();
            _instance.Dispose();
            _instance = null;
            return false;
        }

        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);
        _exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ExitSignalName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showSignal, (_, _) => Dispatcher.BeginInvoke(() => ShowMainWindow(null)), null, Timeout.Infinite, false);
        _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitSignal, (_, _) => Dispatcher.BeginInvoke(ExitApp), null, Timeout.Infinite, false);
        return true;
    }

    private void StartTray()
    {
        var vm = new TrayViewModel(_services!, _shell!) { ShowMain = ShowMainWindow, ExitApp = ExitApp };
        _tray = new TrayController(vm);
        _tray.CloseRequested += (_, _) => ExitApp();
        _tray.FlyoutVisibilityChanged += (_, _) => UpdateSensorInterval();
        _services!.Audit.Write("app", "tray", _tray.Icon.IsAdded ? "added" : "no-notification-area");
    }

    private void ShowMainWindow(string? target)
    {
        if (_window is null || _exiting)
        {
            return;
        }

        _tray?.HideFlyout();
        _window.Show();
        _window.EnsureOnScreen(); // the screen it was on may have been unplugged while it was hidden
        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }

        _window.Activate();
        if (_startupChecksPending)
        {
            QueueStartupChecks();
        }

        if (target is not null)
        {
            _shell?.Navigate(target);
        }
    }

    /// <summary>X hides TITAN in the notification area only when the user closed it and the tray icon really exists.</summary>
    private void OnMainWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exiting || _window is null || _services is null)
        {
            return;
        }

        var userClose = _window.ConsumeUserClose();
        if (userClose && _services.Settings.Current.CloseToTray && _tray?.Icon.IsAdded == true)
        {
            e.Cancel = true;
            _window.Hide();
            _tray.ShowHintOnce(() => _services.Settings.Current.TrayHintShown, () => _services.Settings.Save(_services.Settings.Current with { TrayHintShown = true }));
        }
    }

    /// <summary>Really exits: removes the tray icon first (no ghost icon), then shuts down.</summary>
    internal void ExitApp() => ExitWith(0);

    private void ExitWith(int code)
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        if (_services?.Running.Any == true)
        {
            // A plan is running: ask it to stop (a transactional plan rolls back whole) and exit once it has, never mid-plan.
            _ = ExitAfterRunningPlansAsync(code);
            return;
        }

        _tray?.Dispose();
        _tray = null;
        Shutdown(code);
    }

    private async Task ExitAfterRunningPlansAsync(int code)
    {
        _window?.Hide();
        await _services!.Running.StopAndWaitAsync(TimeSpan.FromSeconds(60));
        _tray?.Dispose();
        _tray = null;
        Shutdown(code);
    }

    /// <summary>
    /// Windows is logging off or shutting down. A running plan is asked to stop and roll back, and given up to 20 s (not
    /// counted as a hang); then TITAN closes with Windows, never holding the session. A plan still unfinished at that point
    /// is completed or undone from its journal at the next start (start-up recovery), as after a power cut.
    /// </summary>
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        if (_services?.Running.Any == true)
        {
            if (_watchdog is not null)
            {
                _watchdog.WaitingOnPurpose = true;
            }

            try
            {
                _services.Running.StopAndWait(TimeSpan.FromSeconds(20));
            }
            finally
            {
                if (_watchdog is not null)
                {
                    _watchdog.WaitingOnPurpose = false;
                }
            }

            // If the sign-out is cancelled (another program asked, the user pressed Cancel), TITAN keeps running and must
            // not stay unable to do anything: once it is clear that it goes on, new work is allowed again.
            var services = _services;
            var resume = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
            resume.Tick += (_, _) =>
            {
                resume.Stop();
                if (!_exiting)
                {
                    services.Running.Resume();
                }
            };
            resume.Start();
        }

        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _timer?.Stop();
        _tray?.Dispose();
        _showWait?.Unregister(null);
        _exitWait?.Unregister(null);
        _showSignal?.Dispose();
        _exitSignal?.Dispose();
        _instance?.Dispose();
        _watchdog?.Dispose();
        _runningMarker?.Dispose();
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _services?.Sentinel.EndSession();
        (_services?.Metrics as IDisposable)?.Dispose();
        base.OnExit(e);
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility)
        {
            Dispatcher.Invoke(() => ApplyTheme(ThemeSetting));
        }
    }

    private bool _startupChecksPending;

    private void QueueStartupChecks()
    {
        _startupChecksPending = false;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(async () =>
        {
            try
            {
                // First run: a short notice (read-only by default, confirmation before every change, quarantine).
                await _shell!.ShowFirstRunNoticeAsync();
                await _shell.HandleInterruptedOperations();
            }
#pragma warning disable CA1031 // never lost silently: logged, and the safe-mode banner shows
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _services?.Audit.TryWrite("app", "startup-checks", "error", detail: ex.GetType().FullName + ": " + ex.Message);
                if (_services is not null)
                {
                    _services.Sentinel.ForcedSafeMode = true;
                }
            }
        }));
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (_window is null && _services is not null && !_exiting)
        {
            // Start-up itself failed: never leave a hidden process holding the single-instance lock. Say it, then close.
            e.Handled = true;
            LastUnhandled = e.Exception;
            _services.Audit.TryWrite("app", "startup-failed", "error", detail: e.Exception.GetType().FullName + ": " + e.Exception.Message);
            try
            {
                new Services.InfoWindow(Loc.T("app.title"), Loc.T("app.startup-failed")).ShowDialog();
            }
            finally
            {
                ExitApp();
            }

            return;
        }

        _services?.Audit.TryWrite("app", "unhandled-exception", "error", detail: e.Exception.GetType().FullName + ": " + e.Exception.Message);
        if (_services is not null)
        {
            _services.Sentinel.ForcedSafeMode = true;
        }

        e.Handled = true;
        LastUnhandled = e.Exception;
        Console.Error.WriteLine("TITAN unhandled exception: " + e.Exception);

        // One message at a time: a message box pumps messages, and if the same layout error comes back while it is open,
        // showing another one inside it would recurse until the stack overflows. Without services (UI tests) nothing is shown.
        if (_services is null || _showingCrash)
        {
            return;
        }

        _showingCrash = true;
        try
        {
            new Services.InfoWindow(Loc.T("app.title"), Loc.T("app.crash")).ShowDialog();
        }
        finally
        {
            _showingCrash = false;
        }
    }

    private bool _showingCrash;

    /// <summary>The last error caught by the dispatcher (UI tests assert there is none).</summary>
    public static Exception? LastUnhandled { get; set; }

    private async Task RunSmokeTestAsync(MainWindow window, string file, TimeSpan startup)
    {
        var problems = new List<string>();
        var pages = new Dictionary<string, double>();
        try
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var tick = Stopwatch.StartNew();
            for (var i = 0; i < 5; i++)
            {
                await _shell!.TickAsync();
            }

            var tickMs = tick.Elapsed.TotalMilliseconds / 5;
            foreach (var (key, page) in _shell!.Pages)
            {
                var sw = Stopwatch.StartNew();
                _shell.NavigateTo(key);
                await page.ActivateAsync();
                await Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.ApplicationIdle);
                pages[key] = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
            }

            problems.AddRange(Loc.MissingKeys.Keys.Select(k => "missing-text:" + k));
            using var proc = Process.GetCurrentProcess();
            proc.Refresh();
            var result = new
            {
                ok = problems.Count == 0,
                demo = _services!.IsDemo,
                safeMode = _services.Sentinel.InSafeMode,
                modificationsAllowed = _services.ModificationsAllowed,
                operationsRun = _services.Audit.ReadRecent(500).Count(e => e.Event == "operation.start"),
                startupMs = Math.Round(startup.TotalMilliseconds),
                metricsTickMs = Math.Round(tickMs, 1),
                pageMs = pages,
                workingSetMb = Math.Round(proc.WorkingSet64 / 1048576.0, 1),
                privateMb = Math.Round(proc.PrivateMemorySize64 / 1048576.0, 1),
                threads = proc.Threads.Count,
                os = Environment.OSVersion.VersionString,
                problems,
            };
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            ExitWith(problems.Count == 0 ? 0 : 1);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new { ok = false, problems = new[] { ex.ToString() } }));
            ExitWith(2);
        }
    }
}
