using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Platform.Windows.Providers;

namespace VoltMachyne.Titan.Platform.Windows.Tests;

public class ProviderTests
{
    private static void Record(string name, object value)
    {
        var dir = Environment.GetEnvironmentVariable("TITAN_ARTIFACTS");
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, name), JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    [Fact]
    public void Startup_toggle_is_reversible_and_respects_critical_items()
    {
        var keyName = @"Software\VoltMachyneTitanTests\" + Guid.NewGuid().ToString("N");
        using var root = Registry.CurrentUser.CreateSubKey(keyName);
        try
        {
            using (var run = root.CreateSubKey(WindowsStartupProvider.RunKey))
            {
                run.SetValue("MyTool", "\"C:\\Tools\\mytool.exe\" --tray");
                run.SetValue("SecurityHealth", "C:\\Windows\\System32\\SecurityHealthSystray.exe");
            }

            var p = new WindowsStartupProvider(root, null);
            var items = p.List();
            var tool = items.Single(i => i.Name == "MyTool");
            Assert.True(tool.Enabled);
            Assert.True(tool.CanToggle);
            var sec = items.Single(i => i.Name == "SecurityHealth");
            Assert.False(sec.CanToggle);
            Assert.Equal("startup.critical", sec.NotToggleableReasonCode);
            Assert.False(p.SetEnabled(sec.Id, false).Success);

            Assert.True(p.SetEnabled(tool.Id, false).Success);
            Assert.False(p.List().Single(i => i.Name == "MyTool").Enabled);
            using (var run = root.OpenSubKey(WindowsStartupProvider.RunKey))
            {
                Assert.Equal("\"C:\\Tools\\mytool.exe\" --tray", run!.GetValue("MyTool")); // entry itself untouched
            }

            Assert.True(p.SetEnabled(tool.Id, true).Success);
            Assert.True(p.List().Single(i => i.Name == "MyTool").Enabled);
            using (var approved = root.OpenSubKey(WindowsStartupProvider.ApprovedRun))
            {
                Assert.Null(approved?.GetValue("MyTool")); // it had no value before: none now, exactly as it was
            }

            // An entry that already had Windows' own bytes gets those very bytes back.
            byte[] own = [0x06, 0, 0, 0, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x01];
            using (var approved = root.CreateSubKey(WindowsStartupProvider.ApprovedRun))
            {
                approved.SetValue("MyTool", own, RegistryValueKind.Binary);
            }

            Assert.True(p.SetEnabled(tool.Id, false).Success);
            Assert.True(p.SetEnabled(tool.Id, true).Success);
            using (var approved = root.OpenSubKey(WindowsStartupProvider.ApprovedRun))
            {
                Assert.Equal(own, (byte[])approved!.GetValue("MyTool")!);
            }

            using (var kept = root.OpenSubKey(WindowsStartupProvider.BeforeKey + "\\Run"))
            {
                Assert.Null(kept?.GetValue("MyTool")); // nothing left behind
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\VoltMachyneTitanTests", throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void A_logon_task_is_listed_and_switched_off_and_on_with_its_own_switch()
    {
        var name = "TitanLogon" + Guid.NewGuid().ToString("N")[..8];
        var tn = @"\VoltMachyneTitanTests\" + name;
        static (int Code, string Out) Schtasks(string args)
        {
            using var pr = Process.Start(new ProcessStartInfo("schtasks.exe", args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
            var o = pr.StandardOutput.ReadToEnd() + pr.StandardError.ReadToEnd();
            pr.WaitForExit(30_000);
            return (pr.ExitCode, o);
        }

        var made = Schtasks($"/Create /TN \"{tn}\" /SC ONLOGON /TR \"C:\\Windows\\System32\\notepad.exe\" /RU \"{Environment.UserDomainName}\\{Environment.UserName}\" /IT /F");
        Assert.True(made.Code == 0, made.Out);
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(@"Software\VoltMachyneTitanTests\" + Guid.NewGuid().ToString("N"));
            var p = new WindowsStartupProvider(root, null, @"\VoltMachyneTitanTests");
            var task = p.List().Single(i => i.Kind == "task" && i.Name == name);
            Assert.True(task.Enabled);
            Assert.True(task.CanToggle, task.NotToggleableReasonCode);
            Assert.Contains("notepad.exe", task.Command, StringComparison.OrdinalIgnoreCase);
            Assert.True(p.SetEnabled(task.Id, false).Success);
            Assert.False(p.List().Single(i => i.Id == task.Id).Enabled);
            Assert.Contains("Disabled", Schtasks($"/Query /TN \"{tn}\" /FO LIST").Out, StringComparison.OrdinalIgnoreCase);
            Assert.True(p.SetEnabled(task.Id, true).Success);
            Assert.True(p.List().Single(i => i.Id == task.Id).Enabled);
            Assert.Equal(0, Schtasks($"/Query /TN \"{tn}\"").Code); // the task itself is still there, never deleted
            Record("logon-task.json", new { task.Name, task.Location, task.Command, task.Scope });
        }
        finally
        {
            Schtasks($"/Delete /TN \"{tn}\" /F");
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\VoltMachyneTitanTests", throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void Windows_own_tasks_are_never_listed()
    {
        Assert.DoesNotContain(new WindowsStartupProvider().List(), i => i.Kind == "task" && i.Location.Contains(@"\Microsoft\", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Real_startup_list_is_read_only_for_machine_entries()
    {
        var items = new WindowsStartupProvider().List();
        Assert.All(items.Where(i => i.Scope == StartupScope.AllUsers), i => Assert.False(i.CanToggle));
    }

    [Fact]
    public void Inventories_return_real_data()
    {
        var procs = new WindowsProcessProvider().List();
        Assert.Contains(procs, p => p.Pid == Environment.ProcessId);
        var services = new WindowsServiceInventory().List();
        Assert.NotEmpty(services);
        var events = new WindowsEventLogReader().ReadRecent("System", TimeSpan.FromDays(7), 50);
        var programs = new WindowsUninstallInventory().List();
        Assert.NotEmpty(programs);
        Assert.DoesNotContain(programs, p => p.IsSystemComponent);
        Record("runner-inventory.json", new { processes = procs.Count, services = services.Count, systemErrors7d = events.Count, programs = programs.Count });
    }

    [Fact]
    public void Security_status_is_read_and_server_limits_are_reported()
    {
        var s = new WindowsSecurityStatusProvider().Read();
        var isServer = WindowsSystemMetricsProviderAccessor.IsServer();
        if (isServer && (s.Antivirus is null || s.Antivirus.Count == 0))
        {
            Assert.Null(s.Antivirus);
            Assert.Equal("security.securitycenter-unavailable", s.AntivirusUnavailableCode);
        }

        Record("runner-security.json", s);
    }

    [Fact]
    public void Disk_health_is_read_from_windows_without_invented_values()
    {
        var disks = new WindowsDiskHealthProvider().Read();
        Record("runner-disk-health.json", disks);
        Assert.NotEmpty(disks); // the runner has at least its system disk in MSFT_PhysicalDisk
        foreach (var d in disks)
        {
            Assert.False(string.IsNullOrWhiteSpace(d.Name));
            Assert.True(d.SizeBytes > 0);
            Assert.True(d.TemperatureCelsius is null or (> 0 and <= 120));
            Assert.True(d.WearPercent is null or (>= 0 and <= 100));
        }
    }

    /// <summary>
    /// Real power API on the runner: Studio Mode turns on and «Annulla» puts back the exact plan and USB value, verified.
    /// On Windows Server the «High performance» plan exists; if not, the honest «no plan» answer is checked instead.
    /// </summary>
    [Fact]
    public void Studio_tuning_on_the_real_power_api_is_undone_exactly()
    {
        var power = new WindowsPowerPlans();
        var plans = power.List();
        var before = power.Active();
        Assert.NotNull(plans);
        Assert.NotNull(before);
        Assert.Contains(plans!, p => p.Id == before);
        var target = VoltMachyne.Titan.Core.Studio.StudioTuning.Target(plans) ?? plans!.First(p => p.Id == before);
        var usbBefore = power.ReadUsbSuspend(target.Id);
        var snap = Path.Combine(Path.GetTempPath(), "titan-ci-studio-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var r = VoltMachyne.Titan.Core.Studio.StudioTuning.Apply(power, snap, plan: true, usb: usbBefore is not null, DateTimeOffset.UtcNow);
            Record("runner-power.json", new { plans, before, target = target.Id, usbBefore, apply = r, activeAfterApply = power.Active(), usbAfterApply = power.ReadUsbSuspend(target.Id) });
            if (VoltMachyne.Titan.Core.Studio.StudioTuning.Target(plans) is null)
            {
                Assert.Equal("studio.no-performance-plan", r.Code);
                return;
            }

            Assert.True(r.Ok, r.Code);
            Assert.Equal(target.Id, power.Active());
            if (r.Code == "studio.applied")
            {
                Assert.True(VoltMachyne.Titan.Core.Studio.StudioTuning.Revert(power, snap).Ok);
            }

            Assert.Equal(before, power.Active());
            Assert.Equal(usbBefore, power.ReadUsbSuspend(target.Id));
        }
        finally
        {
            power.SetActive(before!.Value); // leave the runner as found even if an assert failed
            if (usbBefore is { } u)
            {
                power.WriteUsbSuspend(target.Id, u);
            }

            File.Delete(snap);
        }
    }

    [Theory]
    [InlineData(0x061100u, true, true)]
    [InlineData(0x060100u, false, true)]
    [InlineData(0x061110u, true, false)]
    public void Antivirus_product_state_is_decoded(uint state, bool enabled, bool upToDate)
    {
        var p = WindowsSecurityStatusProvider.DecodeProduct("x", state);
        Assert.Equal(enabled, p.Enabled);
        Assert.Equal(upToDate, p.UpToDate);
    }

    [Fact]
    public void Authenticode_distinguishes_signed_and_unsigned()
    {
        var dotnet = Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "coreclr.dll");
        var signed = new WindowsAuthenticodeVerifier().Verify(dotnet);
        Record("runner-authenticode.json", signed);
        Assert.Equal(SignatureStatus.Valid, signed.Status);
        Assert.False(string.IsNullOrEmpty(signed.Signer), "signer missing");
        Assert.Contains("Microsoft", signed.Signer + " " + signed.Issuer, StringComparison.OrdinalIgnoreCase);

        var unsigned = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".exe");
        File.WriteAllBytes(unsigned, [0x4D, 0x5A, 0, 0]);
        try
        {
            Assert.NotEqual(SignatureStatus.Valid, new WindowsAuthenticodeVerifier().Verify(unsigned).Status);
        }
        finally
        {
            File.Delete(unsigned);
        }
    }

    [Fact]
    public void Lock_inspector_finds_our_own_process()
    {
        var f = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".lock");
        File.WriteAllText(f, "x");
        try
        {
            using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var who = new RestartManagerLockInspector().WhoLocks(f)!;
                Assert.Contains(who, w => w.Pid == Environment.ProcessId);
            }

            var free = new RestartManagerLockInspector().WhoLocks(f);
            Assert.NotNull(free); // checked, not "could not check"
            Assert.Empty(free);
        }
        finally
        {
            File.Delete(f);
        }
    }

    [Fact]
    public async Task Privacy_recycle_bin_and_winget_are_readable()
    {
        var privacy = new WindowsPrivacyInspector().Read();
        Assert.Equal(7, privacy.Count);
        var rb = new WindowsRecycleBin().Query();
        Assert.NotNull(rb);
        var winget = await new WindowsWingetClient().ListUpgradesAsync(CancellationToken.None);
        Record("runner-tools.json", new { privacy, recycleBin = rb, wingetAvailable = winget is not null, wingetUpgrades = winget?.Count });
    }
}

internal static class WindowsSystemMetricsProviderAccessor
{
    public static bool IsServer() => VoltMachyne.Titan.Platform.Windows.Metrics.WindowsSystemMetricsProvider.ReadOs().IsServer;
}
