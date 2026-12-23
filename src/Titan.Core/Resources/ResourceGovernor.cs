namespace VoltMachyne.Titan.Core.Resources;

public enum ResourceProfile
{
    /// <summary>For very weak PCs (1 core or about 2 GB of RAM): one worker, smallest buffers, sensors every 5 s, no animations.</summary>
    VeryLow,
    LowPower,
    Balanced,
    Performance,
}

[Flags]
public enum PauseReason
{
    None = 0,
    Fullscreen = 1,
    DawRunning = 2,
    OnBattery = 4,
    User = 8,
}

/// <summary>Reports conditions under which background work must pause (fullscreen app, DAW running, on battery).</summary>
public interface IActivityMonitor
{
    PauseReason CurrentConditions();
}

public sealed class NoActivityMonitor : IActivityMonitor
{
    public PauseReason CurrentConditions() => PauseReason.None;
}

public sealed record ResourceLimits(int MaxParallelism, int HashBufferBytes, int ItemsBetweenYields, TimeSpan YieldDelay, int ChannelCapacity, double CpuBudget = 0.25);

/// <summary>
/// Keeps the whole process under a share of the machine's total CPU (all cores together). Every 100 ms it compares the
/// CPU time the process used with the wall time; when the share is over budget it returns how long to sleep so the
/// average falls back to the budget. Cheap when called often (one clock read).
/// </summary>
public sealed class CpuThrottle
{
    public static readonly TimeSpan Window = TimeSpan.FromMilliseconds(100);

    private readonly Func<TimeSpan> _processCpu;
    private readonly TimeProvider _time;
    private readonly int _cores;
    private readonly object _lock = new();
    private long _windowStartTicks;
    private TimeSpan _windowStartCpu;

    public CpuThrottle(Func<TimeSpan>? processCpu = null, TimeProvider? time = null, int? processorCount = null)
    {
        _processCpu = processCpu ?? (() => System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime);
        _time = time ?? TimeProvider.System;
        _cores = Math.Max(1, processorCount ?? Environment.ProcessorCount);
        _windowStartTicks = _time.GetTimestamp();
        _windowStartCpu = _processCpu();
    }

    /// <summary>Delay needed now to stay within <paramref name="budget"/> (0..1 of all cores). Zero most of the time.</summary>
    public TimeSpan DelayFor(double budget)
    {
        lock (_lock)
        {
            var wall = _time.GetElapsedTime(_windowStartTicks);
            if (wall < Window)
            {
                return TimeSpan.Zero;
            }

            var cpu = _processCpu();
            var used = cpu - _windowStartCpu;
            _windowStartTicks = _time.GetTimestamp();
            _windowStartCpu = cpu;
            var allowed = wall.TotalMilliseconds * _cores * Math.Clamp(budget, 0.01, 1.0);
            if (used.TotalMilliseconds <= allowed)
            {
                return TimeSpan.Zero;
            }

            // Sleep long enough that (used) / (wall + delay) == budget share, capped so cancellation stays quick.
            var needed = (used.TotalMilliseconds / (_cores * Math.Clamp(budget, 0.01, 1.0))) - wall.TotalMilliseconds;
            return TimeSpan.FromMilliseconds(Math.Clamp(needed, 0, 500));
        }
    }
}

/// <summary>
/// Central throttle for background work: bounded parallelism, cooperative yields, pause while a fullscreen
/// application or a DAW runs or the PC is on battery (each can be disabled in settings), and cancellation.
/// </summary>
public sealed class ResourceGovernor
{
    private readonly IActivityMonitor _monitor;
    private volatile bool _userPaused;

    public ResourceGovernor(IActivityMonitor monitor, ResourceProfile profile = ResourceProfile.Balanced, CpuThrottle? throttle = null)
    {
        _monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
        Profile = profile;
        Throttle = throttle ?? new CpuThrottle();
    }

    public CpuThrottle Throttle { get; }

    private long _throttledTicks;

    /// <summary>Total time background work slept to respect the CPU budget (measurement).</summary>
    public TimeSpan ThrottledTime => TimeSpan.FromTicks(Interlocked.Read(ref _throttledTicks));

    public event EventHandler<PauseReason>? PauseStateChanged;

    public ResourceProfile Profile { get; set; }

    public PauseReason EnabledPauseReasons { get; set; } = PauseReason.Fullscreen | PauseReason.DawRunning | PauseReason.OnBattery | PauseReason.User;

