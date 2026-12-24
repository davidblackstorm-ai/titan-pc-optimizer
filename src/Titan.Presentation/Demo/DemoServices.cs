using VoltMachyne.Titan.Core.Audit;
using VoltMachyne.Titan.Core.Backup;
using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Plugins;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Sentinel;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Core.Updates;
using VoltMachyne.Titan.Core.Utilities;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.Presentation.Demo;

/// <summary>
/// "Dati dimostrativi": deterministic sample data for UI tests, screenshots and the --demo switch.
/// Every snapshot is flagged IsDemo and the UI shows a permanent banner. Never used for real decisions:
/// the file system is in memory, so no file on the PC is ever touched in demo mode.
/// </summary>
public static class DemoServices
{
    /// <param name="runningDaws">Music programs the demo reports as open (tests); none by default.</param>
    public static TitanServices Create(IDialogService? dialogs = null, ISettingsStore? settings = null, AppMode mode = AppMode.Simple, string? journalDirectory = null,
        Func<IReadOnlyList<string>>? runningDaws = null)
    {
        var daws = runningDaws ?? (() => []);
        var loc = new KnownLocations
        {
            WindowsDirectory = @"C:\Windows",
            UsersRoot = @"C:\Users",
            CurrentUserProfile = @"C:\Users\Demo",
            LocalAppData = @"C:\Users\Demo\AppData\Local",
            RoamingAppData = @"C:\Users\Demo\AppData\Roaming",
            UserTemp = @"C:\Users\Demo\AppData\Local\Temp",
            AppDataRoot = @"C:\Users\Demo\AppData\Local\VoltMachyne\TitanEdition",
            ProgramFiles = [@"C:\Program Files", @"C:\Program Files (x86)"],
            ProgramData = @"C:\ProgramData",
            StudioFolders = [@"C:\Program Files\Common Files\VST3", @"C:\Users\Demo\Documents\Ableton"],
        };
        var fs = new InMemoryFileSystem { Now = DateTime.UtcNow };
        var old = DateTime.UtcNow.AddDays(-12);
        fs.AddDirectory(loc.AppDataRoot + @"\Quarantine");
        for (var i = 0; i < 40; i++)
        {
            fs.AddFile($@"{loc.UserTemp}\setup-cache\pkg{i:000}.tmp", 2_400_000 + (i * 13_000), old);
        }

        fs.AddFile(loc.UserTemp + @"\installer-log.txt", 310_000, old);
        fs.AddFile(loc.LocalAppData + @"\CrashDumps\Editor.exe.5120.dmp", 48_000_000, old);
        fs.AddFile(loc.LocalAppData + @"\Microsoft\Windows\WER\ReportArchive\AppCrash_1\Report.wer", 52_000, old);
        fs.AddFile(@"C:\Users\Demo\Music\Demo\loop.wav", 5_000_000, old);
        fs.AddFile(@"C:\Users\Demo\Music\Demo\copy\loop.wav", 5_000_000, old);

        // «Dati dimostrativi»: a few ordinary profile folders, so the disk map shows a realistic mix (at least 8 boxes).
        foreach (var (path, size) in new[]
        {
            (@"C:\Users\Demo\Videos\Vacanze\clip-01.mp4", 182_000_000L), (@"C:\Users\Demo\Videos\Vacanze\clip-02.mp4", 96_500_000L),
            (@"C:\Users\Demo\Pictures\2024\foto-001.jpg", 41_200_000L), (@"C:\Users\Demo\Pictures\2024\foto-002.jpg", 23_700_000L),
            (@"C:\Users\Demo\Documents\Lavoro\report.pdf", 18_300_000L), (@"C:\Users\Demo\Documents\Lavoro\budget.xlsx", 2_100_000L),
            (@"C:\Users\Demo\Downloads\manuale.pdf", 14_600_000L), (@"C:\Users\Demo\Desktop\note.txt", 7_400_000L),
            (@"C:\Users\Demo\Saved Games\Demo\save1.dat", 11_900_000L),
        })
        {
            fs.AddFile(path, size, old);
        }

        // «Dati dimostrativi»: two VST3 bundles (one is IK Multimedia ARC, protected by default).
        foreach (var (name, vendor) in new[] { ("Demo Synth", "Demo Audio"), ("ARC System 3", "IK Multimedia") })
        {
            var b = $@"C:\Program Files\Common Files\VST3\{name}.vst3";
            fs.AddDirectory(b);
            fs.AddFile($@"{b}\Contents\x86_64-win\{name}.vst3", 8_400_000, old);
            var json = System.Text.Encoding.UTF8.GetBytes($$"""{ "Name": "{{name}}", "Version": "1.0.0", "Factory Info": { "Vendor": "{{vendor}}" } }""");
            fs.AddFile($@"{b}\Contents\Resources\moduleinfo.json", json.Length, old);
            fs.SetContent($@"{b}\Contents\Resources\moduleinfo.json", json);
        }

        var store = new QuarantineStore(loc.AppDataRoot + @"\Quarantine", new InMemoryQuarantineIndex());
        var audit = new MemoryAuditLog();
        var sentinel = new SentinelEngine(null, audit);
        var governor = new ResourceGovernor(new NoActivityMonitor());
        sentinel.IsPaused = governor.IsPausedNow;
        var settingsStore = settings ?? new InMemorySettingsStore(new AppSettings { Mode = mode, Language = "it" });
        var policy = new ProtectionPolicy(loc, VoltMachyne.Titan.Core.Exclusions.ExclusionBinding.Bind(settingsStore)) { ProjectProbe = fs };
        var gate = new ModificationGate(settingsStore, () => sentinel.InSafeMode, () => true);
        var startup = new DemoStartup();
        var exec = new OperationExecutor(
            [new StartupToggleHandler(startup), new QuarantineFileHandler(policy, fs, store), new QuarantineRestoreHandler(policy, fs, store, daws), new QuarantinePurgeHandler(fs, store), new RecycleFileHandler(policy, fs), new RenameFileHandler(policy, fs),
             new PluginQuarantineHandler(policy, fs, store, daws, () => new PluginProtection(settingsStore.Current.ProtectedPlugins, settingsStore.Current.ProtectedPluginPaths))],
            gate,
            audit,
            journalDirectory: journalDirectory);
        return new TitanServices
        {
            JournalDirectory = journalDirectory,
            Locations = loc,
            LocationsValid = true,
            Policy = policy,
            FileSystem = fs,
            Executor = exec,
            Quarantine = store,
            Audit = audit,
            Sentinel = sentinel,
            Governor = governor,
            Settings = settingsStore,
            Dialogs = dialogs ?? new ScriptedDialogService(),
            Clock = new SystemClock(),
            Metrics = new DemoMetrics(),
            Startup = startup,
            Processes = new DemoProcesses(),
            Services = new DemoServiceInventory(),
            Events = new DemoEvents(),
            Programs = new DemoPrograms(),
            Security = new DemoSecurity(),
            DiskHealth = new DemoDiskHealth(),
            Power = new DemoPower(),
            Authenticode = new DemoAuthenticode(),
            Locks = new DemoLocks(),
            Privacy = new DemoPrivacy(),
            RecycleBin = new DemoRecycleBin(),
            Winget = new DemoWinget(),
            Network = new DemoNetwork(),
            Tools = new DemoTools(),
            BackupIo = new LocalBackupIo(),
            RunningDaws = daws,
            PluginLocations = new FixedPluginLocations([new PluginRoot(@"C:\Program Files\Common Files\VST3", PluginRootKind.Vst3, "standard")]),
            IsDemo = true,
        };
    }

