using VoltMachyne.Titan.Core.SystemInfo;
using Xunit;

namespace VoltMachyne.Titan.Core.Tests;

public sealed class DiskHealthTests
{
    [Theory]
    [InlineData(0, DiskHealthState.Good)]
    [InlineData(1, DiskHealthState.Warning)]
    [InlineData(2, DiskHealthState.Critical)]
    [InlineData(5, DiskHealthState.Unknown)]
    [InlineData(null, DiskHealthState.Unknown)]
    [InlineData(99, DiskHealthState.Unknown)]
    public void Health_codes_map_to_states(int? code, DiskHealthState expected) => Assert.Equal(expected, DiskHealthDecoder.Health(code));

    [Fact]
    public void Values_a_drive_does_not_really_report_stay_empty()
    {
        Assert.Null(DiskHealthDecoder.Temperature(0));
        Assert.Null(DiskHealthDecoder.Temperature(255));
        Assert.Null(DiskHealthDecoder.Temperature(null));
        Assert.Equal(41, DiskHealthDecoder.Temperature(41));
        Assert.Null(DiskHealthDecoder.Wear(-1));
        Assert.Null(DiskHealthDecoder.Wear(101));
        Assert.Equal(0, DiskHealthDecoder.Wear(0));
        Assert.Null(DiskHealthDecoder.Hours(0));
        Assert.Equal("ssd", DiskHealthDecoder.Media(4));
        Assert.Equal("unknown", DiskHealthDecoder.Media(0));
    }
}
