using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.Presentation.ViewModels;

/// <summary>One entry of the tray drive selector.</summary>
public sealed record TrayDrive(string Name, string Label, bool Available)
{
    public string Display => Available ? (string.IsNullOrWhiteSpace(Label) ? Name : $"{Name} ({Label})") : Loc.F("tray.drive-unavailable", Name);
}

/// <summary>
/// The small panel opened from the notification-area icon. It only shows measured values and opens the main
/// window: nothing here modifies the PC. "Cleaning analysis" opens the Cleaning page and starts the read-only
/// analysis; every change still goes through the main window's preview and specific confirmation.
/// </summary>
public sealed partial class TrayViewModel : ObservableObject
{
    /// <summary>Metrics every 2 s while the panel is open, every 10 s while TITAN is hidden.</summary>
    public static readonly TimeSpan OpenInterval = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan HiddenInterval = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan SecurityMaxAge = TimeSpan.FromMinutes(5);

    private readonly TitanServices _s;
    private readonly ShellViewModel _shell;
    private IReadOnlyList<DriveEntry> _drives = [];
    private DateTimeOffset _securityReadAt = DateTimeOffset.MinValue;
    private int _refreshing;

    public TrayViewModel(TitanServices services, ShellViewModel shell)
    {
        _s = services ?? throw new ArgumentNullException(nameof(services));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _shell.Overview.PropertyChanged += (_, _) => RaiseMetrics();
    }

    /// <summary>Set by the app: show the main window, optionally on a page ("cleaning:scan" starts the read-only analysis).</summary>
    public Action<string?>? ShowMain { get; set; }

    /// <summary>Set by the app: really exit (not hide).</summary>
    public Action? ExitApp { get; set; }

    public ObservableCollection<TrayDrive> Drives { get; } = [];

    public ObservableCollection<double> CpuHistory => _shell.CpuHistory;

    public bool IsDemo => _s.IsDemo;

    public string CpuText => Format.Percent(Last?.CpuPercent);

    public string RamText => Last is { RamTotalBytes: > 0 } s
        ? Loc.F("tray.ram", Format.Percent(s.RamPercent), Format.Bytes(s.RamTotalBytes - s.RamAvailableBytes), Format.Bytes(s.RamTotalBytes))
        : "—";

    public string DiskActivityText => Format.Percent(Last?.DiskActivityPercent);

    public string NetText => Last is { } s ? Loc.F("tray.net", Format.Rate(s.NetSentBytesPerSec), Format.Rate(s.NetReceivedBytesPerSec)) : "—";

    public string ProfileText => Loc.T("profile." + _s.Settings.Current.Profile.ToString().ToLowerInvariant());

    public bool IsPaused => _s.Governor.LastPauseReason != PauseReason.None;

    /// <summary>The menu's «Pausa analisi» tick: only the user's own pause (a music program or battery pause is shown in the panel).</summary>
    public bool UserPaused => _s.Governor.UserPaused;

    public string PauseText => _shell.PausedText;

    public bool StudioOn => _s.Settings.Current.PauseOnDaw;

    /// <summary>Short state for the panel row ("On" / "Off"); <see cref="StudioDetail"/> explains it (tooltip, screen reader).</summary>
    public string StudioText => Loc.T(StudioOn ? "tray.on" : "tray.off");

    public string StudioDetail => Loc.T(StudioOn ? "tray.studio-on" : "tray.studio-off");

    /// <summary>Profile and, when TITAN's analysis is paused, the reason, on one line.</summary>
    public string ProfileLine => IsPaused ? Loc.F("tray.profile-paused", ProfileText, PauseText) : ProfileText;

    [ObservableProperty]
    private string _lastCleanupText = "—";

    [ObservableProperty]
    private string _quarantineText = "—";

    [ObservableProperty]
    private string _securityText = Loc.T("tray.not-available");

