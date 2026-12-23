using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Sentinel;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Core.Updates;
using VoltMachyne.Titan.Core.Utilities;
using VoltMachyne.Titan.Testing;

namespace VoltMachyne.Titan.Core.Tests;

public sealed class SentinelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "titan-sentinel-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

    public SentinelTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    private string StateFile => Path.Combine(_dir, "sentinel.json");

    [Fact]
    public async Task Time_spent_paused_for_a_music_program_is_never_a_timeout_and_never_opens_the_breaker()
    {
        var paused = true;
        var s = new SentinelEngine(StateFile, null, _time) { IsPaused = () => paused };
        for (var i = 0; i < 4; i++)
        {
            var r = await s.RunAsync("cleaner.scan", async ct => { await Task.Delay(600, ct); return 1; }, TimeSpan.FromMilliseconds(200), pausable: true);
            Assert.True(r.Ok, r.Code);
        }

        Assert.Equal(CircuitState.Closed, s.Health("cleaner.scan").State);

        // Any other module (WMI, services, metrics) keeps its plain limit even while a music program is open.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var stuck = await s.RunAsync("security.status", _ => new TaskCompletionSource<int>().Task, TimeSpan.FromMilliseconds(200));
        Assert.Equal("sentinel.timeout", stuck.Code);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3));
        paused = false; // working for real: the limit holds
        var late = await s.RunAsync("cleaner.scan", async ct => { await Task.Delay(5000, ct); return 1; }, TimeSpan.FromMilliseconds(200));
        Assert.Equal("sentinel.timeout", late.Code);
    }

    private sealed class SwitchableMonitor : VoltMachyne.Titan.Core.Resources.IActivityMonitor
    {
        public VoltMachyne.Titan.Core.Resources.PauseReason Now { get; set; }

        public VoltMachyne.Titan.Core.Resources.PauseReason CurrentConditions() => Now;
    }

    [Fact]
    public async Task When_the_music_program_closes_the_limit_counts_again_even_if_nothing_else_checks_the_pause()
    {
        var mon = new SwitchableMonitor { Now = VoltMachyne.Titan.Core.Resources.PauseReason.DawRunning };
        var gov = new VoltMachyne.Titan.Core.Resources.ResourceGovernor(mon);
        gov.Evaluate();
        var s = new SentinelEngine(StateFile, null, _time) { IsPaused = gov.IsPausedNow }; // as wired in the app
        mon.Now = VoltMachyne.Titan.Core.Resources.PauseReason.None; // closed; no tick, no scan checks it
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await s.RunAsync("cleaner.scan", _ => new TaskCompletionSource<int>().Task, TimeSpan.FromMilliseconds(200), pausable: true);
        Assert.Equal("sentinel.timeout", r.Code);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_clock_set_back_never_keeps_a_module_off_across_a_restart()
    {
        var s = new SentinelEngine(StateFile, null, _time);
        s.BeginSession();
        for (var i = 0; i < 3; i++)
        {
            await s.RunAsync<int>("cleaner.scan", _ => throw new InvalidOperationException(), TimeSpan.FromSeconds(5));
        }

        Assert.Equal("sentinel.circuit-open", (await s.RunAsync("cleaner.scan", _ => Task.FromResult(1), TimeSpan.FromSeconds(5))).Code);
        s.EndSession();
        _time.Now = _time.Now.AddHours(-3); // the clock goes back
        var again = new SentinelEngine(StateFile, null, _time);
        again.BeginSession();
        Assert.True((await again.RunAsync("cleaner.scan", _ => Task.FromResult(1), TimeSpan.FromSeconds(5))).Ok);
    }

    [Fact]
    public async Task An_open_breaker_with_no_time_gets_its_trial()
    {
        File.WriteAllText(StateFile, """{"modules":{"cleaner.scan":{"state":"Open","openedUtc":null}}}""");
        var s = new SentinelEngine(StateFile, null, _time);
        s.BeginSession();
        Assert.True((await s.RunAsync("cleaner.scan", _ => Task.FromResult(1), TimeSpan.FromSeconds(5))).Ok);
    }

    [Fact]
    public async Task A_hand_edited_state_file_with_an_empty_module_entry_never_breaks_the_module()
    {
        File.WriteAllText(StateFile, """{"modules":{"cleaner.scan":null}}""");
        var s = new SentinelEngine(StateFile, null, _time);
        s.BeginSession();
        Assert.True((await s.RunAsync("cleaner.scan", _ => Task.FromResult(1), TimeSpan.FromSeconds(5))).Ok);
    }

    [Fact]
    public async Task A_state_file_that_cannot_be_written_never_turns_a_good_result_into_an_error()
    {
        Directory.CreateDirectory(StateFile); // a folder where the file should be: every replace fails
        File.WriteAllText(Path.Combine(StateFile, "x"), "x");
        var s = new SentinelEngine(StateFile, null, _time);
        s.BeginSession(); // no throw at start-up
        var r = await s.RunAsync("cleaner", _ => Task.FromResult(42), TimeSpan.FromSeconds(5));
        Assert.True(r.Ok);
        Assert.Equal(42, r.Value);
        var bad = await s.RunAsync<int>("cleaner", _ => throw new InvalidOperationException(), TimeSpan.FromSeconds(5));
        Assert.Equal("sentinel.module-error", bad.Code);
        s.EndSession();
    }

    [Fact]
    public void Two_unclean_exits_enter_safe_mode_and_a_clean_exit_resets()
    {
        new SentinelEngine(StateFile, null, _time).BeginSession(); // crash 1 (never ended)
        var s2 = new SentinelEngine(StateFile, null, _time);
        s2.BeginSession();
        Assert.False(s2.SafeMode);
        var s3 = new SentinelEngine(StateFile, null, _time);
        s3.BeginSession();
        Assert.True(s3.SafeMode);
        s3.EndSession();
        var s4 = new SentinelEngine(StateFile, null, _time);
        s4.BeginSession();
        Assert.False(s4.SafeMode);
    }

    [Fact]
    public async Task Circuit_opens_after_repeated_failures_and_half_opens_after_cooldown()
    {
        var s = new SentinelEngine(StateFile, null, _time);
        for (var i = 0; i < SentinelEngine.FailuresToOpen; i++)
        {
            var r = await s.RunAsync<int>("m", _ => throw new InvalidOperationException(), TimeSpan.FromSeconds(5));
            Assert.False(r.Ok);
        }

        Assert.Equal(CircuitState.Open, s.Health("m").State);
        var blocked = await s.RunAsync("m", _ => Task.FromResult(1), TimeSpan.FromSeconds(5));
        Assert.Equal("sentinel.circuit-open", blocked.Code);

        _time.Now = _time.Now.AddMinutes(6);
        var ok = await s.RunAsync("m", _ => Task.FromResult(42), TimeSpan.FromSeconds(5));
        Assert.True(ok.Ok);
        Assert.Equal(42, ok.Value);
        Assert.Equal(CircuitState.Closed, s.Health("m").State);

        // State persisted atomically and reloaded.
        Assert.Equal(CircuitState.Closed, new SentinelEngine(StateFile).Health("m").State);
    }

    [Fact]
    public async Task Timeout_is_enforced()
    {
        var s = new SentinelEngine(null);
        var r = await s.RunAsync("slow", async ct => { await Task.Delay(5000, ct); return 1; }, TimeSpan.FromMilliseconds(50));
        Assert.Equal("sentinel.timeout", r.Code);
    }

    [Fact]
    public void Watchdog_detects_hang()
    {
        var w = new Watchdog(_time) { HangThreshold = TimeSpan.FromSeconds(10) };
        Assert.False(w.IsHung);
        _time.Now = _time.Now.AddSeconds(11);
        Assert.True(w.IsHung);
        w.Beat();
        Assert.False(w.IsHung);
    }
}

