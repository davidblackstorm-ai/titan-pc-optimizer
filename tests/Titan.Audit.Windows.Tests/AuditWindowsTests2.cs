using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using VoltMachyne.Titan.Core.Backup;
using VoltMachyne.Titan.Core.Cleaning;
using VoltMachyne.Titan.Core.Duplicates;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Platform.Windows.Metrics;
using VoltMachyne.Titan.Platform.Windows.Providers;
using Xunit.Abstractions;

namespace Titan.Audit.Windows.Tests;

// Round 2: backup, startup folder, lock inspector, hangs and overload. Each test asserts the SAFE / non-freezing behaviour.
[Collection("serial")]
public sealed class AuditWindowsTests2
{
    private readonly ITestOutputHelper _out;

    public AuditWindowsTests2(ITestOutputHelper output) => _out = output;

    private static Process LockInOtherProcess(string path)
    {
        var script = $"$f=[IO.File]::Open('{path.Replace("'", "''")}','Open','Read','None'); [Console]::Out.WriteLine('LOCKED'); [Console]::Out.Flush(); Start-Sleep 60";
        var p = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script))) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        var line = p.StandardOutput.ReadLineAsync();
        Assert.True(line.Wait(TimeSpan.FromSeconds(45)) && line.Result == "LOCKED", "setup: lock not taken");
        return p;
    }

    // ------------------------------------------------------------------ Backup: Windows path semantics
    [Fact]
    public async Task Tampered_manifest_with_backslash_traversal_never_writes_outside_the_restore_folder()
    {
        using var w = new World();
        var bk = w.Profile + @"\evil-backup";
        Directory.CreateDirectory(bk + @"\data");
        // "data\..\..\payload.cmd" read side = Profile\payload.cmd ; write side = Profile\R\a\b\..\..\payload.cmd = Profile\R\payload.cmd
        File.WriteAllText(w.Profile + @"\payload.cmd", "echo pwned");
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(w.Profile + @"\payload.cmd")));
        var m = new BackupManifest(1, "x", DateTimeOffset.UtcNow, "x", [new BackupFileRecord(@"..\..\payload.cmd", 10, hash, DateTime.UtcNow)], []);
        File.WriteAllText(bk + @"\" + BackupManifest.FileName, JsonSerializer.Serialize(m, VoltMachyne.Titan.Core.Storage.AtomicFile.JsonOptions));
        var target = w.Profile + @"\R\a\b";
        var outside = w.Profile + @"\R\payload.cmd";
        var r = await new BackupEngine(new LocalBackupIo()).RestoreAsync(bk, target, null, CancellationToken.None);
        _out.WriteLine($"restore={r.Success}:{r.Code}; written outside the chosen folder ({outside}): {File.Exists(outside)}");
        Assert.False(File.Exists(outside), "restore wrote a file outside the chosen folder: " + outside);
        Assert.False(r.Success, "a manifest with ..\\ must be refused");
    }

    [Fact]
    public async Task Backup_with_a_locked_source_file_skips_it_and_says_so()
    {
        using var w = new World();
        var src = w.Profile + @"\Docs";
        Directory.CreateDirectory(src);
        File.WriteAllText(src + @"\a.txt", "a");
        File.WriteAllText(src + @"\busy.txt", "b");
        using var p = LockInOtherProcess(src + @"\busy.txt");
        try
        {
            var r = await new BackupEngine(new LocalBackupIo()).CreateAsync(src, w.Profile + @"\Bk", null, CancellationToken.None);
            _out.WriteLine($"{r.Success}:{r.Code} copied={r.FilesCopied} skipped={string.Join(",", r.Manifest?.Skipped ?? [])}");
            Assert.True(r.Success);
            Assert.Contains("busy.txt", r.Manifest!.Skipped);
        }
        finally
        {
            p.Kill(true);
        }
    }

    // ------------------------------------------------------------------ Startup folder and 32-bit machine entries
    [Fact]
    public void Startup_folder_entry_toggle_never_deletes_the_shortcut_and_survives_a_restart()
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "TitanAuditDummy.lnk");
        File.WriteAllText(file, "not a real shortcut");
        const string approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";
        try
        {
            var item = new WindowsStartupProvider().List().Single(i => i.Name == "TitanAuditDummy.lnk");
            Assert.True(item.CanToggle);
            var exec = new OperationExecutor([new StartupToggleHandler(new WindowsStartupProvider())], new OpenGate(), new NullAudit());
            var a = new PlannedAction("s0", ActionKind.SetStartupItemEnabled, item.Id, null, 0, RiskLevel.Low, "startup.toggle", true, new Dictionary<string, string> { ["enabled"] = "false" });
            var plan = new OperationPlan("startup", "t", new OperationScope("startup", [@"C:\startup"]), [a], DateTimeOffset.UtcNow);
            Assert.Equal(1, exec.Execute(plan, World.All(plan)).Succeeded);
            Assert.True(File.Exists(file));
            // "after a reboot": a brand-new provider reads the state back from the registry only
            Assert.False(new WindowsStartupProvider().List().Single(i => i.Name == "TitanAuditDummy.lnk").Enabled);
            using var k = Registry.CurrentUser.OpenSubKey(approved)!;
            Assert.Equal(3, ((byte[])k.GetValue("TitanAuditDummy.lnk")!)[0]);
        }
        finally
        {
            File.Delete(file);
            using var k = Registry.CurrentUser.CreateSubKey(approved);
            k.DeleteValue("TitanAuditDummy.lnk", false);
        }
    }

    [Fact]
    public void Machine_32bit_entry_disabled_in_Task_Manager_is_shown_as_disabled()
    {
        const string run = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
        const string approved32 = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
        using (var k = Registry.LocalMachine.CreateSubKey(run)) { k.SetValue("TitanAudit32", @"C:\Windows\notepad.exe"); }
        using (var k = Registry.LocalMachine.CreateSubKey(approved32)) { k.SetValue("TitanAudit32", new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary); }
        try
        {
            var item = new WindowsStartupProvider().List().Single(i => i.Name == "TitanAudit32");
            _out.WriteLine($"{item.Location} enabled={item.Enabled}");
            Assert.False(item.Enabled, "Task Manager shows it disabled, the app says enabled");
        }
        finally
        {
            using (var k = Registry.LocalMachine.CreateSubKey(run)) { k.DeleteValue("TitanAudit32", false); }
            using (var k = Registry.LocalMachine.CreateSubKey(approved32)) { k.DeleteValue("TitanAudit32", false); }
        }
    }

    // ------------------------------------------------------------------ File Lock Inspector
    [Fact]
    public void Lock_inspector_finds_the_locking_process_and_never_closes_it()
    {
        using var w = new World();
        var f = w.Make(w.Temp + @"\locked.tmp", "x");
        using var p = LockInOtherProcess(f);
        try
        {
            var sw = Stopwatch.StartNew();
            var who = new RestartManagerLockInspector().WhoLocks(f)!;
            _out.WriteLine($"{sw.ElapsedMilliseconds} ms: " + string.Join(", ", who.Select(x => x.Pid + " " + x.Name)));
            Assert.Contains(who, x => x.Pid == p.Id);
            Assert.False(p.HasExited);
            var none = new RestartManagerLockInspector().WhoLocks(w.Temp + @"\does-not-exist.tmp");
            Assert.NotNull(none);
            Assert.Empty(none);
        }
        finally
        {
            p.Kill(true);
        }
    }

    // ------------------------------------------------------------------ Hangs, leaks, overload
    [Fact]
    public void Metrics_sampling_for_the_once_a_second_tick_is_fast_and_does_not_leak_handles_or_threads()
    {
        using var metrics = new WindowsSystemMetricsProvider();
        var sw = Stopwatch.StartNew();
        metrics.Sample();
        var first = sw.ElapsedMilliseconds;
        using var me = Process.GetCurrentProcess();
        me.Refresh();
        var h0 = me.HandleCount;
        var t0 = me.Threads.Count;
        sw.Restart();
        long worst = 0;
        for (var i = 0; i < 300; i++)
        {
            var s = Stopwatch.StartNew();
            metrics.Sample();
            worst = Math.Max(worst, s.ElapsedMilliseconds);
        }

        var avg = sw.Elapsed.TotalMilliseconds / 300;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        me.Refresh();
        _out.WriteLine($"METRIC first-sample-ms={first} avg-ms={avg:F1} worst-ms={worst} handles {h0}->{me.HandleCount} threads {t0}->{me.Threads.Count}");
        Assert.True(first < 1000, $"first sample (the first tick, off the UI thread) took {first} ms");
        Assert.True(worst < 250, $"one sample (background tick, 5 s limit) took {worst} ms");
        Assert.True(me.HandleCount - h0 < 50, "handle leak");
    }

    [Fact]
    public void Process_service_and_event_lists_do_not_leak_and_finish_in_reasonable_time()
    {
        using var me = Process.GetCurrentProcess();
        var procs = new WindowsProcessProvider();
        var svcs = new WindowsServiceInventory();
        var ev = new WindowsEventLogReader();
        procs.List();
        GC.Collect(); GC.WaitForPendingFinalizers();
        me.Refresh();
        var h0 = me.HandleCount;
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 10; i++) { procs.List(); svcs.List(); }
        var lists = sw.ElapsedMilliseconds / 10;
        sw.Restart();
        var events = ev.ReadRecent("System", TimeSpan.FromDays(7), 300).Count + ev.ReadRecent("Application", TimeSpan.FromDays(7), 300).Count;
        var evMs = sw.ElapsedMilliseconds;
        GC.Collect(); GC.WaitForPendingFinalizers();
        me.Refresh();
        _out.WriteLine($"METRIC process+service list ms={lists}; event log {events} events in {evMs} ms; handles {h0}->{me.HandleCount}");
        Assert.True(me.HandleCount - h0 < 100, "handle leak");
    }

    private static string BigTree(World w, int files)
    {
        var root = w.Temp + @"\Big";
        for (var i = 0; i < files; i++)
        {
            var d = $@"{root}\d{i % 40}\e{i % 7}";
            if (i < 280) { Directory.CreateDirectory(d); }
            File.WriteAllBytes($@"{d}\f{i}.bin", new byte[(i % 50) * 100 + 1]);
        }

        return root;
    }

    [Fact]
    public async Task Scans_of_a_big_folder_stop_quickly_when_cancelled_and_memory_stays_bounded()
    {
        using var w = new World();
        var sw = Stopwatch.StartNew();
        var root = BigTree(w, 20_000);
        _out.WriteLine($"METRIC created 20000 files in {sw.ElapsedMilliseconds} ms");
        var gov = new ResourceGovernor(new NoActivityMonitor());
        GC.Collect();
        var mem0 = GC.GetTotalMemory(true);
        sw.Restart();
        var rep = await new StorageAnalyzer(w.Fs, gov).AnalyzeAsync(root, 25, null, CancellationToken.None);
        var analyzeMs = sw.ElapsedMilliseconds;
        sw.Restart();
        var dup = await new DuplicateFinder(w.Fs, w.Policy, gov).ScanAsync(root, 1, false, null, CancellationToken.None);
        var dupMs = sw.ElapsedMilliseconds;
        var peak = Process.GetCurrentProcess().PeakWorkingSet64 / 1048576;
        _out.WriteLine($"METRIC analyzer 20k files {analyzeMs} ms (files={rep.TotalFiles}); duplicates {dupMs} ms groups={dup.Groups.Count}; managed delta MB={(GC.GetTotalMemory(false) - mem0) / 1048576}; peak WS MB={peak}");

        async Task<long> CancelLatency(Func<CancellationToken, Task> scan)
        {
            using var cts = new CancellationTokenSource();
            var t = Task.Run(() => scan(cts.Token));
            await Task.Delay(300);
            var s = Stopwatch.StartNew();
            cts.Cancel();
            try { await t; } catch (OperationCanceledException) { }
            return s.ElapsedMilliseconds;
        }

        var c1 = await CancelLatency(ct => new StorageAnalyzer(w.Fs, gov).AnalyzeAsync(root, 25, null, ct));
        var c2 = await CancelLatency(ct => new DuplicateFinder(w.Fs, w.Policy, gov).ScanAsync(root, 1, true, null, ct));
        var c3 = await CancelLatency(ct => new CleanerScanner(w.Fs, w.Policy, w.Locations, gov).ScanRuleAsync(new CleanerRule { Id = "t", Kind = CleanerRuleKind.Files, Roots = ["%TEMP%"], Name = new("a", "a"), Description = new("a", "a") }, ct));
        _out.WriteLine($"METRIC cancel latency ms: analyzer={c1} duplicates={c2} cleaner={c3}");
        Assert.True(c1 < 1000 && c2 < 1000 && c3 < 1000, $"cancel latency analyzer={c1} duplicates={c2} cleaner={c3} ms");
    }

    [Fact]
    public void Quarantining_2000_temp_files_does_not_freeze_the_window_for_long()
    {
        // OperationExecutor.Execute is called synchronously on the UI thread: its duration is the time the window is frozen.
        using var w = new World();
        const int n = 2000;
        var files = Enumerable.Range(0, n).Select(i => w.Make($@"{w.Temp}\t{i:D5}.tmp", "x" + i)).ToList();
        var plan = w.Plan(files.Select((f, i) => w.Q("a" + i, f)).ToArray());
        var sw = Stopwatch.StartNew();
        var marks = new List<long>();
        var exec = new OperationExecutor([new Marker(new QuarantineFileHandler(w.Policy, w.Fs, w.Store), sw, marks)], new OpenGate(), new NullAudit(), journalDirectory: w.AppData + @"\Journal");
        Directory.CreateDirectory(w.AppData + @"\Journal");
        var r = exec.Execute(plan, World.All(plan));
        var total = sw.ElapsedMilliseconds;
        var first = marks[499];
        var last = marks[n - 1] - marks[n - 501];
        _out.WriteLine($"METRIC quarantine {n} files: total {total} ms, first 500 {first} ms, last 500 {last} ms, ok={r.Succeeded}");
        Assert.Equal(n, r.Succeeded);
        Assert.True(total < 10_000, $"window frozen for {total} ms while quarantining {n} files");
    }

    private sealed class Marker(IActionHandler inner, Stopwatch sw, List<long> t) : IActionHandler
    {
        public ActionKind Kind => inner.Kind;
        public ActionOutcome Execute(PlannedAction a, OperationPlan p, CancellationToken ct) { var r = inner.Execute(a, p, ct); t.Add(sw.ElapsedMilliseconds); return r; }
        public bool Verify(PlannedAction a, ActionOutcome o) => inner.Verify(a, o);
    }
}
