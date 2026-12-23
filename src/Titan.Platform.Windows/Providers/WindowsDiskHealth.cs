using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using VoltMachyne.Titan.Core.SystemInfo;

namespace VoltMachyne.Titan.Platform.Windows.Providers;

/// <summary>
/// Disk health from Windows' own Storage WMI (the same data as «Impostazioni › Archiviazione › Dischi e volumi»):
/// MSFT_PhysicalDisk for health, and MSFT_StorageReliabilityCounter for temperature, power-on hours and wear when the
/// drive reports them (that class can need administrator rights: then those values stay empty). Read only.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsDiskHealthProvider : IDiskHealthProvider
{
    private const string Ns = @"root\Microsoft\Windows\Storage";

    public IReadOnlyList<PhysicalDiskHealth> Read()
    {
        var list = new List<PhysicalDiskHealth>();
        try
        {
            using var s = new ManagementObjectSearcher(Ns, "SELECT ObjectId, FriendlyName, MediaType, Size, HealthStatus, OperationalStatus FROM MSFT_PhysicalDisk");
            foreach (var o in s.Get().Cast<ManagementObject>())
            {
                using (o)
                {
                    var (temp, hours, wear) = Reliability(o);
                    list.Add(new PhysicalDiskHealth(
                        o["FriendlyName"]?.ToString()?.Trim() is { Length: > 0 } n ? n : "?",
                        DiskHealthDecoder.Media(ToInt(o["MediaType"])),
                        ToLong(o["Size"]) ?? 0,
                        DiskHealthDecoder.Health(ToInt(o["HealthStatus"])),
                        o["OperationalStatus"] is ushort[] st ? string.Join(",", st) : null,
                        temp,
                        hours,
                        wear));
                }
            }
        }
        catch (ManagementException)
        {
        }
        catch (COMException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return list;
    }

    private static (int? Temp, long? Hours, int? Wear) Reliability(ManagementObject disk)
    {
        try
        {
            foreach (var r in disk.GetRelated("MSFT_StorageReliabilityCounter").Cast<ManagementObject>())
            {
                using (r)
                {
                    return (DiskHealthDecoder.Temperature(ToLong(r["Temperature"])), DiskHealthDecoder.Hours(ToLong(r["PowerOnHours"])), DiskHealthDecoder.Wear(ToLong(r["Wear"])));
                }
            }
        }
        catch (ManagementException)
        {
        }
        catch (COMException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return (null, null, null);
    }

    private static int? ToInt(object? v) => ToLong(v) is { } l ? (int)l : null;

    private static long? ToLong(object? v)
    {
        try
        {
            return v is null ? null : Convert.ToInt64(v, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            return null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }
}