public class GateAndToolsTests
{
    [Fact]
    public void One_interface_only_safe_mode_and_invalid_locations_stop_changes()
    {
        var store = new InMemorySettingsStore();
        var gate = new ModificationGate(store, () => false, () => true);
        Assert.Equal(RefusalCodes.None, gate.CheckModificationsAllowed());
        store.Save(store.Current with { Mode = AppMode.Advanced }); // legacy value from 1.0 settings: ignored
        Assert.Equal(RefusalCodes.None, gate.CheckModificationsAllowed());
        Assert.Equal(RefusalCodes.SafeMode, new ModificationGate(store, () => true, () => true).CheckModificationsAllowed());
        Assert.Equal(RefusalCodes.LocationsUnknown, new ModificationGate(store, () => false, () => false).CheckModificationsAllowed());
    }

    [Theory]
    [InlineData("MsiExec.exe /I{12345678-1234-1234-1234-123456789ABC}", null, "msiexec.exe", "/x {12345678-1234-1234-1234-123456789ABC}")]
    [InlineData("\"C:\\Program Files\\App\\unins000.exe\"", null, "C:\\Program Files\\App\\unins000.exe", "")]
    [InlineData("C:\\Program Files\\App X\\uninstall.exe /uninstall", null, "C:\\Program Files\\App X\\uninstall.exe", "/uninstall")]
    [InlineData(null, "{12345678-1234-1234-1234-123456789ABC}", "msiexec.exe", "/x {12345678-1234-1234-1234-123456789ABC}")]
    public void Uninstaller_uses_the_official_command_interactively(string? cmd, string? code, string exe, string args)
    {
        var t = OfficialTools.Uninstaller(cmd, code)!;
        Assert.Equal(exe, t.FileName);
        Assert.Equal(args, t.Arguments);
        Assert.DoesNotContain("/quiet", t.Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/qn", t.Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.False(t.Elevated); // TITAN never asks for administrator rights itself
        // An .exe uninstaller goes through the Windows shell, so one that needs administrator rights gets Windows' own prompt
        // (a plain start fails with error 740); msiexec asks for itself.
        Assert.Equal(!exe.Equals("msiexec.exe", StringComparison.Ordinal), t.ShellExecute);
    }

    [Theory]
    [InlineData("\\\\server\\share\\evil.exe")]
    [InlineData("rundll32.exe shell32.dll,Control_RunDLL")]
    [InlineData("cmd /c del C:\\*")]
    [InlineData("")]
    public void Suspicious_uninstall_strings_are_refused(string cmd) => Assert.Null(OfficialTools.Uninstaller(cmd, null));

    [Fact]
    public void Only_whitelisted_settings_pages_and_valid_winget_ids()
    {
        Assert.NotNull(OfficialTools.SettingsPage("ms-settings:privacy"));
        Assert.Null(OfficialTools.SettingsPage("ms-settings:developers"));
        Assert.Null(OfficialTools.SettingsPage("file:///C:/Windows/System32/cmd.exe"));
        Assert.NotNull(OfficialTools.WingetUpgrade("Mozilla.Firefox"));
        Assert.Null(OfficialTools.WingetUpgrade("x\" & calc"));
        Assert.Contains("--interactive", OfficialTools.WingetUpgrade("7zip.7zip")!.Arguments, StringComparison.Ordinal);
        Assert.True(OfficialTools.SystemFileChecker().Elevated);
        Assert.False(OfficialTools.DiskCleanup().Elevated);
    }
}

public class WingetParserTests
{
    private static string Fixture(string n) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "winget", n));

    [Fact]
    public void Parses_english_table_including_truncated_names()
    {
        var p = WingetParser.ParseUpgradeTable(Fixture("upgrade-en.txt"));
        Assert.Equal(4, p.Count);
        Assert.Equal("Mozilla.Firefox.it", p[0].Id);
        Assert.Equal("133.0", p[0].Available);
        Assert.Contains(p, x => x.Id == "7zip.7zip" && x.Version == "23.01");
        Assert.Contains(p, x => x.Id == "VideoLAN.VLC" && x.Source == "winget");
        Assert.Contains(p, x => x.Id == "Microsoft.VCRedist.2015+.x64" && x.Version == "14.38.33135.0" && x.Available == "14.40.33810.0");
    }

    [Fact]
    public void Names_with_wide_characters_never_shift_the_id()
    {
        var p = WingetParser.ParseUpgradeTable(Fixture("upgrade-cjk.txt"));
        Assert.Equal(6, p.Count);
        Assert.Equal(("⚡ Booster", "Example.Booster", "1.1"), (p[4].Name, p[4].Id, p[4].Available)); // wide BMP emoji
        Assert.Equal(("𝕄𝕦𝕤𝕚𝕔𝕒𝕝 Studio", "Example.Musical", "1.1"), (p[5].Name, p[5].Id, p[5].Available)); // narrow supplementary letters
        Assert.Equal(("微信", "Tencent.WeChat", "3.9.12.51"), (p[0].Name, p[0].Id, p[0].Available));
        Assert.Equal(("ＦＵＬＬ Width Tool", "Example.FullWidth"), (p[1].Name, p[1].Id));
        Assert.Equal(("🎵 Music Tagger", "Example.MusicTagger"), (p[2].Name, p[2].Id));
        Assert.Equal("VideoLAN.VLC", p[3].Id);
    }

    [Fact]
    public void Parses_italian_table_with_spinner_noise()
    {
        var p = WingetParser.ParseUpgradeTable(Fixture("upgrade-it.txt"));
        Assert.Equal(2, p.Count);
        Assert.Equal("Notepad++.Notepad++", p[0].Id);
        Assert.Equal("3.12.8", p[1].Available);
    }

    [Fact]
    public void No_table_means_no_packages() => Assert.Empty(WingetParser.ParseUpgradeTable(Fixture("none.txt")));
}