    public sealed class MemoryAuditLog : IAuditLog
    {
        private readonly List<AuditEntry> _entries = [];

        public void Write(string module, string evt, string outcome, string? operationId = null, string? target = null, string? detail = null)
        {
            lock (_entries)
            {
                _entries.Add(new AuditEntry(DateTimeOffset.UtcNow, module, evt, operationId, target, outcome, detail, "-", "-"));
            }
        }

        public IReadOnlyList<AuditEntry> ReadRecent(int max)
        {
            lock (_entries)
            {
                return _entries.AsEnumerable().Reverse().Take(max).ToList();
            }
        }
    }

    private sealed class DemoMetrics : ISystemMetricsProvider
    {
        private int _t;

        public SystemSnapshot Sample()
        {
            _t++;
            var wave = Math.Sin(_t / 5.0);
            return new SystemSnapshot
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                IsDemo = true,
                CpuPercent = 22 + (14 * wave) + (_t % 7),
                CpuName = "Demo CPU 8-Core",
                LogicalCores = 8,
                RamTotalBytes = 16L * 1024 * 1024 * 1024,
                RamAvailableBytes = (long)((7.5 + wave) * 1024 * 1024 * 1024),
                Disks = [new DiskInfo(@"C:\", "System", 512L * 1024 * 1024 * 1024, 188L * 1024 * 1024 * 1024, true, "NVMe SSD", "NTFS")],
                DiskActivityPercent = 6 + (5 * Math.Abs(wave)),
                NetReceivedBytesPerSec = 180_000 + (120_000 * Math.Abs(wave)),
                NetSentBytesPerSec = 24_000,
                NetAdapter = "Ethernet",
                Os = new OsInfo("Windows 11 Pro", "24H2", "26100.2605", false, "X64", "DEMO-PC"),
                Uptime = TimeSpan.FromHours(30 + (_t / 3600.0)),
                Battery = new BatteryInfo(false, null, true, false),
            };
        }
    }

