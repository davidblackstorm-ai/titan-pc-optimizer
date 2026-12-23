using System.Text.Json;
using VoltMachyne.Titan.Platform.Windows.Metrics;
using VoltMachyne.Titan.Platform.Windows.Providers;

namespace VoltMachyne.Titan.Platform.Windows.Tests;

public class MetricsTests
{
    [Fact]
    public async Task Sample_returns_measured_values()
    {
        using var p = new WindowsSystemMetricsProvider();
        p.Sample();
        await Task.Delay(1100);
        var s = p.Sample();
        Assert.False(s.IsDemo);
        Assert.InRange(s.CpuPercent!.Value, 0, 100);
        Assert.True(s.RamTotalBytes > 512L * 1024 * 1024);
        Assert.InRange(s.RamPercent, 0, 100);
        Assert.Contains(s.Disks, d => d.IsSystem && d.TotalBytes > 0);
        Assert.True(s.Uptime > TimeSpan.Zero);
        Assert.NotNull(s.Os);
        Assert.True(s.LogicalCores > 0);

        // Record what the CI machine really is (Windows Server ≠ client) for the status report.
        var dir = Environment.GetEnvironmentVariable("TITAN_ARTIFACTS");
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "runner-environment.json"), JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    [Theory]
    [InlineData("Windows 10 Pro", "22631", "Windows 11 Pro")]
    [InlineData("Windows 10 Home", "19045", "Windows 10 Home")]
    [InlineData("Windows Server 2022 Datacenter", "20348", "Windows Server 2022 Datacenter")]
    public void Product_name_is_corrected_for_windows_11(string product, string build, string expected) =>
        Assert.Equal(expected, WindowsSystemMetricsProvider.NormalizeProductName(product, build));

    [Fact]
    public void Known_locations_are_detected_and_canonical()
    {
        var (loc, problem) = WindowsKnownLocations.Detect();
        Assert.True(loc is not null, problem);
        Assert.DoesNotContain("~", loc!.CurrentUserProfile, StringComparison.Ordinal);
        Assert.DoesNotContain("~", loc.UserTemp, StringComparison.Ordinal);
        Assert.StartsWith(loc.CurrentUserProfile, loc.LocalAppData, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(loc.BrowserProfileFolders);
    }

    [Fact]
    public void Activity_monitor_runs_without_errors()
    {
        var m = new WindowsActivityMonitor();
        _ = m.CurrentConditions();
        Assert.NotNull(WindowsActivityMonitor.RunningDaws());
    }
}
