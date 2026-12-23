using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using VoltMachyne.Titan.Core.Resources;

namespace VoltMachyne.Titan.Platform.Windows.Providers;

/// <summary>
/// Reads, once and without elevation, what the first-run profile needs: logical cores, physical RAM, whether the
/// system drive has a seek penalty (a hard disk) and whether there is a battery. Every read can fail: the value is
/// then unknown (null) and never pushes the PC to a lower profile by guess.
/// </summary>
public static class WindowsHardwareFacts
{
    public static HardwareFacts Read() => new(Environment.ProcessorCount, TotalRam(), SystemDriveIsHdd(), HasBattery());

    private static long? TotalRam()
    {
        var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref m) && m.TotalPhys > 0 ? (long)m.TotalPhys : null;
    }

    private static bool HasBattery() => GetSystemPowerStatus(out var s) && s.BatteryFlag != 128 && s.BatteryFlag != 255;

    /// <summary>IOCTL_STORAGE_QUERY_PROPERTY / StorageDeviceSeekPenaltyProperty on the system volume (no admin rights needed).</summary>
    internal static bool? SystemDriveIsHdd()
    {
        var root = Path.GetPathRoot(Environment.SystemDirectory);
        if (root is not { Length: >= 2 } || root[1] != ':')
        {
            return null;
        }

        using var h = CreateFile(@"\\.\" + root[..2], 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            return null;
        }

        var query = new StoragePropertyQuery { PropertyId = 7, QueryType = 0 };
        var result = new DeviceSeekPenalty();
        var ok = DeviceIoControl(h, 0x2D1400, ref query, (uint)Marshal.SizeOf<StoragePropertyQuery>(), out result, (uint)Marshal.SizeOf<DeviceSeekPenalty>(), out var returned, IntPtr.Zero);
        return ok && returned >= 9 ? result.IncursSeekPenalty != 0 : null;
    }

#pragma warning disable CA1707, CA1815, SYSLIB1054 // Win32 interop layouts
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StoragePropertyQuery
    {
        public int PropertyId;
        public int QueryType;
        public byte AdditionalParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceSeekPenalty
    {
        public uint Version;
        public uint Size;
        public byte IncursSeekPenalty;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref StoragePropertyQuery input, uint inputSize, out DeviceSeekPenalty output, uint outputSize, out uint returned, IntPtr overlapped);
#pragma warning restore CA1707, CA1815, SYSLIB1054
}
