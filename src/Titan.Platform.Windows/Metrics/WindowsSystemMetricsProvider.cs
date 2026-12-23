using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using VoltMachyne.Titan.Core.SystemInfo;
using static VoltMachyne.Titan.Platform.Windows.Native.NativeMethods;

namespace VoltMachyne.Titan.Platform.Windows.Metrics;

/// <summary>Measured metrics only: CPU from GetSystemTimes, RAM from GlobalMemoryStatusEx, disks, network counters, OS from the registry.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSystemMetricsProvider : ISystemMetricsProvider, IDisposable
{
    private readonly object _lock = new();
    private readonly Lazy<OsInfo> _os = new(ReadOs);
    private readonly Lazy<string> _cpuName = new(ReadCpuName);
    // The slow parts (WMI storage query, disk performance counter) run in parallel and are ready when the constructor
    // returns (at most 10 s; if WMI hangs, the disk type and activity are simply not shown). The app builds this
    // provider on a background thread (BackgroundMetricsProvider), so the window never waits for it.
    private readonly Task<Dictionary<string, string>> _mediaTypes;
    private readonly Task<PerformanceCounter?> _diskCounter;
    private bool _diskPrimed;
    private long _lastIdle;
    private long _lastTotal;
    private long _lastRx;
    private long _lastTx;
    private long _lastNetTicks;

    public WindowsSystemMetricsProvider()
    {
        _mediaTypes = Task.Run(ReadMediaTypes);
        _diskCounter = Task.Run(CreateDiskCounter);
        try
        {
            Task.WaitAll([_mediaTypes, _diskCounter], TimeSpan.FromSeconds(10));
        }
        catch (AggregateException)
        {
            // each part already falls back to "not available"
        }
    }

    public SystemSnapshot Sample()
    {
        lock (_lock)
        {
            return new SystemSnapshot
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                IsDemo = false,
                CpuPercent = Cpu(),
                CpuName = _cpuName.Value,
                LogicalCores = Environment.ProcessorCount,
                RamTotalBytes = Ram().Total,
                RamAvailableBytes = Ram().Available,
                Disks = Disks(),
                DiskActivityPercent = DiskActivity(),
                NetReceivedBytesPerSec = Net(out var tx, out var adapter),
                NetSentBytesPerSec = tx,
                NetAdapter = adapter,
                Os = _os.Value,
                Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64),
                Battery = Battery(),
            };
        }
    }

    public void Dispose()
    {
        if (_diskCounter.IsCompletedSuccessfully)
        {
            _diskCounter.Result?.Dispose();
        }
    }

    private static PerformanceCounter? CreateDiskCounter()
    {
        try
        {
            var c = new PerformanceCounter("PhysicalDisk", "% Idle Time", "_Total", readOnly: true);
            c.NextValue();
            return c;
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or FormatException)
        {
            return null;
        }
    }

    private double? Cpu()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
        {
            return null;
        }

        var i = idle.ToLong();
        var total = kernel.ToLong() + user.ToLong(); // kernel time includes idle time
        double? result = null;
        if (_lastTotal != 0 && total > _lastTotal)
        {
            var dTotal = total - _lastTotal;
            var dIdle = i - _lastIdle;
            result = Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
        }

        _lastIdle = i;
        _lastTotal = total;
        return result;
    }

    private static (long Total, long Available) Ram()
    {
        var m = new MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref m) ? ((long)m.TotalPhys, (long)m.AvailPhys) : (0, 0);
    }

    private List<DiskInfo> Disks()
    {
        var sysDrive = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\";
        var list = new List<DiskInfo>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady)
                {
                    continue;
                }

                var letter = d.Name[..1].ToUpperInvariant();
                string? media = null;
                if (_mediaTypes.IsCompletedSuccessfully)
                {
                    _mediaTypes.Result.TryGetValue(letter, out media);
                }

                list.Add(new DiskInfo(d.Name, d.VolumeLabel, d.TotalSize, d.AvailableFreeSpace, d.Name.Equals(sysDrive, StringComparison.OrdinalIgnoreCase), media, d.DriveFormat));
            }
            catch (IOException)
            {
                // Drive vanished between enumeration and query.
            }
        }

        return list;
    }

    private double? DiskActivity()
    {
        if (!_diskCounter.IsCompletedSuccessfully || _diskCounter.Result is not { } counter)
        {
            return null;
        }

        try
        {
            var v = counter.NextValue();
            if (!_diskPrimed)
            {
                _diskPrimed = true; // the first value after creation in another thread may be stale
                return null;
            }

            return Math.Clamp(100.0 - v, 0, 100);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or FormatException)
        {
            return null;
        }
    }

    private double? Net(out double? tx, out string? adapter)
    {
        long rx = 0, sent = 0;
        adapter = null;
        long best = -1;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            try
            {
                var s = nic.GetIPStatistics();
                rx += s.BytesReceived;
                sent += s.BytesSent;
                if (s.BytesReceived > best)
                {
                    best = s.BytesReceived;
                    adapter = nic.Name;
                }
            }
            catch (NetworkInformationException)
            {
                // Adapter disappeared.
            }
        }

        var now = Stopwatch.GetTimestamp();
        double? rxRate = null;
        tx = null;
        if (_lastNetTicks != 0)
        {
            var secs = (now - _lastNetTicks) / (double)Stopwatch.Frequency;
            if (secs > 0.05)
            {
                rxRate = Math.Max(0, (rx - _lastRx) / secs);
                tx = Math.Max(0, (sent - _lastTx) / secs);
            }
        }

        _lastNetTicks = now;
        _lastRx = rx;
        _lastTx = sent;
        return rxRate;
    }

    private static BatteryInfo? Battery()
    {
        if (!GetSystemPowerStatus(out var s))
        {
            return null;
        }

        var has = s.BatteryFlag != 128 && s.BatteryFlag != 255;
        return new BatteryInfo(has, has && s.BatteryLifePercent <= 100 ? s.BatteryLifePercent : null, s.ACLineStatus == 1, (s.BatteryFlag & 8) != 0);
    }

    internal static OsInfo ReadOs()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var product = k?.GetValue("ProductName") as string ?? "Windows";
        var display = k?.GetValue("DisplayVersion") as string ?? k?.GetValue("ReleaseId") as string ?? string.Empty;
        var build = k?.GetValue("CurrentBuildNumber") as string ?? Environment.OSVersion.Version.Build.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var ubr = k?.GetValue("UBR") is int u ? "." + u.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
        var type = k?.GetValue("InstallationType") as string ?? "Client";
        product = NormalizeProductName(product, build);
        return new OsInfo(product, display, build + ubr, type.Contains("Server", StringComparison.OrdinalIgnoreCase), RuntimeInformation.OSArchitecture.ToString(), Environment.MachineName);
    }

    /// <summary>Windows 11 still reports "Windows 10" in ProductName; the build number (22000+) is authoritative.</summary>
    internal static string NormalizeProductName(string product, string build) =>
        int.TryParse(build, out var b) && b >= 22000 && product.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase)
            ? "Windows 11" + product["Windows 10".Length..]
            : product;

    private static string ReadCpuName()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        return (k?.GetValue("ProcessorNameString") as string)?.Trim() ?? string.Empty;
    }

    private static Dictionary<string, string> ReadMediaTypes()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var parts = new System.Management.ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT DriveLetter, DiskNumber FROM MSFT_Partition");
            using var disks = new System.Management.ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT DeviceId, MediaType, BusType FROM MSFT_PhysicalDisk");
            var media = new Dictionary<string, string>();
            foreach (var d in disks.Get().Cast<System.Management.ManagementObject>())
            {
                var mt = Convert.ToInt32(d["MediaType"], System.Globalization.CultureInfo.InvariantCulture);
                var bus = Convert.ToInt32(d["BusType"], System.Globalization.CultureInfo.InvariantCulture);
                media[d["DeviceId"]?.ToString() ?? string.Empty] = mt switch { 4 => bus == 17 ? "NVMe SSD" : "SSD", 3 => "HDD", _ => "?" };
            }

            foreach (var p in parts.Get().Cast<System.Management.ManagementObject>())
            {
                var letter = p["DriveLetter"]?.ToString();
                if (!string.IsNullOrEmpty(letter) && letter != "\0" && media.TryGetValue(p["DiskNumber"]?.ToString() ?? string.Empty, out var t) && t != "?")
                {
                    map[letter] = t;
                }
            }
        }
        catch (Exception ex) when (ex is System.Management.ManagementException or UnauthorizedAccessException or COMException)
        {
            // Storage WMI unavailable: media type stays unknown (never guessed).
        }

        return map;
    }
}
