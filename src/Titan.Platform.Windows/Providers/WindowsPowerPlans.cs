using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using VoltMachyne.Titan.Core.Studio;

namespace VoltMachyne.Titan.Platform.Windows.Providers;

/// <summary>Power plans through the documented powrprof API: language-independent, no command line, no elevation.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPowerPlans : IPowerPlanProvider
{
    private const uint AccessScheme = 16;
    private const uint ErrorSuccess = 0;
    private static readonly Guid SubUsb = new("2a737441-1930-4402-8d77-b2bebba308a3");
    private static readonly Guid UsbSelectiveSuspend = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");

    public IReadOnlyList<PowerPlan>? List()
    {
        var plans = new List<PowerPlan>();
        var buffer = new byte[16];
        for (uint i = 0; i < 64; i++)
        {
            var size = (uint)buffer.Length;
            var r = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, i, buffer, ref size);
            if (r == 259)
            {
                break; // ERROR_NO_MORE_ITEMS
            }

            if (r != ErrorSuccess)
            {
                return null;
            }

            var id = new Guid(buffer);
            plans.Add(new PowerPlan(id, FriendlyName(id) ?? id.ToString()));
        }

        return plans;
    }

    public Guid? Active()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != ErrorSuccess || ptr == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStructure<Guid>(ptr);
        }
        finally
        {
            LocalFree(ptr);
        }
    }

    public bool SetActive(Guid plan) => PowerSetActiveScheme(IntPtr.Zero, ref plan) == ErrorSuccess;

    public uint? ReadUsbSuspend(Guid plan)
    {
        var sub = SubUsb;
        var setting = UsbSelectiveSuspend;
        return PowerReadACValueIndex(IntPtr.Zero, ref plan, ref sub, ref setting, out var v) == ErrorSuccess ? v : null;
    }

    public bool WriteUsbSuspend(Guid plan, uint value)
    {
        var sub = SubUsb;
        var setting = UsbSelectiveSuspend;
        if (PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref sub, ref setting, value) != ErrorSuccess)
        {
            return false;
        }

        // A changed setting of the active plan takes effect when the plan is set active again.
        return Active() != plan || SetActive(plan);
    }

    private static string? FriendlyName(Guid plan)
    {
        uint size = 0;
        if (PowerReadFriendlyName(IntPtr.Zero, ref plan, IntPtr.Zero, IntPtr.Zero, null, ref size) != ErrorSuccess || size == 0 || size > 4096)
        {
            return null;
        }

        var buffer = new byte[size];
        return PowerReadFriendlyName(IntPtr.Zero, ref plan, IntPtr.Zero, IntPtr.Zero, buffer, ref size) == ErrorSuccess
            ? System.Text.Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0')
            : null;
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerEnumerate(IntPtr rootPowerKey, IntPtr schemeGuid, IntPtr subGroupOfPowerSettingsGuid, uint accessFlags, uint index, byte[] buffer, ref uint bufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(IntPtr rootPowerKey, ref Guid schemeGuid, IntPtr subGroupOfPowerSettingsGuid, IntPtr powerSettingGuid, byte[]? buffer, ref uint bufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, out uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, uint acValueIndex);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
