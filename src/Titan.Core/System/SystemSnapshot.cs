namespace VoltMachyne.Titan.Core.SystemInfo;

public sealed record DiskInfo(string Name, string Label, long TotalBytes, long FreeBytes, bool IsSystem, string? MediaType, string FileSystem)
{
    public long UsedBytes => TotalBytes - FreeBytes;

    public double UsedPercent => TotalBytes <= 0 ? 0 : 100.0 * UsedBytes / TotalBytes;
}

public sealed record BatteryInfo(bool HasBattery, int? Percent, bool OnAcPower, bool Charging);

public sealed record OsInfo(string ProductName, string DisplayVersion, string Build, bool IsServer, string Architecture, string MachineName);

/// <summary>One measured sample of the system. <see cref="IsDemo"/> is true only for labelled demo data.</summary>
public sealed record SystemSnapshot
{
    public DateTimeOffset TimestampUtc { get; init; }

    public bool IsDemo { get; init; }

    public double? CpuPercent { get; init; }

    public string CpuName { get; init; } = string.Empty;

    public int LogicalCores { get; init; }

    public long RamTotalBytes { get; init; }

    public long RamAvailableBytes { get; init; }

    public double RamPercent => RamTotalBytes <= 0 ? 0 : 100.0 * (RamTotalBytes - RamAvailableBytes) / RamTotalBytes;

    public IReadOnlyList<DiskInfo> Disks { get; init; } = [];

    /// <summary>Physical disk activity (100 - idle time), when the counter is available.</summary>
    public double? DiskActivityPercent { get; init; }

    public double? NetReceivedBytesPerSec { get; init; }

    public double? NetSentBytesPerSec { get; init; }

    public string? NetAdapter { get; init; }

    public OsInfo? Os { get; init; }

    public TimeSpan Uptime { get; init; }

    public BatteryInfo? Battery { get; init; }
}

public interface ISystemMetricsProvider
{
    /// <summary>Takes one sample. Rates (CPU, network, disk) are computed from the previous call; the first call may return null rates.</summary>
    SystemSnapshot Sample();
}