    public TrayDrive? SelectedDrive
    {
        get => Drives.FirstOrDefault(d => string.Equals(d.Name, SelectedDriveName, StringComparison.OrdinalIgnoreCase)) ?? Drives.FirstOrDefault();
        set
        {
            if (value is not null && !string.Equals(value.Name, _s.Settings.Current.TrayDrive, StringComparison.OrdinalIgnoreCase))
            {
                _s.Settings.Save(_s.Settings.Current with { TrayDrive = value.Name });
            }

            RaiseDrive();
        }
    }

    public bool IncludeNetworkDrives
    {
        get => _s.Settings.Current.TrayNetworkDrives;
        set
        {
            _s.Settings.Save(_s.Settings.Current with { TrayNetworkDrives = value });
            _ = RefreshDrivesAsync();
            OnPropertyChanged();
        }
    }

    public string DriveText
    {
        get
        {
            var d = CurrentDrive;
            if (d is null)
            {
                return "—";
            }

            return d.Available ? Loc.F("tray.drive-free", Format.Bytes(d.FreeBytes), Format.Bytes(d.TotalBytes), Format.Percent(d.FreePercent)) : Loc.T("tray.not-available");
        }
    }

    /// <summary>Under 10% free on the selected drive: a warning with text and icon, never a colour alone.</summary>
    public bool DriveLow => CurrentDrive is { Available: true, TotalBytes: > 0 } d && d.FreePercent < 10;

    public string DriveWarningText => DriveLow ? Loc.T("tray.drive-low") : string.Empty;

    private string? SelectedDriveName => _s.Settings.Current.TrayDrive ?? Last?.Disks.FirstOrDefault(d => d.IsSystem)?.Name ?? _drives.FirstOrDefault()?.Name;

    private DriveEntry? CurrentDrive => _drives.FirstOrDefault(d => string.Equals(d.Name, SelectedDriveName, StringComparison.OrdinalIgnoreCase)) ?? _drives.FirstOrDefault();

    private SystemSnapshot? Last => _shell.Overview.Last;

    private IDriveSource DriveSource => _s.Drives ?? new SnapshotDriveSource(() => Last);

    [RelayCommand]
    private void Open() => ShowMain?.Invoke(null);

    /// <summary>Opens Cleaning and starts the analysis: preview only, nothing is removed without the confirmation in the main window.</summary>
    [RelayCommand]
    private void AnalyzeCleaning() => ShowMain?.Invoke("cleaning:scan");

    [RelayCommand]
    private void OpenSettings() => ShowMain?.Invoke("settings");

    /// <summary>Studio Mode: pause background analysis while a DAW is open (a setting of TITAN, not a change to the PC).</summary>
    [RelayCommand]
    public void ToggleStudio()
    {
        _s.Settings.Save(_s.Settings.Current with { PauseOnDaw = !_s.Settings.Current.PauseOnDaw });
        _s.Governor.EnabledPauseReasons = _s.Settings.Current.EnabledPauseReasons;
        _s.Governor.Evaluate();
        RaiseState();
    }

    /// <summary>Pauses or resumes TITAN's own background analysis.</summary>
    [RelayCommand]
    public void TogglePause()
    {
        _s.Governor.SetUserPaused(!_s.Governor.UserPaused);
        RaiseState();
    }

    [RelayCommand]
    private void Exit() => ExitApp?.Invoke();

