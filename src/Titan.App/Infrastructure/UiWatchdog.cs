using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using VoltMachyne.Titan.Core.Sentinel;

namespace VoltMachyne.Titan.App.Infrastructure;

/// <summary>
/// Watches the UI thread from a background thread: it posts an empty job at input priority and measures how long the
/// window takes to run it. Over 2 s the Sentinel is told, and the app switches to safe mode (read-only) instead of
/// carrying on frozen. Normally it checks once a second (no faster polling); the CI probe uses a shorter interval.
/// </summary>
internal sealed class UiWatchdog : IDisposable
{
    private const int MaxSamples = 100_000;
    private readonly Dispatcher _dispatcher;
    private readonly SentinelEngine _sentinel;
    private readonly TimeSpan _interval;
    private readonly Thread _thread;
    private readonly object _lock = new();
    private readonly List<double> _samples = [];
    private readonly List<SlowSample> _slow = [];
    private readonly List<double> _normalSamples = [];
    private readonly IntPtr _uiThread;
    private readonly uint _uiThreadId;

    /// <summary>CI probe only: when the window is 100 ms late, read which programs and threads use the CPU (see CpuSnapshot).</summary>
    public bool ExplainSlowSamples { get; set; }
    private volatile bool _stop;
    private volatile bool _recording;
    private double _normalMs = -1;

    /// <summary>
    /// A late answer from the window, with who used the CPU meanwhile: the window's own thread, the rest of Titan, or
    /// neither (then other programs had the processor).
    /// </summary>
    public sealed record SlowSample(double Ms, double UiThreadCpuMs, double ProcessCpuMs, double SinceStartS, string? Who, double? NormalMessageMs, long AtTick = 0);

    public UiWatchdog(Dispatcher dispatcher, SentinelEngine sentinel, TimeSpan interval)
    {
        _dispatcher = dispatcher;
        _sentinel = sentinel;
        _interval = interval;
        // Created on the window's thread: keep a handle to it so its CPU time can be read from the watchdog thread.
        _uiThreadId = GetCurrentThreadId();
        _uiThread = OpenThread(ThreadQueryLimitedInformation, false, _uiThreadId);
        _thread = new Thread(Run) { IsBackground = true, Name = "Titan UI watchdog", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public static TimeSpan HangThreshold => TimeSpan.FromSeconds(2);

    public int Hangs { get; private set; }

    public double MaxLatencyMs { get; private set; }

    /// <summary>Starts recording latencies (CI probe).</summary>
    public void StartRecording()
    {
        lock (_lock)
        {
            _samples.Clear();
        }

        _recording = true;
    }

    public IReadOnlyList<double> StopRecording()
    {
        _recording = false;
        lock (_lock)
        {
            return _samples.ToList();
        }
    }

    /// <summary>
    /// With <see cref="ExplainSlowSamples"/>: every recorded wait of a Normal-priority message (how clicks and keys
    /// reach the window), since the watchdog started.
    /// </summary>
    public IReadOnlyList<double> NormalSamples
    {
        get
        {
            lock (_lock)
            {
                return _normalSamples.ToList();
            }
        }
    }

    /// <summary>Recorded samples of 100 ms or more (at most 50).</summary>
    public IReadOnlyList<SlowSample> SlowSamples
    {
        get
        {
            lock (_lock)
            {
                return _slow.ToList();
            }
        }
    }

    private readonly Stopwatch _recordingSince = Stopwatch.StartNew();

    /// <summary>Seconds since the watchdog started (the time base of <see cref="SlowSample.SinceStartS"/>).</summary>
    public double ElapsedS => Math.Round(_recordingSince.Elapsed.TotalSeconds, 1);

    public void Dispose() => _stop = true;

    /// <summary>
    /// True while the window's thread waits on purpose (Windows logging off: running plans are given time to roll back).
    /// That wait is not a hang and never puts TITAN in safe mode.
    /// </summary>
    public bool WaitingOnPurpose { get; set; }

    private void Run()
    {
        while (!_stop)
        {
            _normalMs = -1;
            var uiBefore = ThreadCpuMs(_uiThread);
            var procBefore = ProcessCpuMs();
            var sw = Stopwatch.StartNew();
            ManualResetEventSlim? normalDone = null;
            using var done = new ManualResetEventSlim();
            try
            {
                _dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(done.Set));
                if (ExplainSlowSamples && _recording)
                {
                    // The same wait for a plain posted message (how clicks and keys arrive), recorded separately.
                    var posted = sw.Elapsed.TotalMilliseconds;
                    normalDone = new ManualResetEventSlim();
                    var nd = normalDone;
                    _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                    {
                        _normalMs = sw.Elapsed.TotalMilliseconds - posted;
                        nd.Set();
                    }));
                }
            }
            catch (InvalidOperationException)
            {
                return; // dispatcher shut down
            }

            CpuSnapshot.Snap? snapA = null;
            if (_recording && ExplainSlowSamples && !done.Wait(TimeSpan.FromMilliseconds(100)))
            {
                snapA = CpuSnapshot.Take();
            }

            if (!done.Wait(HangThreshold))
            {
                if (!WaitingOnPurpose)
                {
                    Hangs++;
                    _sentinel.ReportHang("ui", sw.Elapsed);
                }

                var back = false;
                while (!_stop && !back)
                {
                    back = done.Wait(TimeSpan.FromSeconds(1));
                }
            }

            var ms = sw.Elapsed.TotalMilliseconds;
            if (normalDone is not null)
            {
                var answered = normalDone.Wait(HangThreshold);
                normalDone.Dispose();
                if (_recording)
                {
                    lock (_lock)
                    {
                        _normalSamples.Add(answered ? _normalMs : HangThreshold.TotalMilliseconds);
                    }
                }
            }

            MaxLatencyMs = Math.Max(MaxLatencyMs, ms);
            if (_recording)
            {
                lock (_lock)
                {
                    if (_samples.Count < MaxSamples)
                    {
                        _samples.Add(ms);
                    }

                    if (ms >= 100 && _slow.Count < 50)
                    {
                        var who = snapA is null ? null : CpuSnapshot.Explain(snapA, CpuSnapshot.Take(), _uiThreadId);
                        _slow.Add(new SlowSample(Math.Round(ms, 1), Math.Round(ThreadCpuMs(_uiThread) - uiBefore, 1), Math.Round(ProcessCpuMs() - procBefore, 1),
                            Math.Round(_recordingSince.Elapsed.TotalSeconds, 1), who, _normalMs < 0 ? null : Math.Round(_normalMs, 1), Environment.TickCount64));
                    }
                }
            }

            Thread.Sleep(_interval);
        }
    }

    private const uint ThreadQueryLimitedInformation = 0x0800;

    private static double ThreadCpuMs(IntPtr thread) =>
        thread != IntPtr.Zero && GetThreadTimes(thread, out _, out _, out var k, out var u) ? (k + u) / 10_000.0 : 0;

    private static double ProcessCpuMs() =>
        GetProcessTimes(GetCurrentProcess(), out _, out _, out var k, out var u) ? (k + u) / 10_000.0 : 0;

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr OpenThread(uint access, bool inherit, uint threadId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);
}
