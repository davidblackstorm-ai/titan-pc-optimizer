using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.Presentation.ViewModels;

public sealed partial class MetricCardViewModel : ObservableObject
{
    public const int HistoryLength = 60;

    public MetricCardViewModel(string key) => Key = key;

    public string Key { get; }

    public string Title => Loc.T("metric." + Key);

    public ObservableCollection<double> History { get; } = [];

    [ObservableProperty]
    private string _value = "—";

    [ObservableProperty]
    private string _detail = string.Empty;

    [ObservableProperty]
    private double _percent;

    /// <summary>Screen-reader text summarising the sparkline.</summary>
    public string AccessibleSummary => History.Count == 0 ? Title : Loc.F("metric.summary", Title, Value, History.Min(), History.Max());

    public void Push(double sample)
    {
        History.Add(sample);
        while (History.Count > HistoryLength)
        {
            History.RemoveAt(0);
        }

        OnPropertyChanged(nameof(AccessibleSummary));
    }

    public void Refresh() => OnPropertyChanged(string.Empty);
}

public sealed record FeatureTile(string Key, string Glyph, string TargetPage)
{
    public string Title => Loc.T("home.tile." + Key);

    public string Description => Loc.T("home.tile." + Key + ".desc");
}

/// <summary>One drive on the Home strip: name, how full, free space in words.</summary>
public sealed record DriveRow(string Name, double UsedPercent, string Text, bool Low);

/// <summary>«Samsung SSD — Buono · 38 °C · 1.234 ore»: only what Windows reported.</summary>
public sealed record DiskHealthRow(PhysicalDiskHealth Disk)
{
    public string Name => Disk.Name;

    public string StateText => Loc.T("health." + Disk.Health.ToString().ToLowerInvariant());

    public bool IsGood => Disk.Health == DiskHealthState.Good;

    public bool IsBad => Disk.Health is DiskHealthState.Warning or DiskHealthState.Critical;

    public string Details => string.Join(" · ", new[]
    {
        Loc.T("media." + Disk.MediaType),
        Disk.TemperatureCelsius is { } t ? Loc.F("health.temperature", t) : null,
        Disk.PowerOnHours is { } h ? Loc.F("health.hours", h.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)) : null,
        Disk.WearPercent is { } w ? Loc.F("health.wear", w) : null,
    }.Where(x => !string.IsNullOrEmpty(x)));
}

public sealed partial class OverviewViewModel : PageViewModel
{
    private readonly Action<string> _navigate;

    public OverviewViewModel(TitanServices services, Action<string> navigate)
        : base(services, "overview")
    {
        _navigate = navigate;
        // The six things a beginner comes for, in plain words (technical names only inside the pages' «Dettagli»).
        Tiles =
        [
            new("free-space", "\uE74D", "cleaning"),
            new("disk", "\uEDA2", "files"),
            new("duplicates", "\uE8C8", "files"),
            new("programs", "\uE7E8", "utilities"),
            new("startup", "\uE9D9", "performance"),
            new("health", "\uE95E", "diagnostics"),
        ];
        S.Settings.Changed += (_, _) => OnPropertyChanged(nameof(LastCheckText));
    }

    /// <summary>«Ultimo controllo: oggi alle 14:30 — 1,2 GB da liberare» or «non hai ancora controllato il PC».</summary>
    public string LastCheckText => S.Settings.Current.LastCheckUtc is { } at
        ? Loc.F("home.last-check", Format.Date(at), Format.Bytes(S.Settings.Current.LastCheckBytes))
        : Loc.T("home.never-checked");

    public System.Collections.ObjectModel.ObservableCollection<DriveRow> Drives { get; } = [];

    /// <summary>Health of each physical disk (Windows' Storage WMI), read once when the page opens and on «Riprova».</summary>
    public System.Collections.ObjectModel.ObservableCollection<DiskHealthRow> DiskHealth { get; } = [];

    private bool _healthRead;

    public override async Task ActivateAsync()
    {
        if (_healthRead)
        {
            return;
        }

        _healthRead = true;
        var r = await OffUiAsync("overview.disk-health", () => S.DiskHealth.Read(), TimeSpan.FromSeconds(20));
        PerformanceViewModel.Fill(DiskHealth, (r.Value ?? []).Select(d => new DiskHealthRow(d)));
        _healthRead = r.Ok;
    }

    private string _drivesKey = string.Empty;

    private void UpdateDrives(SystemSnapshot s)
    {
        // Rebuilt only when a value the user can see changes (not every second).
        var rows = s.Disks.Where(d => d.TotalBytes > 0).OrderByDescending(d => d.IsSystem).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => new DriveRow(
                string.IsNullOrWhiteSpace(d.Label) ? d.Name : $"{d.Label} ({d.Name.TrimEnd('\\')})",
                d.UsedPercent,
                Loc.F("home.drive-free", Format.Bytes(d.FreeBytes), Format.Bytes(d.TotalBytes)),
                d.UsedPercent >= 90))
            .ToList();
        var key = string.Join("|", rows.Select(r => r.Name + r.Text));
        if (key == _drivesKey)
        {
            return;
        }

