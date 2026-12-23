using VoltMachyne.Titan.Core.Audit;
using VoltMachyne.Titan.Core.Storage;

namespace VoltMachyne.Titan.Core.Sentinel;

public enum CircuitState
{
    Closed,
    Open,
    HalfOpen,
}

public sealed record ModuleHealth(string ModuleId, CircuitState State, int ConsecutiveFailures, DateTimeOffset? OpenedUtc, string? LastError);

public sealed record SentinelState
{
    public int UncleanExits { get; init; }

    public bool SessionRunning { get; init; }

    public DateTimeOffset? LastStartUtc { get; init; }

    public Dictionary<string, ModuleHealth> Modules { get; init; } = new(StringComparer.Ordinal);
}

public sealed record ModuleResult<T>(bool Ok, T? Value, string Code)
{
    public static ModuleResult<T> Success(T value) => new(true, value, "ok");

    public static ModuleResult<T> Failure(string code) => new(false, default, code);
}

/// <summary>
/// Sentinel Engine: supervises ONLY this application's modules (timeouts, circuit breakers, safe mode after
/// repeated crashes, atomically persisted state). It does not repair Windows and never rewrites code.
/// </summary>
public sealed class SentinelEngine
{
    public const int FailuresToOpen = 3;
    public const int CrashesForSafeMode = 2;

    /// <summary>
    /// The timeouts are timer callbacks on the thread pool. On a 1–2 core PC a few stuck Windows calls (WMI, Restart Manager)
    /// can hold every pool thread, and .NET then adds threads only about twice a second: a 300 ms timeout fired after seconds.
    /// Keeping a few more threads ready (no work, no CPU while idle) keeps the timeout guarantee on weak PCs.
    /// </summary>
    public const int MinPoolThreads = 8;

    static SentinelEngine()
    {
        ThreadPool.GetMinThreads(out var workers, out var io);
        if (workers < MinPoolThreads)
        {
            ThreadPool.SetMinThreads(MinPoolThreads, io);
        }
    }

    private readonly string? _stateFile;
    private readonly IAuditLog? _audit;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private SentinelState _state;

    public SentinelEngine(string? stateFile, IAuditLog? audit = null, TimeProvider? time = null)
    {
        _stateFile = stateFile;
        _audit = audit;
        _time = time ?? TimeProvider.System;
        _state = stateFile is null ? new SentinelState() : AtomicFile.ReadJson(stateFile, () => new SentinelState());
    }

    public event EventHandler? StateChanged;

    /// <summary>A module did not answer in time, failed, or is suspended (moduleId, reason code). Pages show «Riprova».</summary>
    public event EventHandler<(string ModuleId, string Code)>? ModuleUnavailable;

