using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using VoltMachyne.Titan.Core.Backup;
using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Sentinel;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Core.Utilities;
using VoltMachyne.Titan.Presentation.Demo;
using VoltMachyne.Titan.Presentation.Services;
using VoltMachyne.Titan.Presentation.ViewModels;
using VoltMachyne.Titan.Testing;
using Xunit.Abstractions;

namespace Titan.Audit.Core.Tests;

// Round 2 of the audit. Same rule: each test asserts the SAFE behaviour; a failure is a confirmed defect.

internal sealed class YesDialogs : IDialogService
{
    public int Confirmations { get; private set; }

    public bool ConfirmOperation(string title, string summary, RiskLevel risk, string confirmLabel) { Confirmations++; return true; }

    public void Info(string title, string message) { }

    public string? PickFolder(string title) => null;

    public string? PickFile(string title) => null;
}

internal sealed class RecordingLauncher : IToolLauncher
{
    public List<ToolCommand> Launched { get; } = [];

    public bool Launch(ToolCommand command) { Launched.Add(command); return true; }
}

/// <summary>Backup IO that fails like a full disk after a number of bytes written.</summary>
internal sealed class FullDiskBackupIo : IBackupIo
{
    private readonly LocalBackupIo _inner = new();
    private long _budget;

    public FullDiskBackupIo(long budget) => _budget = budget;

    public IEnumerable<(string Relative, long Size, DateTime LastWriteUtc, bool IsLink)> EnumerateFiles(string root, CancellationToken ct) => _inner.EnumerateFiles(root, ct);
    public Stream OpenRead(string path) => _inner.OpenRead(path);
    public Stream CreateNew(string path) => new Budget(_inner.CreateNew(path), this);
    public bool FileExists(string path) => _inner.FileExists(path);
    public bool DirectoryExistsAndNotEmpty(string path) => _inner.DirectoryExistsAndNotEmpty(path);
    public void CreateDirectory(string path) => _inner.CreateDirectory(path);
    public void DeleteOwnPartialFile(string path) => _inner.DeleteOwnPartialFile(path);
    public long? FreeBytes(string path) => null; // free space unknown: the engine must cope when the disk fills mid-way

    private sealed class Budget(Stream s, FullDiskBackupIo o) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => s.Length;
        public override long Position { get => s.Position; set => throw new NotSupportedException(); }
        public override void Flush() => s.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (o._budget < count) { throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070)); }
            o._budget -= count;
            s.Write(buffer, offset, count);
        }

        protected override void Dispose(bool disposing) { if (disposing) { s.Dispose(); } base.Dispose(disposing); }
    }
}