    private sealed class DemoStartup : IStartupProvider
    {
        private readonly Dictionary<string, bool> _state = new() { ["u|Chat App"] = true, ["u|Game Launcher"] = true, ["m|SecurityHealth"] = true, ["task|\\Demo\\Sync at sign-in"] = true };

        public IReadOnlyList<StartupItem> List() =>
        [
            new("u|Chat App", "Chat App", "\"C:\\Users\\Demo\\AppData\\Local\\Chat\\chat.exe\" --minimized", "HKCU\\Run", StartupScope.CurrentUser, _state["u|Chat App"], true, null, "run"),
            new("u|Game Launcher", "Game Launcher", "\"C:\\Games\\launcher.exe\" -silent", "HKCU\\Run", StartupScope.CurrentUser, _state["u|Game Launcher"], true, null, "run"),
            new("m|SecurityHealth", "SecurityHealth", "C:\\Windows\\System32\\SecurityHealthSystray.exe", "HKLM\\Run", StartupScope.AllUsers, true, false, "startup.requires-admin", "run"),
            new("task|\\Demo\\Sync at sign-in", "Sync at sign-in", "\"C:\\Users\\Demo\\AppData\\Local\\Sync\\sync.exe\" /background", "Task Scheduler \\Demo\\Sync at sign-in", StartupScope.CurrentUser, _state["task|\\Demo\\Sync at sign-in"], true, null, "task"),
        ];

        public FsResult SetEnabled(string itemId, bool enabled)
        {
            if (!_state.ContainsKey(itemId) || itemId.StartsWith("m|", StringComparison.Ordinal))
            {
                return FsResult.Fail("startup.requires-admin");
            }

            _state[itemId] = enabled;
            return FsResult.Ok;
        }
    }

    private sealed class DemoProcesses : IProcessProvider
    {
        public IReadOnlyList<ProcessEntry> List() =>
        [
            new(4120, "browser", 820_000_000, null, "Web browser"), new(2210, "explorer", 140_000_000, null, "Windows Explorer"),
            new(5120, "editor", 96_000_000, null, "Text editor"), new(880, "svchost", 40_000_000, null, null),
        ];
    }

    private sealed class DemoServiceInventory : IServiceInventory
    {
        public IReadOnlyList<ServiceEntry> List() =>
        [
            new("Audiosrv", "Windows Audio", "Running", "Automatic"), new("Spooler", "Print Spooler", "Running", "Automatic"),
            new("wuauserv", "Windows Update", "Stopped", "Manual"), new("WinDefend", "Microsoft Defender Antivirus Service", "Running", "Automatic"),
        ];
    }

    private sealed class DemoEvents : IEventLogReader
    {
        public IReadOnlyList<EventEntry> ReadRecent(string log, TimeSpan window, int max) => log == "System"
            ? [new(DateTimeOffset.UtcNow.AddDays(-2), "System", EventLevel.Error, "Service Control Manager", 7000, "Demo: a service failed to start.")]
            : [new(DateTimeOffset.UtcNow.AddDays(-1), "Application", EventLevel.Error, "Application Error", 1000, "Demo: editor.exe stopped working.")];
    }

    private sealed class DemoPrograms : IUninstallInventory
    {
        public IReadOnlyList<InstalledProgram> List() =>
        [
            new("1", "Demo Photo Editor", "Demo Software", "3.2.1", "20250110", 420_000_000, "\"C:\\Program Files\\Demo Photo\\uninstall.exe\"", null, StartupScope.AllUsers, false),
            new("2", "Demo Media Player", "Demo Media", "1.0.4", "20241201", 88_000_000, "MsiExec.exe /X{11111111-2222-3333-4444-555555555555}", "{11111111-2222-3333-4444-555555555555}", StartupScope.AllUsers, false),
        ];
    }