    public PauseReason LastPauseReason { get; private set; }

    public ResourceLimits Limits => LimitsFor(Profile, Environment.ProcessorCount);

    /// <summary>
    /// Workers scale with the logical cores, capped by the profile: never more than a quarter of the cores on Balanced
    /// (max 3) or half on Performance (max 8), so the PC always keeps most of its cores for the user.
    /// </summary>
    public static ResourceLimits LimitsFor(ResourceProfile profile, int logicalCores) => profile switch
    {
        ResourceProfile.VeryLow => new ResourceLimits(1, 32 * 1024, 100, TimeSpan.FromMilliseconds(25), 32, CpuBudget: 0.10),
        ResourceProfile.LowPower => new ResourceLimits(1, 64 * 1024, 200, TimeSpan.FromMilliseconds(15), 64, CpuBudget: 0.10),
        ResourceProfile.Performance => new ResourceLimits(Math.Clamp(logicalCores / 2, 1, 8), 1024 * 1024, 5000, TimeSpan.Zero, 512, CpuBudget: 0.50),
        _ => new ResourceLimits(Math.Clamp(logicalCores / 4, 1, 3), 256 * 1024, 1000, TimeSpan.FromMilliseconds(2), 128, CpuBudget: 0.25),
    };

    /// <summary>How often the sensors are read: every second, every 5 s on the very-low tier.</summary>
    public static TimeSpan SensorInterval(ResourceProfile profile) => profile == ResourceProfile.VeryLow ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(1);

    /// <summary>The user's own pause (the tray's «Pausa analisi»), apart from any automatic one.</summary>
    public bool UserPaused => _userPaused;

    public void SetUserPaused(bool paused)
    {
        _userPaused = paused;
        Evaluate();
    }

    /// <summary>
    /// Fresh pause check for the supervisor's clock: reads the conditions now, never the last stored reason (which nothing
    /// may refresh while a metrics reading hangs).
    /// </summary>
    public bool IsPausedNow() => Evaluate() != PauseReason.None;

    public PauseReason Evaluate()
    {
        var r = _monitor.CurrentConditions();
        if (_userPaused)
        {
            r |= PauseReason.User;
        }

        r &= EnabledPauseReasons;
        if (r != LastPauseReason)
        {
            LastPauseReason = r;
            PauseStateChanged?.Invoke(this, r);
        }

        return r;
    }

    /// <summary>Waits while any enabled pause condition holds. Polls every <paramref name="poll"/>.</summary>
    public async Task WaitIfPausedAsync(CancellationToken cancellationToken, TimeSpan? poll = null)
    {
        while (Evaluate() != PauseReason.None)
        {
            await Task.Delay(poll ?? TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
        }
    }

    public const double BackgroundShare = 0.6;

    [ThreadStatic]
    private static bool t_background;

    /// <summary>
    /// Background work threads run one step below the window's thread, so on a 1-core PC the window gets the processor
    /// as soon as it needs it instead of waiting for a work thread's time slice (long on Windows Server). Never applied
    /// to a thread with a synchronization context (the window's thread).
    /// </summary>
    public static void MarkBackgroundThread()
    {
        if (t_background || SynchronizationContext.Current is not null)
        {
            return;
        }

        t_background = true;
        try
        {
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        }
        catch (ThreadStateException)
        {
            // the thread is ending: nothing to lower
        }
        catch (PlatformNotSupportedException)
        {
            // not available on this platform
        }
    }

    /// <summary>Sleeps when the process is over the profile's CPU budget. Call it inside tight loops (hashing).</summary>
    public async ValueTask ThrottleAsync(CancellationToken cancellationToken)
    {
        MarkBackgroundThread();
        // Background work gets 60% of the budget: the window, the system calls and the GC use the rest.
        var d = Throttle.DelayFor(Limits.CpuBudget * BackgroundShare);
        if (d > TimeSpan.Zero)
        {
            Interlocked.Add(ref _throttledTicks, d.Ticks);
            await Task.Delay(d, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Cheap per-item checkpoint for scanners: cancellation, periodic yield and pause.</summary>
    public async ValueTask CheckpointAsync(long itemIndex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var l = Limits;
        await ThrottleAsync(cancellationToken).ConfigureAwait(false);
        if (itemIndex % l.ItemsBetweenYields == 0)
        {
            await WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);
            if (l.YieldDelay > TimeSpan.Zero)
            {
                await Task.Delay(l.YieldDelay, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
