using VoltMachyne.Titan.Core.Resources;

namespace VoltMachyne.Titan.Core.Tests;

/// <summary>CPU budget of the profiles: the app must never be felt on the PC.</summary>
public sealed class ResponsivenessTests
{
    private sealed class ManualTime : TimeProvider
    {
        public long Ticks { get; set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Ticks;

        public void Advance(TimeSpan t) => Ticks += t.Ticks;
    }

    [Fact]
    public void Throttle_sleeps_just_enough_to_bring_the_process_back_to_its_budget()
    {
        var time = new ManualTime();
        var cpu = TimeSpan.Zero;
        var t = new CpuThrottle(() => cpu, time, processorCount: 4);
        time.Advance(TimeSpan.FromMilliseconds(100));
        cpu += TimeSpan.FromMilliseconds(200); // 2 of 4 cores busy = 50 %
        var d = t.DelayFor(0.25);
        Assert.Equal(100, d.TotalMilliseconds, 1); // 200 ms CPU over 200 ms wall x 4 cores = 25 %
    }

    [Fact]
    public void Throttle_does_nothing_under_budget_or_inside_the_window()
    {
        var time = new ManualTime();
        var cpu = TimeSpan.Zero;
        var t = new CpuThrottle(() => cpu, time, processorCount: 2);
        time.Advance(TimeSpan.FromMilliseconds(50));
        cpu += TimeSpan.FromMilliseconds(100);
        Assert.Equal(TimeSpan.Zero, t.DelayFor(0.25)); // window not elapsed yet
        time.Advance(TimeSpan.FromMilliseconds(150));
        Assert.Equal(TimeSpan.Zero, t.DelayFor(0.25)); // 100 ms over 200 ms x 2 cores = 25 %: on budget
    }

    [Fact]
    public void Throttle_delay_is_capped_so_cancellation_stays_quick()
    {
        var time = new ManualTime();
        var cpu = TimeSpan.Zero;
        var t = new CpuThrottle(() => cpu, time, processorCount: 1);
        time.Advance(TimeSpan.FromSeconds(1));
        cpu += TimeSpan.FromSeconds(1);
        Assert.Equal(500, t.DelayFor(0.10).TotalMilliseconds, 1);
    }

    [Theory]
    [InlineData(ResourceProfile.LowPower, 0.10)]
    [InlineData(ResourceProfile.Balanced, 0.25)]
    [InlineData(ResourceProfile.Performance, 0.50)]
    public void Profiles_have_a_cpu_budget_and_low_power_uses_one_worker(ResourceProfile profile, double budget)
    {
        var g = new ResourceGovernor(new NoActivityMonitor(), profile);
        Assert.Equal(budget, g.Limits.CpuBudget);
        Assert.InRange(g.Limits.MaxParallelism, 1, 4);
        if (profile == ResourceProfile.LowPower)
        {
            Assert.Equal(1, g.Limits.MaxParallelism);
        }

        if (profile == ResourceProfile.Balanced)
        {
            Assert.True(g.Limits.MaxParallelism <= Math.Max(1, Environment.ProcessorCount / 4));
        }
    }

    [Fact]
    public async Task Governor_throttles_a_busy_loop_to_its_budget()
    {
        var time = new ManualTime();
        var cpu = TimeSpan.Zero;
        var g = new ResourceGovernor(new NoActivityMonitor(), ResourceProfile.Balanced, new CpuThrottle(() => cpu, time, processorCount: 1));
        time.Advance(TimeSpan.FromMilliseconds(100));
        cpu += TimeSpan.FromMilliseconds(100); // 100 % of one core
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await g.ThrottleAsync(CancellationToken.None);
        Assert.True(sw.ElapsedMilliseconds >= 250, $"slept {sw.ElapsedMilliseconds} ms"); // 100/0.25 - 100 = 300 ms
    }

    [Fact]
    public async Task Sentinel_timeout_holds_even_if_the_call_ignores_cancellation()
    {
        var s = new Sentinel.SentinelEngine(null);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await s.RunAsync("stuck", _ => Task.Run(() =>
        {
            Thread.Sleep(3000); // a stuck Windows call that never looks at the token
            return 1;
        }), TimeSpan.FromMilliseconds(300));
        Assert.False(r.Ok);
        Assert.Equal("sentinel.timeout", r.Code);
        Assert.True(sw.ElapsedMilliseconds < 1500, $"took {sw.ElapsedMilliseconds} ms");
    }
}

public sealed class HangTests
{
    [Fact]
    public void A_reported_hang_moves_the_app_to_safe_mode_and_is_audited()
    {
        var audit = new MemoryAudit();
        var s = new Sentinel.SentinelEngine(null, audit);
        var changed = 0;
        s.StateChanged += (_, _) => changed++;
        Assert.False(s.InSafeMode);
        s.ReportHang("ui", TimeSpan.FromSeconds(2.5));
        Assert.True(s.InSafeMode);
        Assert.Equal(1, s.HangsDetected);
        Assert.Equal(1, changed);
        Assert.Contains(audit.Events, e => e.Contains("hang", StringComparison.Ordinal));
        var gate = new Settings.ModificationGate(new Settings.InMemorySettingsStore(new Settings.AppSettings { Mode = Settings.AppMode.Advanced }), () => s.InSafeMode, () => true);
        Assert.NotEqual(Operations.RefusalCodes.None, gate.CheckModificationsAllowed());
    }

    [Fact]
    public void Watchdog_threshold_is_two_seconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), new Sentinel.Watchdog().HangThreshold);
    }

    private sealed class MemoryAudit : Audit.IAuditLog
    {
        public List<string> Events { get; } = [];

        public void Write(string module, string evt, string outcome, string? operationId = null, string? target = null, string? detail = null) => Events.Add($"{module}:{evt}:{outcome}");

        public IReadOnlyList<Audit.AuditEntry> ReadRecent(int max) => [];
    }
}
