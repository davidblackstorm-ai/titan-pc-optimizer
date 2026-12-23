namespace VoltMachyne.Titan.Core.SystemInfo;

public enum DiskHealthState
{
    Good,
    Warning,
    Critical,

    /// <summary>Windows did not say (a virtual disk, a USB adapter, a driver that reports nothing).</summary>
    Unknown,
}

/// <summary>
/// One physical disk as Windows reports it (Storage WMI: MSFT_PhysicalDisk and its reliability counters). Read only.
/// Temperature, hours and wear are null when the disk or driver does not give them: never estimated, never invented.
/// </summary>
public sealed record PhysicalDiskHealth(
    string Name,
    string MediaType,
    long SizeBytes,
    DiskHealthState Health,
    string? StatusDetail,
    int? TemperatureCelsius,
    long? PowerOnHours,
    int? WearPercent);

public interface IDiskHealthProvider
{
    IReadOnlyList<PhysicalDiskHealth> Read();
}

/// <summary>Used where no reader exists (tests, other systems): reports no disk rather than a guess.</summary>
public sealed class NoDiskHealthProvider : IDiskHealthProvider
{
    public IReadOnlyList<PhysicalDiskHealth> Read() => [];
}

public static class DiskHealthDecoder
{
    /// <summary>MSFT_PhysicalDisk.HealthStatus: 0 Healthy, 1 Warning, 2 Unhealthy, 5 Unknown.</summary>
    public static DiskHealthState Health(int? code) => code switch
    {
        0 => DiskHealthState.Good,
        1 => DiskHealthState.Warning,
        2 => DiskHealthState.Critical,
        _ => DiskHealthState.Unknown,
    };

    /// <summary>MSFT_PhysicalDisk.MediaType: 3 HDD, 4 SSD, 5 SCM; anything else is not stated.</summary>
    public static string Media(int? code) => code switch
    {
        3 => "hdd",
        4 => "ssd",
        5 => "scm",
        _ => "unknown",
    };

    /// <summary>A temperature is shown only when plausible (1–120 °C): 0 or 255 mean «not reported» on many drives.</summary>
    public static int? Temperature(long? raw) => raw is > 0 and <= 120 ? (int)raw : null;

    /// <summary>Wear (percentage of rated life used) only when 0–100.</summary>
    public static int? Wear(long? raw) => raw is >= 0 and <= 100 ? (int)raw : null;

    public static long? Hours(long? raw) => raw is > 0 and < 1_000_000 ? raw : null;
}