public sealed class AuditCoreTests2 : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly ITestOutputHelper _out;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "titan-audit2-" + Guid.NewGuid().ToString("N")[..8]);

    public AuditCoreTests2(ITestOutputHelper output)
    {
        _out = output;
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private string Src(int files = 5, int size = 200_000)
    {
        var src = Path.Combine(_dir, "src");
        Directory.CreateDirectory(Path.Combine(src, "sub"));
        for (var i = 0; i < files; i++)
        {
            File.WriteAllBytes(Path.Combine(src, i % 2 == 0 ? "sub" : "", $"f{i}.bin"), Enumerable.Range(0, size).Select(b => (byte)(b + i)).ToArray());
        }

        return src;
    }

    // ------------------------------------------------------------------ Backup
    [Fact]
    public async Task Backup_destination_full_midway_reports_disk_full_and_leaves_no_partial_file()
    {
        var src = Src();
        var dst = Path.Combine(_dir, "dst");
        var r = await new BackupEngine(new FullDiskBackupIo(450_000)).CreateAsync(src, dst, null, CancellationToken.None);
        _out.WriteLine($"{r.Success} {r.Code} copied={r.FilesCopied}");
        Assert.False(r.Success);
        Assert.Equal("backup.disk-full", r.Code);
        var written = Directory.EnumerateFiles(dst, "*", SearchOption.AllDirectories).ToList();
        Assert.All(written, f => Assert.Equal(200_000, new FileInfo(f).Length)); // only complete files remain
        Assert.False(File.Exists(Path.Combine(dst, BackupManifest.FileName)));
        Assert.Equal(5, Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories).Count()); // source never touched
    }

    [Fact]
    public async Task Backup_interrupted_midway_is_never_shown_as_valid_and_cannot_be_restored()
    {
        var src = Src();
        var dst = Path.Combine(_dir, "dst");
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(_ => cts.Cancel());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new BackupEngine(new LocalBackupIo()).CreateAsync(src, dst, progress, cts.Token));
        var engine = new BackupEngine(new LocalBackupIo());
        Assert.False((await engine.VerifyAsync(dst, CancellationToken.None)).Success);
        var restore = await engine.RestoreAsync(dst, Path.Combine(_dir, "restore"), null, CancellationToken.None);
        Assert.False(restore.Success);
    }

    [Fact]
    public async Task Restore_never_writes_into_a_non_empty_folder()
    {
        var src = Src(2);
        var dst = Path.Combine(_dir, "dst");
        var engine = new BackupEngine(new LocalBackupIo());
        Assert.True((await engine.CreateAsync(src, dst, null, CancellationToken.None)).Success);
        var target = Path.Combine(_dir, "target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "mine.txt"), "mine");
        var r = await engine.RestoreAsync(dst, target, null, CancellationToken.None);
        Assert.Equal("backup.restore-target-not-empty", r.Code);
        Assert.Single(Directory.GetFileSystemEntries(target));
    }

    [Fact]
    public async Task Tampered_backup_is_detected_by_verify_and_restore()
    {
        var src = Src(2);
        var dst = Path.Combine(_dir, "dst");
        var engine = new BackupEngine(new LocalBackupIo());
        Assert.True((await engine.CreateAsync(src, dst, null, CancellationToken.None)).Success);
        var f = Directory.EnumerateFiles(Path.Combine(dst, "data"), "*", SearchOption.AllDirectories).First();
        var bytes = File.ReadAllBytes(f);
        bytes[10] ^= 0xFF;
        File.WriteAllBytes(f, bytes);
        Assert.False((await engine.VerifyAsync(dst, CancellationToken.None)).Success);
        Assert.False((await engine.RestoreAsync(dst, Path.Combine(_dir, "r"), null, CancellationToken.None)).Success);
    }

    [Fact]
    public async Task Manifest_with_dotdot_slash_traversal_is_refused_before_writing_outside()
    {
        var bk = Path.Combine(_dir, "evil-backup");
        Directory.CreateDirectory(Path.Combine(bk, "data"));
        File.WriteAllText(Path.Combine(_dir, "payload.txt"), "payload");
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(_dir, "payload.txt"))));
        var m = new BackupManifest(1, "x", Now, "x", [new BackupFileRecord("../../payload.txt", 7, hash, DateTime.UtcNow)], []);
        File.WriteAllText(Path.Combine(bk, BackupManifest.FileName), JsonSerializer.Serialize(m, VoltMachyne.Titan.Core.Storage.AtomicFile.JsonOptions));
        var target = Path.Combine(_dir, "deep", "target");
        var r = await new BackupEngine(new LocalBackupIo()).RestoreAsync(bk, target, null, CancellationToken.None);
        _out.WriteLine(r.Code);
        Assert.False(r.Success);
        Assert.False(File.Exists(Path.Combine(_dir, "deep", "..", "payload.txt.copy")));
        Assert.False(Directory.Exists(Path.Combine(_dir, "deep"))); // refused before anything, the target folder included, is made
    }

    private sealed class SyncProgress(Action<double> a) : IProgress<double>
    {
        public void Report(double value) => a(value);
    }

    // ------------------------------------------------------------------ Uninstall launcher
    [Theory]
    [InlineData(@"C:\Windows\System32\cmd.exe /c rd /s /q C:\Users")]
    [InlineData(@"""C:\Windows\System32\cmd.exe"" /c del /q C:\Users\mario\Documents\*")]
    [InlineData(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -c Remove-Item -Recurse C:\Users")]
    [InlineData(@"C:\Windows\System32\rundll32.exe C:\Users\mario\AppData\Local\Temp\x.dll,Run")]
    [InlineData(@"C:\Windows\System32\mshta.exe http://example.invalid/a.hta")]
    [InlineData(@"C:\Windows\System32\reg.exe delete HKLM\SOFTWARE /f")]
    public void Crafted_UninstallString_never_runs_a_system_shell_with_admin_rights(string uninstallString)
    {
        var cmd = OfficialTools.Uninstaller(uninstallString, null);
        _out.WriteLine(cmd is null ? "refused" : $"{cmd.FileName} | {cmd.Arguments} | elevated={cmd.Elevated}");
        Assert.True(cmd is null || !cmd.Elevated, "A registry entry any user-level program can write would be run as administrator: " + cmd?.Display);
    }

    [Fact]
    public void UninstallString_with_shell_metacharacters_is_not_interpreted_by_a_shell()
    {
        var cmd = OfficialTools.Uninstaller(@"""C:\Program Files\App\unins000.exe"" /SILENT & calc.exe", null)!;
        Assert.Equal(@"C:\Program Files\App\unins000.exe", cmd.FileName);
        Assert.False(cmd.ShellExecute && cmd.FileName.EndsWith("cmd.exe", StringComparison.OrdinalIgnoreCase));
        var msi = OfficialTools.Uninstaller(@"MsiExec.exe /I{12345678-1234-1234-1234-123456789ABC} & calc", null)!;
        Assert.Equal("/x {12345678-1234-1234-1234-123456789ABC}", msi.Arguments);
    }

    [Fact]
    public void UninstallString_with_dot_exe_inside_a_folder_name_launches_the_right_program()
    {
        var cmd = OfficialTools.Uninstaller(@"C:\Tools\viewer.exe.d\uninstall.exe /remove", null);
        _out.WriteLine(cmd?.Display ?? "refused");
        Assert.True(cmd is null || cmd.FileName == @"C:\Tools\viewer.exe.d\uninstall.exe", "launches " + cmd?.FileName);
    }

    // ------------------------------------------------------------------ Simple mode and elevated tools
    private static TitanServices Demo(AppMode mode, out RecordingLauncher launcher, out YesDialogs dialogs)
    {
        dialogs = new YesDialogs();
        var s = DemoServices.Create(dialogs, null, mode);
        launcher = new RecordingLauncher();
        typeof(TitanServices).GetProperty(nameof(TitanServices.Tools))!.SetValue(s, launcher);
        return s;
    }

    [Fact]
    public async Task Safe_mode_does_not_start_SFC_which_repairs_Windows_files()
    {
        var s = Demo(AppMode.Simple, out var launcher, out _);
        s.Sentinel.ForcedSafeMode = true;
        Assert.False(s.ModificationsAllowed);
        await new DiagnosticsViewModel(s).RunSfc();
        _out.WriteLine("launched: " + string.Join(", ", launcher.Launched.Select(c => c.Display + " elevated=" + c.Elevated)));
        Assert.DoesNotContain(launcher.Launched, c => c.Kind == ToolKind.SystemFileChecker);
    }

    [Fact]
    public async Task SFC_and_DISM_need_consent_and_ask_UAC_only_for_that_command()
    {
        var s = Demo(AppMode.Advanced, out var launcher, out var dialogs);
        var vm = new DiagnosticsViewModel(s);
        await vm.RunSfc();
        await vm.RunDism();
        Assert.Equal(2, dialogs.Confirmations);
        Assert.All(launcher.Launched, c => Assert.True(c.Elevated));
        Assert.Contains(launcher.Launched, c => c.Arguments == "/k DISM /Online /Cleanup-Image /ScanHealth"); // check only, no /RestoreHealth
        Assert.DoesNotContain(launcher.Launched, c => c.Arguments.Contains("RestoreHealth", StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------ Sentinel
    [Fact]
    public async Task Sentinel_timeout_really_stops_waiting_for_a_hung_provider()
    {
        var s = new SentinelEngine(null);
        var sw = Stopwatch.StartNew();
        // A provider that ignores cancellation, like a stuck WMI / Event Log / Restart Manager call wrapped in Task.Run.
        var r = await s.RunAsync("audit.hang", _ => Task.Run(() => { Thread.Sleep(4000); return 1; }), TimeSpan.FromMilliseconds(200));
        sw.Stop();
        _out.WriteLine($"returned after {sw.ElapsedMilliseconds} ms with {r.Code}");
        Assert.True(sw.ElapsedMilliseconds < 1500, $"Sentinel waited {sw.ElapsedMilliseconds} ms although the timeout is 200 ms");
    }

    [Fact]
    public void Two_crashes_in_a_row_enter_safe_mode_and_a_clean_exit_leaves_it()
    {
        var f = Path.Combine(_dir, "sentinel.json");
        var a = new SentinelEngine(f);
        a.BeginSession();               // crash 1 (no EndSession)
        var b = new SentinelEngine(f);
        b.BeginSession();               // crash 2
        var c = new SentinelEngine(f);
        c.BeginSession();
        Assert.True(c.InSafeMode);
        var gate = new ModificationGate(new InMemorySettingsStore(new AppSettings { Mode = AppMode.Advanced }), () => c.InSafeMode, () => true);
        Assert.Equal(RefusalCodes.SafeMode, gate.CheckModificationsAllowed());
        c.EndSession();
        var d = new SentinelEngine(f);
        d.BeginSession();
        Assert.False(d.InSafeMode);
        File.WriteAllText(f, "{ not json");
        var e = new SentinelEngine(f);   // corrupt state file must not crash the app
        e.BeginSession();
        Assert.False(e.InSafeMode);
    }

    // ------------------------------------------------------------------ Resource governor (weak PC)
    [Fact]
    public async Task Governor_on_a_weak_PC_uses_one_worker_and_cancels_quickly_even_while_paused()
    {
        var g = new ResourceGovernor(new NoActivityMonitor(), ResourceProfile.Balanced);
        _out.WriteLine($"cores={Environment.ProcessorCount} parallelism={g.Limits.MaxParallelism} buffer={g.Limits.HashBufferBytes}");
        Assert.InRange(g.Limits.MaxParallelism, 1, Math.Max(1, Environment.ProcessorCount / 2));
        g.SetUserPaused(true);
        using var cts = new CancellationTokenSource();
        var t = g.WaitIfPausedAsync(cts.Token);
        await Task.Delay(100);
        var sw = Stopwatch.StartNew();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t);
        Assert.True(sw.ElapsedMilliseconds < 500, $"{sw.ElapsedMilliseconds} ms to stop a paused scan");
    }

    // ------------------------------------------------------------------ Quarantine of many files (UI freeze: Execute runs on the UI thread)
    [Fact]
    public void Quarantining_a_large_Temp_folder_does_not_slow_down_quadratically()
    {
        const string temp = @"C:\Users\mario\AppData\Local\Temp";
        const string q = @"C:\Users\mario\AppData\Local\VoltMachyne\TitanEdition\Quarantine";
        var fs = new InMemoryFileSystem();
        fs.AddDirectory(temp);
        fs.AddDirectory(q);
        const int n = 3000;
        for (var i = 0; i < n; i++)
        {
            fs.AddFile($@"{temp}\f{i:D5}.tmp", 100);
        }

        var store = new QuarantineStore(q, new JsonQuarantineIndex(Path.Combine(_dir, "quarantine-index.json")));
        var policy = new ProtectionPolicy(TestLocations.Default());
        var timing = new List<long>();
        var sw = Stopwatch.StartNew();
        var inner = new QuarantineFileHandler(policy, fs, store);
        var exec = new OperationExecutor([new Timed(inner, sw, timing)], new OpenGate(), new NullAudit(), new FakeTime(Now));
        var actions = Enumerable.Range(0, n).Select(i => { var e = fs.Probe($@"{temp}\f{i:D5}.tmp")!; return new PlannedAction("a" + i, ActionKind.QuarantineFile, e.Path, e.Identity, 100, RiskLevel.Low, "x", true); }).ToArray();
        var plan = new OperationPlan("cleaner", "t", new OperationScope("cleaner", [temp]), actions, Now);
        var r = exec.Execute(plan, Confirmation.For(plan, actions.Select(a => a.Id), RiskLevel.Low, Now));
        sw.Stop();
        var first = timing[499] - 0;
        var last = timing[n - 1] - timing[n - 501];
        _out.WriteLine($"{n} files in {sw.ElapsedMilliseconds} ms; first 500: {first} ms; last 500: {last} ms; ok={r.Succeeded}");
        Assert.Equal(n, r.Succeeded);
        Assert.True(last < Math.Max(first, 200) * 4, $"last 500 files took {last} ms vs {first} ms for the first 500: cost grows with the quarantine size");
    }

    private sealed class Timed(IActionHandler inner, Stopwatch sw, List<long> t) : IActionHandler
    {
        public ActionKind Kind => inner.Kind;
        public ActionOutcome Execute(PlannedAction a, OperationPlan p, CancellationToken ct) { var r = inner.Execute(a, p, ct); t.Add(sw.ElapsedMilliseconds); return r; }
        public bool Verify(PlannedAction a, ActionOutcome o) => inner.Verify(a, o);
    }

    // ------------------------------------------------------------------ Batch rename
    [Fact]
    public void Batch_rename_conflicts_are_detected_before_anything_runs()
    {
        const string dir = @"C:\Users\mario\Pictures";
        var p = BatchRename.Preview(dir, ["a.jpg", "b.jpg", "A copy.jpg"], new RenameRule(Find: " copy", ReplaceWith: ""));
        Assert.Contains(p, i => i.ProblemCode == "rename.target-exists" || i.ProblemCode == "rename.duplicate-new-name");
        var p2 = BatchRename.Preview(dir, ["x1.jpg", "x2.jpg"], new RenameRule(Find: "x1", ReplaceWith: "x2"));
        Assert.Contains(p2, i => i.ProblemCode is not null);
        var p3 = BatchRename.Preview(dir, ["a.jpg"], new RenameRule(Find: "a", ReplaceWith: @"..\..\Windows\a"));
        Assert.All(p3, i => Assert.NotNull(i.ProblemCode));
        var p4 = BatchRename.Preview(dir, ["a.jpg"], new RenameRule(Suffix: "."));
        Assert.All(p4.Where(i => i.Changes && i.ProblemCode is null), i => Assert.False(i.NewName.EndsWith('.') || i.NewName.EndsWith(' '), i.NewName));
    }

    [Fact]
    public void Batch_rename_failure_midway_rolls_back_every_file()
    {
        const string dir = @"C:\Users\mario\Pictures";
        var fs = new InMemoryFileSystem();
        foreach (var n in new[] { "a.jpg", "b.jpg", "c.jpg" })
        {
            fs.AddFile(dir + "\\" + n);
        }

        var policy = new ProtectionPolicy(TestLocations.Default());
        var preview = BatchRename.Preview(dir, ["a.jpg", "b.jpg", "c.jpg"], new RenameRule(Prefix: "2026_"));
        var plan = BatchRename.CreatePlan(dir, preview, fs, Now);
        fs.SetLocked(dir + @"\c.jpg", true); // third one is in use
        var r = new OperationExecutor([new RenameFileHandler(policy, fs)], new OpenGate(), new NullAudit(), new FakeTime(Now)).Execute(plan, Confirmation.For(plan, plan.Actions.Select(a => a.Id), RiskLevel.Low, Now));
        _out.WriteLine(string.Join(";", r.Outcomes.Select(o => o.ActionId + "=" + o.Status)));
        Assert.True(fs.Exists(dir + @"\a.jpg") && fs.Exists(dir + @"\b.jpg") && fs.Exists(dir + @"\c.jpg"));
        Assert.False(fs.Exists(dir + @"\2026_a.jpg"));
    }

    [Fact]
    public void A_rename_that_only_changes_letter_case_works_and_rolls_back()
    {
        const string dir = @"C:\Users\mario\Pictures";
        var fs = new InMemoryFileSystem(); // case-insensitive, like NTFS
        fs.AddFile(dir + @"\IMG_1.jpg");
        fs.AddFile(dir + @"\IMG_2.jpg");
        var policy = new ProtectionPolicy(TestLocations.Default());
        var preview = BatchRename.Preview(dir, ["IMG_1.jpg", "IMG_2.jpg"], new RenameRule(Find: "IMG", ReplaceWith: "img"));
        Assert.All(preview, i => Assert.Null(i.ProblemCode));
        var plan = BatchRename.CreatePlan(dir, preview, fs, Now);
        var r = new OperationExecutor([new RenameFileHandler(policy, fs)], new OpenGate(), new NullAudit(), new FakeTime(Now)).Execute(plan, Confirmation.For(plan, plan.Actions.Select(a => a.Id), RiskLevel.Low, Now));
        _out.WriteLine(string.Join(";", r.Outcomes.Select(o => o.ActionId + "=" + o.Status + " " + o.ReasonCode)));
        Assert.All(r.Outcomes, o => Assert.Equal(ActionStatus.Succeeded, o.Status));
        Assert.Contains(dir + @"\img_1.jpg", fs.AllPaths, StringComparer.Ordinal);
        Assert.Contains(dir + @"\img_2.jpg", fs.AllPaths, StringComparer.Ordinal);
        Assert.DoesNotContain(fs.AllPaths, x => x.Contains(".titan-rename-", StringComparison.Ordinal));

        // A batch that fails midway puts the case back too.
        fs.AddFile(dir + @"\IMG_3.jpg");
        fs.AddFile(dir + @"\IMG_4.jpg");
        var p2 = BatchRename.Preview(dir, ["IMG_3.jpg", "IMG_4.jpg"], new RenameRule(Find: "IMG", ReplaceWith: "img"));
        var plan2 = BatchRename.CreatePlan(dir, p2, fs, Now);
        fs.SetLocked(dir + @"\IMG_4.jpg", true);
        new OperationExecutor([new RenameFileHandler(policy, fs)], new OpenGate(), new NullAudit(), new FakeTime(Now)).Execute(plan2, Confirmation.For(plan2, plan2.Actions.Select(a => a.Id), RiskLevel.Low, Now));
        Assert.Contains(dir + @"\IMG_3.jpg", fs.AllPaths, StringComparer.Ordinal);
        Assert.DoesNotContain(fs.AllPaths, x => x.Contains(".titan-rename-", StringComparison.Ordinal));
    }

    [Fact]
    public void Batch_rename_skips_protected_project_files_instead_of_failing_the_whole_folder()
    {
        const string dir = @"C:\Users\mario\Music";
        var fs = new InMemoryFileSystem();
        fs.AddFile(dir + @"\song.als");
        fs.AddFile(dir + @"\take1.wav");
        var policy = new ProtectionPolicy(TestLocations.Default());
        var preview = BatchRename.Preview(dir, ["song.als", "take1.wav"], new RenameRule(Prefix: "old_"));
        Assert.All(preview, i => _out.WriteLine(i.OldName + " -> " + i.NewName + " " + i.ProblemCode));
        var plan = BatchRename.CreatePlan(dir, preview, fs, Now);
        var r = new OperationExecutor([new RenameFileHandler(policy, fs)], new OpenGate(), new NullAudit(), new FakeTime(Now)).Execute(plan, Confirmation.For(plan, plan.Actions.Select(a => a.Id), RiskLevel.Low, Now));
        Assert.True(fs.Exists(dir + @"\song.als"));     // the project file is protected: always
        Assert.True(fs.Exists(dir + @"\old_take1.wav"), "the .als in the folder made the whole batch fail and roll back; the preview showed no problem");
    }

    // ------------------------------------------------------------------ Studio Mode
    [Theory]
    [InlineData(@"C:\Users\mario\Music\Live\song.als")]
    [InlineData(@"C:\Users\mario\Music\FL\beat.flp")]
    [InlineData(@"C:\Users\mario\Music\Reaper\mix.rpp")]
    [InlineData(@"C:\Users\mario\Music\Reaper\mix.rpp-bak")]
    [InlineData(@"C:\Users\mario\Music\Plugins\synth.vst3")]
    [InlineData(@"C:\Users\mario\Music\Plugins\synth.dll")]
    [InlineData(@"C:\Users\mario\Documents\Ableton\User Library\kick.wav")]
    [InlineData(@"C:\Program Files\Common Files\VST3\Synth.vst3\Contents\x64\Synth.vst3")]
    public void Studio_project_and_plugin_files_are_always_protected(string path)
    {
        var policy = new ProtectionPolicy(TestLocations.Default());
        Assert.False(policy.CheckTarget(path, new OperationScope("x", [@"C:\Users\mario\Music", @"C:\Users\mario\Documents", @"C:\Program Files\Common Files"])).Allowed);
    }

    [Fact]
    public void Samples_inside_a_DAW_project_folder_are_protected()
    {
        // Ableton keeps samples next to the .als in "<name> Project\Samples": removing a "duplicate" there breaks the song.
        var policy = new ProtectionPolicy(TestLocations.Default());
        var p = @"C:\Users\mario\Music\Song Project\Samples\Imported\kick.wav";
        Assert.False(policy.CheckTarget(p, new OperationScope("dup", [@"C:\Users\mario\Music"])).Allowed, "sample used by a project can be sent to the Recycle Bin as a duplicate");
    }

    [Fact]
    public void App_installed_in_a_custom_folder_inside_Temp_is_never_cleaned()
    {
        var loc = TestLocations.Default() with { AppInstallDirectory = @"C:\Users\mario\AppData\Local\Temp\Titan" };
        var policy = new ProtectionPolicy(loc);
        Assert.False(policy.CheckTarget(@"C:\Users\mario\AppData\Local\Temp\Titan\PcOptimizerProTitan.exe", new OperationScope("c", [@"C:\Users\mario\AppData\Local\Temp"])).Allowed);
    }

    // ------------------------------------------------------------------ UI strings
    private static string Repo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "PcOptimizerPro.sln")))
        {
            d = d.Parent;
        }

        return d!.FullName;
    }

    [Fact]
    public void Italian_strings_are_complete_translated_and_have_the_same_placeholders()
    {
        var dir = Path.Combine(Repo(), "src", "Titan.Presentation", "Localization");
        var it = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(dir, "strings.it.json")))!;
        var en = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(dir, "strings.en.json")))!;
        var missing = en.Keys.Except(it.Keys).ToList();
        var empty = it.Where(kv => string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key).ToList();
        var ph = new Regex(@"\{\d+\}");
        var badPh = en.Keys.Intersect(it.Keys).Where(k => !ph.Matches(en[k]).Select(m => m.Value).Order().SequenceEqual(ph.Matches(it[k]).Select(m => m.Value).Order())).ToList();
        var same = en.Keys.Intersect(it.Keys).Where(k => en[k] == it[k] && Regex.IsMatch(en[k], @"\b(the|and|your|file|files|click|open|start)\b", RegexOptions.IgnoreCase) && en[k].Split(' ').Length > 2).ToList();
        _out.WriteLine($"keys it={it.Count} en={en.Count} missing={string.Join(",", missing)} empty={string.Join(",", empty)} placeholders={string.Join(",", badPh)} untranslated={string.Join(" | ", same.Select(k => k + "=" + it[k]))}");
        Assert.Empty(missing);
        Assert.Empty(empty);
        Assert.Empty(badPh);
        Assert.Empty(same);
    }

    [Fact]
    public void No_hard_coded_user_visible_text_outside_the_translation_files()
    {
        var src = Path.Combine(Repo(), "src");
        var hits = new List<string>();
        foreach (var f in Directory.EnumerateFiles(Path.Combine(src, "Titan.App"), "*.xaml", SearchOption.AllDirectories))
        {
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"(?:Text|Content|Header|ToolTip|Title)=""([A-Za-zÀ-ú][^""{]{3,})"""))
            {
                hits.Add(Path.GetFileName(f) + ": " + m.Groups[1].Value);
            }
        }

        foreach (Match m in Regex.Matches(File.ReadAllText(Path.Combine(src, "Titan.Platform.Windows", "Providers", "WindowsStartupProvider.cs")), @"""(Startup \([^""]+\))"""))
        {
            hits.Add("WindowsStartupProvider.cs: " + m.Groups[1].Value);
        }

        _out.WriteLine(string.Join("\n", hits));
        Assert.Empty(hits);
    }
}
