using Microsoft.Win32;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Platform.Windows.Providers;

namespace VoltMachyne.Titan.Platform.Windows.Tests;

/// <summary>"Start with Windows" (on a throw-away HKCU key, never the real Run key), drives and the hardware read.</summary>
public sealed class TrayWindowsTests : IDisposable
{
    private readonly string _key = @"Software\VoltMachyneTests\Run-" + Guid.NewGuid().ToString("N");

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(@"Software\VoltMachyneTests", throwOnMissingSubKey: false);

    [Fact]
    public void Autostart_is_off_by_default_adds_one_value_and_removes_it()
    {
        var exe = @"C:\Programmi di prova\VOLT MACHYNE\PcOptimizerProTitan.exe";
        var a = new WindowsAutostart(exe, Registry.CurrentUser, _key);
        Assert.False(a.IsEnabled);

        Assert.True(a.SetEnabled(true).Success);
        Assert.True(a.IsEnabled);
        using (var k = Registry.CurrentUser.OpenSubKey(_key))
        {
            Assert.Equal(["PC OPTIMIZER PRO TITAN"], k!.GetValueNames());
            Assert.Equal($"\"{exe}\" --tray", k.GetValue(WindowsAutostart.ValueName));
        }

        Assert.True(a.SetEnabled(false).Success);
        Assert.False(a.IsEnabled);
        using (var k = Registry.CurrentUser.OpenSubKey(_key))
        {
            Assert.Empty(k!.GetValueNames());
        }
    }

    [Fact]
    public void Autostart_pointing_to_another_copy_is_not_reported_as_ours()
    {
        using (var k = Registry.CurrentUser.CreateSubKey(_key))
        {
            k.SetValue(WindowsAutostart.ValueName, "\"D:\\altro\\PcOptimizerProTitan.exe\" --tray");
        }

        Assert.False(new WindowsAutostart(@"C:\mio\PcOptimizerProTitan.exe", Registry.CurrentUser, _key).IsEnabled);
    }

    [Fact]
    public void The_real_run_key_is_not_touched_by_the_tests()
    {
        using var run = Registry.CurrentUser.OpenSubKey(WindowsAutostart.RunKey);
        Assert.DoesNotContain(run?.GetValueNames() ?? [], n => n == WindowsAutostart.ValueName);
    }

    [Fact]
    public void Drive_list_has_the_system_drive_and_answers_in_time()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var drives = new WindowsDriveSource().List(includeNetwork: false);
        sw.Stop();
        var sys = Path.GetPathRoot(Environment.SystemDirectory)!;
        var c = Assert.Single(drives, d => string.Equals(d.Name, sys, StringComparison.OrdinalIgnoreCase));
        Assert.True(c.Available);
        Assert.True(c.TotalBytes > 0 && c.FreeBytes > 0 && c.FreeBytes <= c.TotalBytes);
        Assert.DoesNotContain(drives, d => d.Kind == "network");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2 * Math.Max(1, drives.Count) + 1), sw.Elapsed.ToString());
    }

    [Fact]
    public void Hardware_facts_are_read_without_admin_rights_and_give_a_sane_profile()
    {
        var hw = WindowsHardwareFacts.Read();
        Assert.Equal(Environment.ProcessorCount, hw.LogicalCores);
        Assert.True(hw.TotalRamBytes > 512L * 1024 * 1024);
        var advice = ProfileAdvisor.Recommend(hw);
        Assert.NotEqual(ResourceProfile.Performance, advice.Profile);
        Console.WriteLine($"runner: cores={hw.LogicalCores} ram={hw.TotalRamBytes / 1048576} MB hdd={hw.SystemDriveIsHdd} battery={hw.HasBattery} -> {advice.Profile} ({advice.ReasonKey})");
    }

    [Fact]
    public void A_drive_that_does_not_answer_keeps_one_waiting_read_and_frees_it_when_it_ends()
    {
        using var hung = new ManualResetEventSlim(false);
        var calls = 0;
        IReadOnlyList<(string, string, Func<(string Label, long Total, long Free)?>)> Drives(bool network) =>
        [
            ("C:\\", "fixed", () => ("Sys", 100L, 50L)),
            ("N:\\", "network", () =>
            {
                Interlocked.Increment(ref calls);
                hung.Wait(TimeSpan.FromSeconds(30));
                return ("Share", 10L, 5L);
            }),
        ];
        var src = new WindowsDriveSource(TimeSpan.FromMilliseconds(200), Drives);

        // Ten refreshes while N: hangs: still one waiting read, C: always answers, N: "not available".
        for (var i = 0; i < 10; i++)
        {
            var list = src.List(includeNetwork: true);
            Assert.True(list.Single(d => d.Name == "C:\\").Available);
            Assert.False(list.Single(d => d.Name == "N:\\").Available);
        }

        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Equal(1, src.StuckReads);

        // The drive answers (or Windows gives up): the read is released and the drive is read again next time.
        hung.Set();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (src.StuckReads > 0 && sw.ElapsedMilliseconds < 5000)
        {
            Thread.Sleep(20);
        }

        Assert.Equal(0, src.StuckReads);
        var after = src.List(includeNetwork: true);
        Assert.True(after.Single(d => d.Name == "N:\\").Available);
        Assert.Equal(2, Volatile.Read(ref calls));
    }
}
