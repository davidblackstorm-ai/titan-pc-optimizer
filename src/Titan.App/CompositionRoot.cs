using System.IO;
using VoltMachyne.Titan.Core.Audit;
using VoltMachyne.Titan.Core.Backup;
using VoltMachyne.Titan.Core.Exclusions;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Plugins;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Sentinel;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Platform.Windows.FileSystem;
using VoltMachyne.Titan.Platform.Windows.Metrics;
using VoltMachyne.Titan.Platform.Windows.Providers;
using VoltMachyne.Titan.Presentation.Demo;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.App;

/// <summary>
/// Wires real Windows providers. One ModificationGate instance decides for both the UI and the executor,
/// so the backend refuses modifications in Simple mode / safe mode even if a UI bug enabled a button.
/// </summary>
public static class CompositionRoot
{
    public static TitanServices CreateDemo(IDialogService dialogs) => DemoServices.Create(dialogs);

    public static TitanServices Create(IDialogService dialogs, bool forceSafeMode)
    {
        var (detected, problem) = WindowsKnownLocations.Detect(AppContext.BaseDirectory);
        var valid = detected is not null;
        var loc = detected ?? Fallback();
        Directory.CreateDirectory(loc.AppDataRoot);
        var quarantineRoot = loc.AppDataRoot + @"\Quarantine";
        Directory.CreateDirectory(quarantineRoot);
        Directory.CreateDirectory(loc.AppDataRoot + @"\Logs");
        Directory.CreateDirectory(loc.AppDataRoot + @"\Journal");

        // A full disk or a held file never crashes a page or the start-up: see SafeAuditLog.
        var audit = new SafeAuditLog(new AuditLog(loc.AppDataRoot + @"\Logs"));
        var sentinel = new SentinelEngine(loc.AppDataRoot + @"\sentinel-state.json", audit) { ForcedSafeMode = forceSafeMode };
        var settings = new JsonSettingsStore(loc.AppDataRoot + @"\settings.json");
        // First start only: pick the profile from the hardware (1 core / 2 GB → very low; 2 cores, ≤4 GB, HDD or
        // battery → low power; otherwise balanced). The user's later choice is never overwritten.
        ProfileAdvisor.ApplyOnFirstRun(settings, WindowsHardwareFacts.Read);
        var governor = new ResourceGovernor(new WindowsActivityMonitor(), settings.Current.Profile);
        sentinel.IsPaused = () => governor.LastPauseReason != PauseReason.None; // a paused scan is never a timeout
        var gate = new ModificationGate(settings, () => sentinel.InSafeMode, () => valid);
        var fs = new WindowsSecureFileSystem(loc.AppDataRoot + @"\SafetyLinks");
        var policy = new ProtectionPolicy(loc, ExclusionBinding.Bind(settings));
        policy.ProjectProbe = fs; // a folder holding a music project (Reaper, Cubase, FL…) keeps its audio, from every page
        var store = new QuarantineStore(quarantineRoot, new JsonQuarantineIndex(loc.AppDataRoot + @"\quarantine-index.json"));
        // Read the list in the background while the window opens: the window's thread never reads it from disk first.
        _ = Task.Run(store.Preload);
        var startup = new WindowsStartupProvider();
        var executor = new OperationExecutor(
            [
                new StartupToggleHandler(startup), new QuarantineFileHandler(policy, fs, store), new QuarantineRestoreHandler(policy, fs, store, WindowsActivityMonitor.RunningDaws),
                new QuarantinePurgeHandler(fs, store), new RecycleFileHandler(policy, fs), new RenameFileHandler(policy, fs),
                new PluginQuarantineHandler(policy, fs, store, WindowsActivityMonitor.RunningDaws, () => PluginProtectionFor(settings)),
            ],
            gate,
            audit,
            journalDirectory: loc.AppDataRoot + @"\Journal");
        if (!valid)
        {
            audit.Write("app", "locations", problem);
        }

        return new TitanServices
        {
            Locations = loc,
            LocationsValid = valid,
            Policy = policy,
            FileSystem = fs,
            Executor = executor,
            Quarantine = store,
            JournalDirectory = loc.AppDataRoot + @"\Journal",
            RecoverInterruptedRecycles = () => fs.RecoverSafetyLinks().Select(r => (r.KeptAs ?? r.Original, r.PutBack)).ToList(),
            Audit = audit,
            Sentinel = sentinel,
            Governor = governor,
            Settings = settings,
            Dialogs = dialogs,
            Clock = new SystemClock(),
            Metrics = new BackgroundMetricsProvider(),
            Drives = new WindowsDriveSource(),
            Autostart = new WindowsAutostart(Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "PcOptimizerProTitan.exe")),
            Startup = startup,
            Processes = new WindowsProcessProvider(),
            Services = new WindowsServiceInventory(),
            Events = new WindowsEventLogReader(),
            Programs = new WindowsUninstallInventory(),
            Security = new WindowsSecurityStatusProvider(),
            DiskHealth = new WindowsDiskHealthProvider(),
            Power = new WindowsPowerPlans(),
            StudioSnapshotFile = loc.AppDataRoot + @"\studio-snapshot.json",
            Authenticode = new WindowsAuthenticodeVerifier(),
            Locks = new RestartManagerLockInspector(),
            Privacy = new WindowsPrivacyInspector(),
            RecycleBin = new WindowsRecycleBin(),
            Winget = new WindowsWingetClient(),
            Network = new NetworkInspector(),
            Tools = new WindowsToolLauncher(),
            Shell = new WindowsShellLauncher(),
            BackupIo = new LocalBackupIo(),
            RunningDaws = WindowsActivityMonitor.RunningDaws,
            PluginLocations = new WindowsPluginLocations(),
            AppVersion = typeof(CompositionRoot).Assembly.GetName().Version?.ToString(3) ?? "1.0.0",
        };
    }

    private static PluginProtection PluginProtectionFor(ISettingsStore settings) =>
        new(settings.Current.ProtectedPlugins, settings.Current.ProtectedPluginPaths);

    /// <summary>Used only when folders cannot be verified: the gate then keeps the whole app read-only.</summary>
    private static KnownLocations Fallback()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new KnownLocations
        {
            WindowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            UsersRoot = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? @"C:\Users",
            CurrentUserProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            LocalAppData = local,
            RoamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            UserTemp = Path.GetTempPath().TrimEnd('\\'),
            AppDataRoot = Path.Combine(local, WindowsKnownLocations.AppFolderName),
        };
    }
}
