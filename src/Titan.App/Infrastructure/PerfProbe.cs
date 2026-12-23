using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using VoltMachyne.Titan.Presentation.ViewModels;

namespace VoltMachyne.Titan.App.Infrastructure;

/// <summary>
/// CI-only measurements on the real app (never used on a user's PC):
/// --perf-probe: UI latency while the real Files page analyses and searches duplicates in a large fixture folder,
/// process CPU share, memory, and how fast «Interrompi» stops a running search.
/// --soak: the same work repeated for N seconds, sampling memory, handles and threads to find leaks.
/// --lowend-probe: the "very low" PC (1 core, 1.5 GB, started by ci/windows/perf.ps1): start time, idle memory, the
/// automatic profile, and a real cleanup of 2 000 synthetic old files in the runner's temp folder (scan → preview →
/// confirmation answered by the CI → quarantine) with the window's latency recorded the whole time.
/// --perf-probe and --soak are read-only: the app stays in Simple mode, nothing is modified.
/// </summary>
internal static class PerfProbe
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static async Task<bool> RunProbeAsync(Dispatcher d, ShellViewModel shell, UiWatchdog dog, string fixture, string outFile)
    {
        await d.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(3000); // the first seconds after start: first sensor reading, first layout
        var startupMax = dog.MaxLatencyMs;
        var files = (FilesViewModel)shell.Pages["files"];
        shell.NavigateTo("files");
        files.Folder = fixture;
        files.MinSizeKb = 1;
        using var proc = Process.GetCurrentProcess();
        var cores = Environment.ProcessorCount;
        var cpu0 = proc.TotalProcessorTime;
        var wall = Stopwatch.StartNew();
        dog.StartRecording();
        var a = Stopwatch.StartNew();
        await files.AnalyzeAsync();
        var analyzeMs = a.Elapsed.TotalMilliseconds;
        var h = Stopwatch.StartNew();
        await files.FindDuplicatesAsync();
        var duplicatesMs = h.Elapsed.TotalMilliseconds;
        var samples = dog.StopRecording();
        var filesSamples = samples;
        proc.Refresh();
        var cpuShare = (proc.TotalProcessorTime - cpu0).TotalMilliseconds / (wall.Elapsed.TotalMilliseconds * cores);
        var groups = files.Groups.Count;
        var throttledMs = files.S.Governor.ThrottledTime.TotalMilliseconds;
        var filesSeen = files.Report?.TotalFiles ?? 0;

        // Audio plugins: a library of 5 000 synthetic plugins (copies of a small DLL renamed .vst3), list + filter + paging.
        var pluginDir = Path.Combine(Path.GetDirectoryName(fixture.TrimEnd('\\'))!, "TitanPlugins");
        var plugins = (PluginsViewModel)shell.Pages["plugins"];
        var pluginsFound = -1;
        IReadOnlyList<double> pluginSamples = [];
        double pluginsMs = 0;
        if (Directory.Exists(pluginDir))
        {
            shell.NavigateTo("plugins");
            dog.StartRecording();
            var pw = Stopwatch.StartNew();
            await plugins.AnalyzeRootsAsync([new VoltMachyne.Titan.Core.Plugins.PluginRoot(pluginDir, VoltMachyne.Titan.Core.Plugins.PluginRootKind.Any, "probe")]);
            pluginsMs = pw.Elapsed.TotalMilliseconds;
            pluginsFound = plugins.AllPlugins.Count;
            plugins.Filter = "P1";
            await d.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            plugins.Filter = string.Empty;
            plugins.ShowMore();
            await d.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(1500); // signatures are being checked in the background meanwhile
            pluginSamples = dog.StopRecording();
            samples = [.. samples, .. pluginSamples];
            shell.NavigateTo("files");
        }

        // Cancellation: start a new search, press «Interrompi» after 1 s, measure until the page is idle again.
        files.VerifyBytes = true;
        var task = files.FindDuplicatesAsync();
        await Task.Delay(1000);
        var wasRunning = !task.IsCompleted;
        var c = Stopwatch.StartNew();
        files.Cancel();
        await task;
        var cancelMs = c.Elapsed.TotalMilliseconds;

        proc.Refresh();
        var sorted = samples.OrderBy(x => x).ToList();
        var p99 = sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(sorted.Count * 0.99) - 1)];
        var max = sorted.Count == 0 ? 0 : sorted[^1];
        var problems = new List<string>();
        if (sorted.Count < 20)
        {
            problems.Add("too few latency samples: " + sorted.Count);
        }

        if (max >= 100)
        {
            problems.Add($"UI latency {max:0} ms >= 100 ms");
        }

        if (!wasRunning)
        {
            problems.Add("search finished before cancel: fixture too small");
        }

        if (Directory.Exists(pluginDir) && pluginsFound != 5000)
        {
            problems.Add($"plugins found {pluginsFound} instead of 5000");
        }

        if (cancelMs > 1000)
        {
            problems.Add($"cancel took {cancelMs:0} ms > 1000 ms");
        }

        if (dog.Hangs > 0)
        {
            problems.Add("watchdog hangs: " + dog.Hangs);
        }

        if (startupMax >= 1000)
        {
            problems.Add($"window blocked {startupMax:0} ms right after start");
        }

        var result = new
        {
            ok = problems.Count == 0,
            cores,
            filesInFixture = filesSeen,
            duplicateGroups = groups,
            analyzeMs = Math.Round(analyzeMs),
            duplicatesMs = Math.Round(duplicatesMs),
            pluginsFound,
            pluginsScanMs = Math.Round(pluginsMs),
            startupLatencyMaxMs = Math.Round(startupMax, 1),
            latencySamples = sorted.Count,
            filesLatencyMaxMs = filesSamples.Count == 0 ? 0 : Math.Round(filesSamples.Max(), 1),
            pluginsLatencyMaxMs = pluginSamples.Count == 0 ? 0 : Math.Round(pluginSamples.Max(), 1),
            slowDetails = dog.SlowSamples,
            latencyMaxMs = Math.Round(max, 1),
            latencyP99Ms = Math.Round(p99, 1),
            latencyMedianMs = sorted.Count == 0 ? 0 : Math.Round(sorted[sorted.Count / 2], 1),
            cpuSharePercent = Math.Round(cpuShare * 100, 1),
            throttledMs = Math.Round(throttledMs),
            cancelWasRunning = wasRunning,
            cancelMs = Math.Round(cancelMs),
            peakWorkingSetMb = Math.Round(proc.PeakWorkingSet64 / 1048576.0, 1),
            privateMb = Math.Round(proc.PrivateMemorySize64 / 1048576.0, 1),
            handles = proc.HandleCount,
            threads = proc.Threads.Count,
            priority = proc.PriorityClass.ToString(),
            problems,
        };
        await File.WriteAllTextAsync(outFile, JsonSerializer.Serialize(result, Json));
        return problems.Count == 0;
    }

    public static async Task<bool> RunLowEndAsync(Dispatcher d, ShellViewModel shell, UiWatchdog dog, Stopwatch sinceStart, string fixture, string outFile, TrayController? tray)
    {
        await d.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var startupMs = sinceStart.Elapsed.TotalMilliseconds;
        var s = shell.Cleaner.S;
        var profile = s.Settings.Current.Profile;
        var reason = s.Settings.Current.ProfileReason;

        // The start itself (first layout, first sensor reading, code being compiled) is judged like on the 2-core probe:
        // under 1 s. After that, the 100 ms limit holds: 20 s idle, then the cleanup.
        await Task.Delay(3000);
        var startupMaxMs = dog.MaxLatencyMs;
        var phases = new Dictionary<string, object>();
        // This method runs on the window's thread: currentThread: true is the compilation that froze the window.
        (TimeSpan Jit, TimeSpan UiJit, TimeSpan Gc, int G0, int G1, int G2) Mark() =>
            (System.Runtime.JitInfo.GetCompilationTime(), System.Runtime.JitInfo.GetCompilationTime(currentThread: true), GC.GetTotalPauseDuration(),
             GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
        void Phase(string name, (TimeSpan Jit, TimeSpan UiJit, TimeSpan Gc, int G0, int G1, int G2) from)
        {
            var to = Mark();
            phases[name] = new
            {
                endS = dog.ElapsedS,
                jitMs = Math.Round((to.Jit - from.Jit).TotalMilliseconds, 1),
                uiThreadJitMs = Math.Round((to.UiJit - from.UiJit).TotalMilliseconds, 1),
                gcPauseMs = Math.Round((to.Gc - from.Gc).TotalMilliseconds, 1),
                gen0 = to.G0 - from.G0,
                gen1 = to.G1 - from.G1,
                gen2 = to.G2 - from.G2,
            };
        }

        phases["start"] = new { jitMs = Math.Round(System.Runtime.JitInfo.GetCompilationTime().TotalMilliseconds, 1), gcPauseMs = Math.Round(GC.GetTotalPauseDuration().TotalMilliseconds, 1) };
        var m = Mark();
        // Real clicks and keys from Windows during idle, scan and cleanup (see RealInputProbe).
        using var input = RealInputProbe.Create(d, System.Windows.Application.Current.MainWindow, tray);
        input.Start();
        dog.StartRecording();
        await Task.Delay(17000);
        var idleSamples = dog.StopRecording();
        Phase("idle", m);
        var idleMaxMs = idleSamples.Count == 0 ? 0 : idleSamples.Max();
        using var proc = Process.GetCurrentProcess();
        proc.Refresh();
        var idleWorkingSetMb = proc.WorkingSet64 / 1048576.0;
        var idlePrivateMb = proc.PrivateMemorySize64 / 1048576.0;

        var before = Directory.Exists(fixture) ? Directory.GetFiles(fixture, "*", SearchOption.AllDirectories).Length : 0;
        var cleaner = shell.Cleaner;
        shell.NavigateTo("cleaning");
        input.Phase = "scan";
        dog.StartRecording();
        m = Mark();
        var w = Stopwatch.StartNew();
        await cleaner.ScanAsync();
        var scanMs = w.Elapsed.TotalMilliseconds;
        var scanSamples = dog.StopRecording();
        Phase("scan", m);
        dog.StartRecording();
        cleaner.Review();
        var planned = cleaner.PreviewItems.Count;
        var reviewSamples = dog.StopRecording();
        dog.StartRecording();
        input.Phase = "cleanup";
        m = Mark();
        w.Restart();
        await cleaner.Execute();
        await d.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var cleanMs = w.Elapsed.TotalMilliseconds;
        var executeSamples = dog.StopRecording();
        Phase("cleanup", m);
        input.Dispose();
        var real = input.Samples;
        var normal = dog.NormalSamples;
        List<double> samples = [.. scanSamples, .. reviewSamples, .. executeSamples];
        static double Max(IReadOnlyList<double> x) => x.Count == 0 ? 0 : Math.Round(x.Max(), 1);
        var left = Directory.Exists(fixture) ? Directory.GetFiles(fixture, "*", SearchOption.AllDirectories).Length : 0;
        proc.Refresh();
        var max = samples.Count == 0 ? 0 : samples.Max();

        var problems = new List<string>();
        if (Environment.ProcessorCount != 1)
        {
            problems.Add($"the app saw {Environment.ProcessorCount} cores instead of 1");
        }

        if (startupMs > 5000)
        {
            problems.Add($"start took {startupMs:0} ms > 5000 ms");
        }

        if (idleWorkingSetMb > 150)
        {
            problems.Add($"idle memory {idleWorkingSetMb:0} MB > 150 MB");
        }

        if (before < 2000)
        {
            problems.Add($"fixture has {before} files instead of 2000");
        }

        if (left > 0)
        {
            problems.Add($"{left} of {before} files still there after the cleanup");
        }

        if (startupMaxMs >= 1000)
        {
            problems.Add($"window blocked {startupMaxMs:0} ms right after start (limit 1000 ms)");
        }

        // 1-core tier (decision of the release coordinator): the limit is on how fast the window answers a plain
        // message, the way clicks and keys arrive, plus real input sent by Windows. The wait of an Input-priority job
        // (which WPF defers on purpose) is still measured and reported below as information.
        var normalMax = normal.Count == 0 ? 0 : normal.Max();
        if (normal.Count < 10)
        {
            problems.Add("too few message samples: " + normal.Count);
        }
        else if (normalMax >= 100)
        {
            problems.Add($"window answered a message after {normalMax:0} ms (limit 100 ms)");
        }

        static double P95(IReadOnlyList<double> x)
        {
            if (x.Count == 0)
            {
                return 0;
            }

            var o = x.Order().ToList();
            return o[Math.Min(o.Count - 1, (int)Math.Ceiling(o.Count * 0.95) - 1)];
        }

        var realMain = real.Where(x => x.Target == "main").Select(x => x.Ms).ToList();
        var realTray = real.Where(x => x.Target == "tray").Select(x => x.Ms).ToList();
        var realAll = real.Select(x => x.Ms).ToList();
        if (realMain.Count < 20)
        {
            problems.Add($"real input: only {realMain.Count} samples on the main window ({input.MainMiss ?? "targeted"})");
        }

        if (!input.TrayAvailable)
        {
            problems.Add("real input: no notification area, the panel could not be tested");
        }
        else if (realTray.Count < 10)
        {
            problems.Add($"real input: only {realTray.Count} samples on the notification-area panel");
        }

        if (realAll.Count > 0 && (P95(realAll) > 100 || realAll.Max() > 250))
        {
            problems.Add($"real input: p95 {P95(realAll):0} ms (limit 100), max {realAll.Max():0} ms (limit 250)");
        }

        if (samples.Count < 10)
        {
            problems.Add("too few latency samples: " + samples.Count);
        }

        var result = new
        {
            ok = problems.Count == 0,
            cores = Environment.ProcessorCount,
            profile = profile.ToString(),
            profileReason = reason,
            startupMs = Math.Round(startupMs),
            idleWorkingSetMb = Math.Round(idleWorkingSetMb, 1),
            idlePrivateMb = Math.Round(idlePrivateMb, 1),
            startupMaxLatencyMs = Math.Round(startupMaxMs, 1),
            idleMaxLatencyMs = Math.Round(idleMaxMs, 1),
            scanMaxLatencyMs = Max(scanSamples),
            previewMaxLatencyMs = Max(reviewSamples),
            cleanupMaxLatencyMs = Max(executeSamples),
            messageMaxLatencyMs = Math.Round(normalMax, 1),
            messageSamples = normal.Count,
            realInput = new
            {
                samples = realAll.Count,
                p95Ms = P95(realAll),
                maxMs = realAll.Count == 0 ? 0 : realAll.Max(),
                byPhaseAndTarget = real.GroupBy(x => x.Phase + "/" + x.Target + "/" + x.Kind)
                    .ToDictionary(g => g.Key, g => new { n = g.Count(), p95Ms = P95(g.Select(x => x.Ms).ToList()), maxMs = g.Max(x => x.Ms) }),
            },
            realInputMainMiss = input.MainMiss,
            realInputSwitchTicks = input.Switches,
            inputPriorityInfo = "the Input-priority wait below is information only for this tier",
            slowSamples = samples.Count(x => x >= 100),
            slowDetails = dog.SlowSamples,
            phases,
            gcMode = System.Runtime.GCSettings.IsServerGC ? "server" : "workstation",
            gcLatency = System.Runtime.GCSettings.LatencyMode.ToString(),
            readyToRun = IsReadyToRun(),
            tieredCompilation = AppContext.TryGetSwitch("System.Runtime.TieredCompilation", out var tiered) ? tiered : (bool?)null,
            filesBefore = before,
            filesLeft = left,
            previewRows = planned,
            scanMs = Math.Round(scanMs),
            cleanMs = Math.Round(cleanMs),
            maxLatencyMs = Math.Round(max, 1),
            latencySamples = samples.Count,
            quarantineItems = s.Quarantine.Items.Count,
            peakWorkingSetMb = Math.Round(proc.PeakWorkingSet64 / 1048576.0, 1),
            status = cleaner.Status,
            watchdogHangs = dog.Hangs,
            problems,
        };
        await File.WriteAllTextAsync(outFile, JsonSerializer.Serialize(result, Json));
        return problems.Count == 0;
    }

    /// <summary>True when this assembly was published precompiled (ReadyToRun): its code needs no compiling at start.</summary>
    private static bool IsReadyToRun()
    {
        try
        {
            using var pe = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(typeof(PerfProbe).Assembly.Location));
            return pe.PEHeaders.CorHeader?.ManagedNativeHeaderDirectory.Size > 0;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public static async Task<bool> RunSoakAsync(Dispatcher d, ShellViewModel shell, UiWatchdog dog, string fixture, int seconds, string outFile)
    {
        await d.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var files = (FilesViewModel)shell.Pages["files"];
        files.Folder = fixture;
        files.MinSizeKb = 1;
        using var proc = Process.GetCurrentProcess();
        var cores = Environment.ProcessorCount;
        var cpu0 = proc.TotalProcessorTime;
        var wall = Stopwatch.StartNew();
        var samples = new List<object>();
        (double Managed, double Private, int Handles, int Threads)? first = null;
        (double Managed, double Private, int Handles, int Threads) last = default;
        var nextSample = TimeSpan.FromSeconds(60); // warm-up: JIT, caches, first page visits
        var cycles = 0;
        dog.StartRecording();
        while (wall.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            foreach (var key in shell.Pages.Keys)
            {
                shell.NavigateTo(key);
                await shell.Pages[key].ActivateAsync();
            }

            shell.NavigateTo("files");
            await files.AnalyzeAsync();
            await files.FindDuplicatesAsync();
            cycles++;
            var pause = TimeSpan.FromSeconds(30);
            var until = wall.Elapsed + pause;
            while (wall.Elapsed < until && wall.Elapsed < TimeSpan.FromSeconds(seconds))
            {
                await Task.Delay(1000); // the window keeps ticking once a second meanwhile
                if (wall.Elapsed >= nextSample)
                {
                    nextSample += TimeSpan.FromSeconds(30);
                    var managed = GC.GetTotalMemory(forceFullCollection: true) / 1048576.0;
                    proc.Refresh();
                    last = (managed, proc.PrivateMemorySize64 / 1048576.0, proc.HandleCount, proc.Threads.Count);
                    first ??= last;
                    samples.Add(new { t = Math.Round(wall.Elapsed.TotalSeconds), managedMb = Math.Round(last.Managed, 1), privateMb = Math.Round(last.Private, 1), last.Handles, last.Threads });
                }
            }
        }

        var lat = dog.StopRecording().OrderBy(x => x).ToList();
        proc.Refresh();
        var cpuShare = (proc.TotalProcessorTime - cpu0).TotalMilliseconds / (wall.Elapsed.TotalMilliseconds * cores);
        var f = first ?? last;
        var problems = new List<string>();
        if (samples.Count < 3)
        {
            problems.Add("too few samples");
        }

        if (last.Managed - f.Managed > 20)
        {
            problems.Add($"managed memory grew {last.Managed - f.Managed:0.0} MB");
        }

        if (last.Private - f.Private > 60)
        {
            problems.Add($"private memory grew {last.Private - f.Private:0.0} MB");
        }

        if (last.Handles - f.Handles > 200)
        {
            problems.Add($"handles grew by {last.Handles - f.Handles}");
        }

        if (last.Threads - f.Threads > 10)
        {
            problems.Add($"threads grew by {last.Threads - f.Threads}");
        }

        if (dog.Hangs > 0)
        {
            problems.Add("watchdog hangs: " + dog.Hangs);
        }

        var result = new
        {
            ok = problems.Count == 0,
            seconds = Math.Round(wall.Elapsed.TotalSeconds),
            cores,
            cycles,
            cpuSharePercent = Math.Round(cpuShare * 100, 1),
            latencyMaxMs = lat.Count == 0 ? 0 : Math.Round(lat[^1], 1),
            latencyP99Ms = lat.Count == 0 ? 0 : Math.Round(lat[Math.Min(lat.Count - 1, (int)Math.Ceiling(lat.Count * 0.99) - 1)], 1),
            managedGrowthMb = Math.Round(last.Managed - f.Managed, 1),
            privateGrowthMb = Math.Round(last.Private - f.Private, 1),
            handleGrowth = last.Handles - f.Handles,
            threadGrowth = last.Threads - f.Threads,
            peakWorkingSetMb = Math.Round(proc.PeakWorkingSet64 / 1048576.0, 1),
            samples,
            problems,
        };
        await File.WriteAllTextAsync(outFile, JsonSerializer.Serialize(result, Json));
        return problems.Count == 0;
    }
}
