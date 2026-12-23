using VoltMachyne.Titan.Core.Settings;

namespace VoltMachyne.Titan.Core.Resources;

/// <summary>What the PC has, read once at the first start. Unknown values are null and never count against the PC.</summary>
public sealed record HardwareFacts(int LogicalCores, long? TotalRamBytes, bool? SystemDriveIsHdd, bool HasBattery);

/// <summary>The profile chosen for this PC and the reason, shown in Settings (the user can always change it).</summary>
public sealed record ProfileAdvice(ResourceProfile Profile, string ReasonKey);

/// <summary>
/// Picks the first-run profile from the hardware: VeryLow for 1 core or about 2 GB of RAM, LowPower for 2 cores,
/// up to 4 GB of RAM, a hard disk or a battery, otherwise Balanced. Never Performance on its own.
/// </summary>
public static class ProfileAdvisor
{
    public const long VeryLowRamBytes = 2560L * 1024 * 1024;
    public const long LowRamBytes = 4608L * 1024 * 1024;

    public static ProfileAdvice Recommend(HardwareFacts hw)
    {
        ArgumentNullException.ThrowIfNull(hw);
        if (hw.LogicalCores <= 1)
        {
            return new(ResourceProfile.VeryLow, "profile.reason.one-core");
        }

        if (hw.TotalRamBytes is { } r && r <= VeryLowRamBytes)
        {
            return new(ResourceProfile.VeryLow, "profile.reason.very-low-ram");
        }

        if (hw.LogicalCores <= 2)
        {
            return new(ResourceProfile.LowPower, "profile.reason.two-cores");
        }

        if (hw.TotalRamBytes is { } r2 && r2 <= LowRamBytes)
        {
            return new(ResourceProfile.LowPower, "profile.reason.low-ram");
        }

        if (hw.SystemDriveIsHdd == true)
        {
            return new(ResourceProfile.LowPower, "profile.reason.hdd");
        }

        if (hw.HasBattery)
        {
            return new(ResourceProfile.LowPower, "profile.reason.battery");
        }

        return new(ResourceProfile.Balanced, "profile.reason.default");
    }

    /// <summary>
    /// On the first start only, stores the recommended profile with its reason. Later starts change nothing, so a
    /// profile the user chose is never overwritten. A failing hardware read keeps Balanced.
    /// </summary>
    public static bool ApplyOnFirstRun(ISettingsStore settings, Func<HardwareFacts> readHardware)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(readHardware);
        if (settings.Current.ProfileDetected)
        {
            return false;
        }

        ProfileAdvice advice;
        try
        {
            advice = Recommend(readHardware());
        }
#pragma warning disable CA1031 // any hardware read failure falls back to the default profile
        catch (Exception)
#pragma warning restore CA1031
        {
            advice = new(ResourceProfile.Balanced, "profile.reason.default");
        }

        settings.Save(settings.Current with { Profile = advice.Profile, ProfileDetected = true, ProfileReason = advice.ReasonKey });
        return true;
    }
}