public class ChecksumAndRenameTests
{
    [Fact]
    public async Task Sha256_matches_known_vector()
    {
        using var s = new MemoryStream("abc"u8.ToArray());
        var h = await Checksum.ComputeAsync(s, HashAlgorithmKind.Sha256, null, CancellationToken.None);
        Assert.Equal("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", h);
        Assert.True(Checksum.Matches(h, "ba7816bf 8f01cfea-414140de5dae2223b00361a396177a9cb410ff61f20015ad"));
        Assert.False(Checksum.Matches(h, "ba78"));
    }

    [Fact]
    public void Rename_preview_detects_conflicts_and_invalid_names()
    {
        var folder = @"C:\Users\mario\Pictures";
        var p = BatchRename.Preview(folder, ["b.jpg", "a.jpg"], new RenameRule(Prefix: "Vacanza_", Numbering: true));
        Assert.Equal(new[] { "Vacanza_a_001.jpg", "Vacanza_b_002.jpg" }, p.Select(x => x.NewName));
        Assert.All(p, x => Assert.Null(x.ProblemCode));

        var dup = BatchRename.Preview(folder, ["a.jpg", "b.jpg"], new RenameRule(Find: "a", ReplaceWith: "b"));
        Assert.Contains(dup, x => x.ProblemCode == "rename.target-exists" || x.ProblemCode == "rename.duplicate-new-name");

        var bad = BatchRename.Preview(folder, ["a.jpg"], new RenameRule(Suffix: "..\\x"));
        Assert.NotNull(bad.Single().ProblemCode);

        var reserved = BatchRename.Preview(folder, ["a.txt"], new RenameRule(Find: "a", ReplaceWith: "CON"));
        Assert.Equal("path.reserved-device-name", reserved.Single().ProblemCode);
    }

