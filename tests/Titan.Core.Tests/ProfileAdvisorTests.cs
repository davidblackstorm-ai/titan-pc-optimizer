using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Settings;

namespace VoltMachyne.Titan.Core.Tests;

/// <summary>First-run profile from the hardware, and the limits of every tier.</summary>
public sealed class ProfileAdvisorTests
{
    private const long Gb = 1024L * 1024 * 1024;

    [Theory]
    [InlineData(1, 8L, false, false, ResourceProfile.VeryLow)]
    [InlineData(4, 2L, false, false, ResourceProfile.VeryLow)]
    [InlineData(2, 8L, false, false, ResourceProfile.LowPower)]
    [InlineData(4, 4L, false, false, ResourceProfile.LowPower)]
    [InlineData(8, 16L, true, false, ResourceProfile.LowPower)]
    [InlineData(8, 16L, false, true, ResourceProfile.LowPower)]
    [InlineData(4, 8L, false, false, ResourceProfile.Balanced)]
    [InlineData(64, 128L, false, false, ResourceProfile.Balanced)]
    public void Recommends_the_profile_for_the_hardware(int cores, long ramGb, bool hdd, bool battery, ResourceProfile expected)
    {
        var a = ProfileAdvisor.Recommend(new HardwareFacts(cores, ramGb * Gb, hdd, battery));
        Assert.Equal(expected, a.Profile);
        Assert.StartsWith("profile.reason.", a.ReasonKey, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_values_never_lower_the_profile_by_guess()
    {
        Assert.Equal(ResourceProfile.Balanced, ProfileAdvisor.Recommend(new HardwareFacts(8, null, null, false)).Profile);
    }

    [Fact]
    public void Never_picks_performance_on_its_own()
    {
        Assert.NotEqual(ResourceProfile.Performance, ProfileAdvisor.Recommend(new HardwareFacts(256, 1024 * Gb, false, false)).Profile);
    }

    [Fact]
    public void First_run_applies_once_and_never_overwrites_the_users_choice()
    {
        var s = new InMemorySettingsStore();
        Assert.True(ProfileAdvisor.ApplyOnFirstRun(s, () => new HardwareFacts(2, 4 * Gb, true, true)));
        Assert.Equal(ResourceProfile.LowPower, s.Current.Profile);
        Assert.True(s.Current.ProfileDetected);
        Assert.NotNull(s.Current.ProfileReason);

        s.Save(s.Current with { Profile = ResourceProfile.Performance, ProfileReason = null });
        Assert.False(ProfileAdvisor.ApplyOnFirstRun(s, () => new HardwareFacts(1, 1 * Gb, true, true)));
        Assert.Equal(ResourceProfile.Performance, s.Current.Profile);
    }

    [Fact]
    public void A_failing_hardware_read_keeps_balanced()
    {
        var s = new InMemorySettingsStore();
        Assert.True(ProfileAdvisor.ApplyOnFirstRun(s, () => throw new InvalidOperationException("no WMI")));
        Assert.Equal(ResourceProfile.Balanced, s.Current.Profile);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(64)]
    [InlineData(256)]
    public void Workers_scale_with_cores_but_stay_capped_by_profile(int cores)
    {
        Assert.Equal(1, ResourceGovernor.LimitsFor(ResourceProfile.VeryLow, cores).MaxParallelism);
        Assert.Equal(1, ResourceGovernor.LimitsFor(ResourceProfile.LowPower, cores).MaxParallelism);
        var balanced = ResourceGovernor.LimitsFor(ResourceProfile.Balanced, cores).MaxParallelism;
        var perf = ResourceGovernor.LimitsFor(ResourceProfile.Performance, cores).MaxParallelism;
        Assert.InRange(balanced, 1, Math.Min(3, Math.Max(1, cores / 4)));
        Assert.InRange(perf, 1, Math.Min(8, Math.Max(1, cores / 2)));
        Assert.True(perf >= balanced);
        // Never more workers than half the cores (the PC keeps the rest), except the single worker on 1 core.
        Assert.True(perf <= Math.Max(1, cores / 2));
    }

    [Fact]
    public void Very_low_tier_reads_sensors_every_5_seconds_and_uses_the_smallest_budget()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), ResourceGovernor.SensorInterval(ResourceProfile.VeryLow));
        Assert.Equal(TimeSpan.FromSeconds(1), ResourceGovernor.SensorInterval(ResourceProfile.Balanced));
        var v = ResourceGovernor.LimitsFor(ResourceProfile.VeryLow, 1);
        Assert.True(v.CpuBudget <= 0.10);
        Assert.True(v.HashBufferBytes <= 32 * 1024);
    }
}