    public TimeSpan Cooldown { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>True when the previous sessions crashed repeatedly: only read-only analysis is allowed.</summary>
    public bool SafeMode { get; private set; }

    private volatile bool _forcedSafeMode;

    /// <summary>Safe mode for the rest of this session (a hang, an unexpected error). Listeners are told when it changes.</summary>
    public bool ForcedSafeMode
    {
        get => _forcedSafeMode;
        set
        {
            if (_forcedSafeMode == value)
            {
                return;
            }

            _forcedSafeMode = value;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool InSafeMode => SafeMode || ForcedSafeMode;

    public SentinelState State
    {
        get
        {
            // A copy: callers (the UI) read it without the lock while background work keeps updating the live state.
            lock (_lock)
            {
                return _state with { Modules = new Dictionary<string, ModuleHealth>(_state.Modules, StringComparer.Ordinal) };
            }
        }
    }

    /// <summary>Call at application start. Detects an unclean previous exit and decides on safe mode.</summary>
    public void BeginSession()
    {
        lock (_lock)
        {
            var crashes = _state.SessionRunning ? _state.UncleanExits + 1 : 0;
            SafeMode = crashes >= CrashesForSafeMode;
            _state = _state with { UncleanExits = crashes, SessionRunning = true, LastStartUtc = _time.GetUtcNow() };
            Persist();
        }

        Flush();

        if (SafeMode)
        {
            _audit?.Write("sentinel", "safe-mode", "entered", detail: $"unclean exits: {_state.UncleanExits}");
        }
    }

    /// <summary>Hangs seen this session (the UI thread or a module did not answer within the watchdog threshold).</summary>
    public int HangsDetected { get; private set; }

    /// <summary>
    /// A hang over the watchdog threshold: the app switches to safe mode (read-only, no new operations) instead of carrying
    /// on in a degraded state, and records it. Safe mode lasts until the app is restarted.
    /// </summary>
    public void ReportHang(string where, TimeSpan duration)
    {
        lock (_lock)
        {
            HangsDetected++;
            _forcedSafeMode = true; // told below, outside the lock
        }

        _audit?.Write("sentinel", "hang", "safe-mode", detail: $"{where}: {duration.TotalMilliseconds:0} ms");
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Call on normal shutdown.</summary>
    public void EndSession()
    {
        lock (_lock)
        {
            _state = _state with { SessionRunning = false, UncleanExits = 0 };
            Persist();
        }

        Flush();
    }

    public void ResetModule(string moduleId)
    {
        lock (_lock)
        {
            _state.Modules.Remove(moduleId);
            Persist();
        }

        Flush();

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public ModuleHealth Health(string moduleId)
    {
        lock (_lock)
        {
            return Current(moduleId);
        }
    }

    /// <summary>Runs module work with a timeout behind the module's circuit breaker.</summary>
    /// <param name="pausable">
    /// Only for scans that wait at the resource governor's checkpoints (cleaner, files, duplicates, plugins): time spent
    /// paused does not count, up to a hard ceiling. Every other module (WMI, services, metrics…) keeps its plain limit.
    /// </param>
    public async Task<ModuleResult<T>> RunAsync<T>(string moduleId, Func<CancellationToken, Task<T>> work, TimeSpan timeout, CancellationToken cancellationToken = default, bool pausable = false)
    {
        ArgumentNullException.ThrowIfNull(work);
        var open = false;
        lock (_lock)
        {
            var h = Current(moduleId);
            if (h.State == CircuitState.Open)
            {
                // A clock that went back (now before the opening) or a missing time never keeps a module off for longer
                // than the cool-down: it gets its half-open trial.
                var now = _time.GetUtcNow();
                if (h.OpenedUtc is not { } o || now < o || now - o >= Cooldown)
                {
                    _state.Modules[moduleId] = h with { State = CircuitState.HalfOpen };
                }
                else
                {
                    open = true;
                }
            }
        }

        if (open)
        {
            ModuleUnavailable?.Invoke(this, (moduleId, "sentinel.circuit-open"));
            return ModuleResult<T>.Failure("sentinel.circuit-open");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var stopClock = new CancellationTokenSource();
        if (!pausable || IsPaused is not { } isPaused)
        {
            cts.CancelAfter(timeout);
        }
        else
        {
            // Hard ceiling even when paused all along: a stuck call can never hang the page for ever.
            cts.CancelAfter(timeout * 4 > timeout + TimeSpan.FromHours(2) ? timeout * 4 : timeout + TimeSpan.FromHours(2));
            // Time spent paused (a music program open, battery, fullscreen, the tray pause) is the user's choice, never a
            // module that does not answer: only the time actually working counts toward the limit.
            _ = Task.Run(async () =>
            {
                var used = TimeSpan.Zero;
                var step = TimeSpan.FromMilliseconds(Math.Clamp(timeout.TotalMilliseconds / 20, 10, 500));
                try
                {
                    while (used < timeout)
                    {
                        await Task.Delay(step, stopClock.Token).ConfigureAwait(false);
                        bool paused;
                        try
                        {
                            paused = isPaused();
                        }
#pragma warning disable CA1031 // a failing pause check counts as «working»: the limit keeps running
                        catch (Exception)
#pragma warning restore CA1031
                        {
                            paused = false;
                        }

                        if (!paused)
                        {
                            used += step;
                        }
                    }

                    cts.Cancel();
                }
                catch (OperationCanceledException)
                {
                    // the work ended first
                }
                catch (ObjectDisposedException)
                {
                }
            }, CancellationToken.None);
        }

        try
        {
            // WaitAsync: the timeout holds even when the work ignores the token (e.g. a stuck WMI or Restart Manager call).
            var value = await work(cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
            Record(moduleId, null);
            return ModuleResult<T>.Success(value);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ModuleResult<T>.Failure("cancelled");
        }
        catch (OperationCanceledException)
        {
            Record(moduleId, "timeout");
            ModuleUnavailable?.Invoke(this, (moduleId, "sentinel.timeout"));
            return ModuleResult<T>.Failure("sentinel.timeout");
        }
#pragma warning disable CA1031 // Supervisor boundary: any module failure is contained and recorded.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Record(moduleId, ex.GetType().Name);
            ModuleUnavailable?.Invoke(this, (moduleId, "sentinel.module-error"));
            return ModuleResult<T>.Failure("sentinel.module-error");
        }
        finally
        {
            stopClock.Cancel();
        }
    }

    /// <summary>True while work is paused on purpose (see ResourceGovernor): that time does not count as a timeout.</summary>
    public Func<bool>? IsPaused { get; set; }

    private ModuleHealth Current(string id) =>
        _state.Modules.TryGetValue(id, out var h) && h is not null ? h : new ModuleHealth(id, CircuitState.Closed, 0, null, null);

    private void Record(string moduleId, string? error)
    {
        var changed = false;
        lock (_lock)
        {
            var h = Current(moduleId);
            ModuleHealth next;
            if (error is null)
            {
                next = new ModuleHealth(moduleId, CircuitState.Closed, 0, null, null);
            }
            else
            {
                var fails = h.ConsecutiveFailures + 1;
                var open = fails >= FailuresToOpen || h.State == CircuitState.HalfOpen;
                next = new ModuleHealth(moduleId, open ? CircuitState.Open : CircuitState.Closed, fails, open ? _time.GetUtcNow() : null, error);
            }

            changed = next != h;
            _state.Modules[moduleId] = next;
            if (changed)
            {
                Persist();
            }

            if (next.State == CircuitState.Open && h.State != CircuitState.Open)
            {
                _audit?.Write("sentinel", "circuit-open", error ?? "-", target: moduleId);
            }
        }

        if (changed)
        {
            Flush();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private readonly object _writeLock = new();
    private SentinelState? _pending;

    /// <summary>Under <see cref="_lock"/>: takes a copy to write. The disk write itself happens in <see cref="Flush"/>, outside the lock.</summary>
    private void Persist()
    {
        if (_stateFile is not null)
        {
            _pending = _state with { Modules = new Dictionary<string, ModuleHealth>(_state.Modules, StringComparer.Ordinal) };
        }
    }

    /// <summary>
    /// Writes the latest state. A file that cannot be written (antivirus, indexer, full disk) never turns a module's
    /// result into an error and never stops the app from starting: the state stays in memory and the next change retries.
    /// </summary>
    private void Flush()
    {
        if (_stateFile is null)
        {
            return;
        }

        lock (_writeLock)
        {
            SentinelState? snap;
            lock (_lock)
            {
                snap = _pending;
                _pending = null;
            }

            if (snap is null)
            {
                return;
            }

            try
            {
                AtomicFile.WriteJson(_stateFile, snap);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lock (_lock)
                {
                    _pending ??= snap; // retried with the next change
                }
            }
        }
    }
}

/// <summary>UI watchdog: the UI thread calls <see cref="Beat"/>; a background check reports a hang without killing anything.</summary>
public sealed class Watchdog
{
    private readonly TimeProvider _time;
    private long _lastBeatTicks;

    public Watchdog(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        Beat();
    }

    public TimeSpan HangThreshold { get; set; } = TimeSpan.FromSeconds(2);

    public void Beat() => Interlocked.Exchange(ref _lastBeatTicks, _time.GetUtcNow().UtcTicks);

    public bool IsHung => _time.GetUtcNow().UtcTicks - Interlocked.Read(ref _lastBeatTicks) > HangThreshold.Ticks;
}
