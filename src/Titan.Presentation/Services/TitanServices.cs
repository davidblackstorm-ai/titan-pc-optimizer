using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Core.Audit;
using VoltMachyne.Titan.Core.Backup;
using VoltMachyne.Titan.Core.Cleaning;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Plugins;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Sentinel;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Core.Updates;
using VoltMachyne.Titan.Core.Utilities;

namespace VoltMachyne.Titan.Presentation.Services;

/// <summary>Everything the view models need, wired by the composition root (real providers) or by tests (fakes/demo).</summary>
public sealed record TitanServices
{
    public required KnownLocations Locations { get; init; }

    public required bool LocationsValid { get; init; }

    public required ProtectionPolicy Policy { get; init; }

    public required ISecureFileSystem FileSystem { get; init; }

    public required OperationExecutor Executor { get; init; }

    /// <summary>Plans running now (stopped and waited for when TITAN closes).</summary>
    public RunningOperations Running { get; } = new();

    public required QuarantineStore Quarantine { get; init; }

    public required IAuditLog Audit { get; init; }

    public required SentinelEngine Sentinel { get; init; }

    public required ResourceGovernor Governor { get; init; }

    public required ISettingsStore Settings { get; init; }

    public required IDialogService Dialogs { get; init; }

    public required IClock Clock { get; init; }

    public required ISystemMetricsProvider Metrics { get; init; }

    public required IStartupProvider Startup { get; init; }

    public required IProcessProvider Processes { get; init; }

    public required IServiceInventory Services { get; init; }

    public required IEventLogReader Events { get; init; }

    public required IUninstallInventory Programs { get; init; }

    public required ISecurityStatusProvider Security { get; init; }

    /// <summary>Disk health as Windows reports it. Default: no reader (no disk shown rather than a guess).</summary>
    public IDiskHealthProvider DiskHealth { get; init; } = new NoDiskHealthProvider();

    /// <summary>Power plans for Studio Mode. Default: none (the option shows why it is unavailable).</summary>
    public VoltMachyne.Titan.Core.Studio.IPowerPlanProvider Power { get; init; } = new VoltMachyne.Titan.Core.Studio.NoPowerPlanProvider();

    /// <summary>Where Studio Mode keeps the way back (written before any change). The demo uses a temporary file.</summary>
    public string StudioSnapshotFile { get; init; } = Path.Combine(Path.GetTempPath(), "titan-demo-studio-" + Guid.NewGuid().ToString("N") + ".json");

    public required IAuthenticodeVerifier Authenticode { get; init; }

    public required IFileLockInspector Locks { get; init; }

    public required IPrivacyInspector Privacy { get; init; }

    private readonly IRecycleBin _recycleBin = null!;
    private readonly IToolLauncher _tools = null!;

    /// <summary>
    /// Emptying the Recycle Bin is refused here too whenever changes are blocked (safe mode, uncertain protections,
    /// unknown Windows folders), whatever page or button asked: a last line behind every page's own check.
    /// </summary>
    public required IRecycleBin RecycleBin
    {
        // Wrapped when read, so a copy made with «with» (other settings, other locations) is checked against its own state.
        get => new GatedRecycleBin(_recycleBin, () => ModificationRefusal);
        init => _recycleBin = value;
    }

    public required IWingetClient Winget { get; init; }

    public required INetworkInspector Network { get; init; }

    /// <summary>Tools that change the PC (SFC, image repair, uninstallers, updates; Disk Cleanup is Windows' own tool and opens freely) are refused here too while changes are blocked.</summary>
    public required IToolLauncher Tools
    {
        get => new GatedToolLauncher(_tools, () => ModificationRefusal);
        init => _tools = value;
    }

    public required IBackupIo BackupIo { get; init; }

    public required Func<IReadOnlyList<string>> RunningDaws { get; init; }

    /// <summary>Standard plugin folders (VST3, VST2 from the registry, CLAP). Tests and the demo use their own.</summary>
    public IPluginLocations PluginLocations { get; init; } = new FixedPluginLocations([]);

    /// <summary>Drives for the tray selector; null uses the drives of the last metrics sample.</summary>
    public IDriveSource? Drives { get; init; }

    /// <summary>«Apri» and «Mostra nella cartella» on list rows (demo and tests: records only).</summary>
    public VoltMachyne.Titan.Core.Items.IShellLauncher Shell { get; init; } = new VoltMachyne.Titan.Core.Items.RecordingShellLauncher();

    public IAutostart Autostart { get; init; } = new InMemoryAutostart();

    public CleanerRuleSet Rules { get; init; } = CleanerRuleSet.LoadEmbedded();

    /// <summary>True when the metrics come from the labelled demo provider.</summary>
    public bool IsDemo { get; init; }

    public string AppVersion { get; init; } = "1.1.0";

    /// <summary>Folder of the operation journals (null in tests that do not need crash recovery).</summary>
    public string? JournalDirectory { get; init; }

    /// <summary>
    /// Start-up only, off the window's thread: tidies what an interrupted Recycle left (see WindowsSecureFileSystem) and
    /// says for each file whether it was put back under its own name. Logged and told by the shell.
    /// </summary>
    public Func<IReadOnlyList<(string Path, bool PutBack)>> RecoverInterruptedRecycles { get; init; } = () => [];

    /// <summary>The same gate the executor applies: false only in safe mode or with invalid system locations.</summary>
    public bool ModificationsAllowed => ModificationRefusal == RefusalCodes.None;

    /// <summary>Why changes are stopped right now (RefusalCodes.None when they are not).</summary>
    public string ModificationRefusal => new ModificationGate(Settings, () => Sentinel.InSafeMode, () => LocationsValid).CheckModificationsAllowed();

    /// <summary>The text for that reason: safe mode, or settings whose protections are not certain.</summary>
    public string ModificationRefusalText => ModificationRefusal is RefusalCodes.SettingsUncertain or RefusalCodes.SettingsUnreadable or RefusalCodes.LocationsUnknown
        ? Format.Reason(ModificationRefusal)
        : Loc.T("mode.safe-mode-reason");
}