    /// <summary>Demo power plans in memory: nothing on the real PC changes.</summary>
    private sealed class DemoPower : VoltMachyne.Titan.Core.Studio.IPowerPlanProvider
    {
        private readonly Dictionary<Guid, uint> _usb = new() { [VoltMachyne.Titan.Core.Studio.StudioTuning.Balanced] = 1, [VoltMachyne.Titan.Core.Studio.StudioTuning.HighPerformance] = 1 };
        private Guid _active = VoltMachyne.Titan.Core.Studio.StudioTuning.Balanced;

        public IReadOnlyList<VoltMachyne.Titan.Core.Studio.PowerPlan>? List() =>
            [new(VoltMachyne.Titan.Core.Studio.StudioTuning.Balanced, "Bilanciato"), new(VoltMachyne.Titan.Core.Studio.StudioTuning.HighPerformance, "Prestazioni elevate")];

        public Guid? Active() => _active;

        public bool SetActive(Guid plan)
        {
            _active = plan;
            return true;
        }

        public uint? ReadUsbSuspend(Guid plan) => _usb.TryGetValue(plan, out var v) ? v : null;

        public bool WriteUsbSuspend(Guid plan, uint value)
        {
            _usb[plan] = value;
            return true;
        }
    }

    private sealed class DemoDiskHealth : IDiskHealthProvider
    {
        public IReadOnlyList<PhysicalDiskHealth> Read() => [new("Demo NVMe SSD 512 GB", "ssd", 512L * 1024 * 1024 * 1024, DiskHealthState.Good, "2", 38, 1234, 3)];
    }

    private sealed class DemoSecurity : ISecurityStatusProvider
    {
        public SecurityStatus Read() => new(
            [new AntivirusProduct("Microsoft Defender Antivirus", true, true)],
            null,
            true,
            true,
            DateTimeOffset.UtcNow.AddHours(-6),
            [new FirewallProfile("Domain", true), new FirewallProfile("Private", true), new FirewallProfile("Public", true)],
            true);
    }

    private sealed class DemoAuthenticode : IAuthenticodeVerifier
    {
        public SignatureInfo Verify(string path) => new(SignatureStatus.NotSigned, null, null, null, null);
    }

    private sealed class DemoLocks : IFileLockInspector
    {
        public IReadOnlyList<LockingProcess>? WhoLocks(string path) => [];
    }

    private sealed class DemoPrivacy : IPrivacyInspector
    {
        public IReadOnlyList<PrivacySetting> Read() =>
        [
            new("privacy.advertising-id", true, "ms-settings:privacy-general"), new("privacy.tailored-experiences", false, "ms-settings:privacy-feedback"),
            new("privacy.optional-diagnostic-data", null, "ms-settings:privacy-diagnosticdata"), new("privacy.activity-history", false, "ms-settings:privacy-activityhistory"),
            new("privacy.location", true, "ms-settings:privacy-location"), new("privacy.camera", true, "ms-settings:privacy-webcam"), new("privacy.microphone", true, "ms-settings:privacy-microphone"),
        ];
    }

    private sealed class DemoRecycleBin : IRecycleBin
    {
        public (long Bytes, long Items)? Query() => (750_000_000, 31);

        public FsResult Empty() => FsResult.Fail("demo.not-available");
    }

    private sealed class DemoWinget : IWingetClient
    {
        public Task<IReadOnlyList<WingetPackage>?> ListUpgradesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<WingetPackage>?>([new("Demo Browser", "Demo.Browser", "120.0", "121.0", "winget"), new("Demo Archiver", "Demo.Archiver", "23.01", "24.08", "winget")]);
    }

    private sealed class DemoNetwork : INetworkInspector
    {
        public IReadOnlyList<NetworkAdapter> Adapters() =>
            [new("Ethernet", "Demo Gigabit Adapter", "Ethernet", "Up", 1_000_000_000, "00:11:22:33:44:55", ["192.168.1.20"], ["fe80::1"], ["192.168.1.1"], ["192.168.1.1"])];

        public Task<(string Gateway, long? RoundTripMs)?> PingGatewayAsync(CancellationToken cancellationToken) =>
            Task.FromResult<(string, long?)?>(("192.168.1.1", 2));
    }

    private sealed class DemoTools : IToolLauncher
    {
        public bool Launch(ToolCommand command) => false; // Demo mode never starts real tools.
    }
}