    [Fact]
    public void Rename_plan_is_transactional_and_refuses_conflicts()
    {
        var fs = new InMemoryFileSystem();
        var folder = @"C:\Users\mario\Pictures";
        fs.AddFile(folder + @"\a.jpg");
        var preview = BatchRename.Preview(folder, ["a.jpg"], new RenameRule(Prefix: "x_"));
        var plan = BatchRename.CreatePlan(folder, preview, fs, DateTimeOffset.UtcNow);
        Assert.True(plan.Transactional);
        Assert.Single(plan.Actions);
        var conflicted = BatchRename.Preview(folder, ["a.jpg", "b.jpg"], new RenameRule(Find: "b", ReplaceWith: "a"));
        Assert.Throws<InvalidOperationException>(() => BatchRename.CreatePlan(folder, conflicted, fs, DateTimeOffset.UtcNow));
    }
}

public class DoctorTests
{
    private static SystemSnapshot Snap(long free = 50, double ramAvailPct = 50, int uptimeDays = 1) => new()
    {
        TimestampUtc = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
        RamTotalBytes = 100,
        RamAvailableBytes = (long)ramAvailPct,
        Disks = [new DiskInfo("C:\\", "", 100, free, true, "SSD", "NTFS")],
        Uptime = TimeSpan.FromDays(uptimeDays),
    };