    /// <summary>Refreshes what the metrics tick does not cover: drives (with a time limit), last cleanup, quarantine, security.</summary>
    public async Task RefreshAsync()
    {
        if (Interlocked.Exchange(ref _refreshing, 1) == 1)
        {
            return;
        }

        try
        {
            await RefreshDrivesAsync().ConfigureAwait(true);
            if (_s.Settings.Current.LastCleanupUtc is { } saved)
            {
                LastCleanupText = Format.Date(saved);
            }
            else
            {
                // Older settings without the date: the log of this month, only cleanups that moved at least one file.
                var cleanup = await _s.Sentinel.RunAsync("tray.audit", _ => Task.Run(() => _s.Audit.ReadRecent(500)
                    .Where(e => e.Module == "cleaning" && e.Event == "operation.end" && e.Outcome.StartsWith("ok=", StringComparison.Ordinal) && !e.Outcome.StartsWith("ok=0;", StringComparison.Ordinal))
                    .Select(e => (DateTimeOffset?)e.TimestampUtc).FirstOrDefault()), TimeSpan.FromSeconds(5)).ConfigureAwait(true);
                LastCleanupText = !cleanup.Ok ? Loc.T("tray.not-available")
                    : cleanup.Value is { } when ? Format.Date(when)
                    : Loc.T("tray.never");
            }
            var q = await _s.Sentinel.RunAsync("tray.quarantine", _ => Task.Run(() => _s.Quarantine.Items), TimeSpan.FromSeconds(5)).ConfigureAwait(true);
            if (q.Ok && q.Value is { } items)
            {
                QuarantineText = Loc.F("tray.quarantine", Format.Bytes(items.Sum(i => i.Size)), items.Count);
            }
            if (_s.Clock.Now - _securityReadAt > SecurityMaxAge)
            {
                _securityReadAt = _s.Clock.Now;
                var sec = await _s.Sentinel.RunAsync("tray.security", _ => Task.Run(() => _s.Security.Read()), TimeSpan.FromSeconds(20)).ConfigureAwait(true);
                SecurityText = sec.Ok && sec.Value is { } st ? SecuritySummary(st) : Loc.T("tray.not-available");
            }

            RaiseState();
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    /// <summary>Re-reads the drive list (also on WM_DEVICECHANGE). A drive that does not answer is "not available".</summary>
    public async Task RefreshDrivesAsync()
    {
        // One refresh at a time (a device change, the network-drive switch and the timer can ask together).
        await _driveGate.WaitAsync().ConfigureAwait(true);
        try
        {
            var include = _s.Settings.Current.TrayNetworkDrives;
            var r = await _s.Sentinel.RunAsync("tray.drives", _ => Task.Run(() => DriveSource.List(include)), TimeSpan.FromSeconds(5)).ConfigureAwait(true);
            _drives = r.Ok && r.Value is not null ? r.Value : [];
            var fresh = _drives.Select(d => new TrayDrive(d.Name, d.Label, d.Available)).ToList();
            if (!fresh.SequenceEqual(Drives))
            {
                Drives.Clear();
                foreach (var d in fresh)
                {
                    Drives.Add(d);
                }
            }

            RaiseDrive();
        }
        finally
        {
            _driveGate.Release();
        }
    }

    private readonly SemaphoreSlim _driveGate = new(1, 1);

    internal static string SecuritySummary(SecurityStatus s)
    {
        if (s.Antivirus is { Count: > 0 } av)
        {
            var on = av.Where(a => a.Enabled == true).Select(a => a.Name).ToList();
            return on.Count > 0 ? Loc.F("tray.security-on", string.Join(", ", on)) : Loc.T("tray.security-off");
        }

        if (s.DefenderAntivirusEnabled is { } d)
        {
            return d ? Loc.F("tray.security-on", "Microsoft Defender") : Loc.T("tray.security-off");
        }

        return Loc.T("tray.not-available");
    }

    private void RaiseMetrics()
    {
        OnPropertyChanged(nameof(CpuText));
        OnPropertyChanged(nameof(RamText));
        OnPropertyChanged(nameof(DiskActivityText));
        OnPropertyChanged(nameof(NetText));
    }

    private void RaiseDrive()
    {
        OnPropertyChanged(nameof(SelectedDrive));
        OnPropertyChanged(nameof(DriveText));
        OnPropertyChanged(nameof(DriveLow));
        OnPropertyChanged(nameof(DriveWarningText));
    }

    private void RaiseState()
    {
        OnPropertyChanged(nameof(ProfileText));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(UserPaused));
        OnPropertyChanged(nameof(PauseText));
        OnPropertyChanged(nameof(StudioOn));
        OnPropertyChanged(nameof(StudioText));
        OnPropertyChanged(nameof(StudioDetail));
        OnPropertyChanged(nameof(ProfileLine));
    }
}