        _drivesKey = key;
        Drives.Clear();
        foreach (var r in rows)
        {
            Drives.Add(r);
        }
    }

    public MetricCardViewModel Cpu { get; } = new("cpu");

    public MetricCardViewModel Ram { get; } = new("ram");

    public MetricCardViewModel Disk { get; } = new("disk");

    public MetricCardViewModel Net { get; } = new("net");

    public IReadOnlyList<FeatureTile> Tiles { get; }

    [ObservableProperty]
    private SystemSnapshot? _last;

    public bool IsDemo => Last?.IsDemo ?? S.IsDemo;

    public string OsText => Last?.Os is { } o ? $"{o.ProductName} {o.DisplayVersion} (build {o.Build}, {o.Architecture})" : "—";

    public string EditionNote => Last?.Os?.IsServer == true ? Loc.T("overview.server-edition") : string.Empty;

    public string UptimeText => Last is null ? "—" : Format.Duration(Last.Uptime);

    public string BatteryText => Last?.Battery switch
    {
        null => "—",
        { HasBattery: false } => Loc.T("overview.no-battery"),
        var b => Loc.F("overview.battery", b.Percent?.ToString(Loc.Instance.Culture) ?? "?", Loc.T(b.OnAcPower ? "overview.on-ac" : "overview.on-battery")),
    };

    public string CpuNameText => Last is null ? string.Empty : $"{Last.CpuName} · {Loc.F("overview.cores", Last.LogicalCores)}";

    /// <summary>Called by the UI timer (about once per second).</summary>
    public void Apply(SystemSnapshot s)
    {
        ArgumentNullException.ThrowIfNull(s);
        Last = s;
        if (s.CpuPercent is { } cpu)
        {
            Cpu.Push(cpu);
            Cpu.Percent = cpu;
        }

        if (s.RamTotalBytes > 0)
        {
            Ram.Push(s.RamPercent);
        }

        if (s.DiskActivityPercent is { } act)
        {
            Disk.Push(act);
        }

        if (s.NetReceivedBytesPerSec is not null)
        {
            Net.Push(((s.NetReceivedBytesPerSec ?? 0) + (s.NetSentBytesPerSec ?? 0)) / 1024.0);
        }

        UpdateTexts(s);
        UpdateDrives(s);
    }

    private void UpdateTexts(SystemSnapshot s)
    {
        Cpu.Value = Format.Percent(s.CpuPercent);
        Cpu.Detail = s.CpuName;

        Ram.Percent = s.RamPercent;
        Ram.Value = s.RamTotalBytes > 0 ? Format.Percent(s.RamPercent) : "—";
        Ram.Detail = s.RamTotalBytes > 0 ? Loc.F("overview.ram-detail", Format.Bytes(s.RamTotalBytes - s.RamAvailableBytes), Format.Bytes(s.RamTotalBytes)) : string.Empty;

        var sys = s.Disks.FirstOrDefault(d => d.IsSystem) ?? s.Disks.FirstOrDefault();
        Disk.Percent = sys?.UsedPercent ?? 0;
        Disk.Value = sys is null ? "—" : Format.Percent(sys.UsedPercent);
        Disk.Detail = sys is null ? string.Empty : Loc.F("overview.disk-detail", sys.Name, sys.MediaType ?? Loc.T("overview.media-unknown"), Format.Bytes(sys.FreeBytes));

        var total = (s.NetReceivedBytesPerSec ?? 0) + (s.NetSentBytesPerSec ?? 0);
        Net.Value = Format.Rate(s.NetReceivedBytesPerSec is null ? null : total);
        Net.Detail = Loc.F("overview.net-detail", Format.Rate(s.NetReceivedBytesPerSec), Format.Rate(s.NetSentBytesPerSec));
        OnPropertyChanged(nameof(OsText));
        OnPropertyChanged(nameof(UptimeText));
        OnPropertyChanged(nameof(BatteryText));
        OnPropertyChanged(nameof(CpuNameText));
        OnPropertyChanged(nameof(EditionNote));
        OnPropertyChanged(nameof(IsDemo));
    }

    public override void RefreshTexts()
    {
        base.RefreshTexts();
        foreach (var c in new[] { Cpu, Ram, Disk, Net })
        {
            c.Refresh();
        }

        if (Last is not null)
        {
            UpdateTexts(Last);
            _drivesKey = string.Empty;
            UpdateDrives(Last);
        }

        OnPropertyChanged(nameof(LastCheckText));
    }

    [RelayCommand]
    private void Analyze() => _navigate("cleaning:scan");

    /// <summary>The highlighted card for music producers: opens «Gestione VST».</summary>
    [RelayCommand]
    public void OpenPlugins() => _navigate("plugins");

    [RelayCommand]
    public void OpenStudio() => _navigate("studio");

    [RelayCommand]
    private void OpenTile(FeatureTile? tile)
    {
        if (tile is not null)
        {
            _navigate(tile.TargetPage);
        }
    }
}