    [Fact]
    public void Healthy_system_reports_nothing_found() =>
        Assert.Equal("doctor.nothing-found", SystemDoctor.Diagnose(Snap(), [], null).Single().Id);

    [Fact]
    public void Findings_come_only_from_measured_evidence()
    {
        var events = new List<EventEntry>
        {
            new(DateTimeOffset.UtcNow, "System", EventLevel.Critical, "Microsoft-Windows-Kernel-Power", 41, "x"),
            new(DateTimeOffset.UtcNow, "System", EventLevel.Error, "disk", 7, "bad block"),
        };
        var sec = new SecurityStatus([new AntivirusProduct("AV", false, true)], null, true, false, new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), [new FirewallProfile("Public", false)], null);
        var f = SystemDoctor.Diagnose(Snap(free: 3, ramAvailPct: 5, uptimeDays: 20), events, sec).Select(x => x.Id).ToList();
        Assert.Contains("doctor.disk-critical", f);
        Assert.Contains("doctor.ram-high", f);
        Assert.Contains("doctor.uptime-long", f);
        Assert.Contains("doctor.unexpected-shutdowns", f);
        Assert.Contains("doctor.disk-errors", f);
        Assert.Contains("doctor.antivirus-off", f);
        Assert.Contains("doctor.firewall-off", f);
        Assert.Contains("doctor.signatures-old", f);
        Assert.Equal(FindingSeverity.Problem, SystemDoctor.Diagnose(Snap(free: 3), [], null)[0].Severity);
    }
}

public sealed class SentinelConcurrencyTests
{
    [Fact]
    public async Task State_can_be_read_while_background_modules_update_it()
    {
        var s = new VoltMachyne.Titan.Core.Sentinel.SentinelEngine(null);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var writers = Enumerable.Range(0, 4).Select(w => Task.Run(async () =>
        {
            var i = 0;
            while (!stop.IsCancellationRequested)
            {
                await s.RunAsync($"m{w}.{i++ % 500}", _ => Task.FromResult(1), TimeSpan.FromSeconds(5), CancellationToken.None);
            }
        })).ToList();
        var reads = 0;
        while (!stop.IsCancellationRequested)
        {
            _ = s.State.Modules.Keys.ToList();
            _ = s.State.Modules.Values.Count(m => m.ConsecutiveFailures > 0);
            reads++;
        }

        await Task.WhenAll(writers);
        Assert.True(reads > 100);
    }
}
