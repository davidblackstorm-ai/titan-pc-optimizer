using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using VoltMachyne.Titan.Core.Cleaning;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Platform.Windows.Providers;
using Xunit.Abstractions;

namespace Titan.Audit.Windows.Tests;

/// <summary>Cancels the operation after the first action, like a user pressing Cancel mid-way.</summary>
internal sealed class CancelAfterFirst : IActionHandler
{
    private readonly IActionHandler _inner;
    private readonly CancellationTokenSource _cts;

    public CancelAfterFirst(IActionHandler inner, CancellationTokenSource cts) { _inner = inner; _cts = cts; }

    public ActionKind Kind => _inner.Kind;

    public ActionOutcome Execute(PlannedAction action, OperationPlan plan, CancellationToken ct)
    {
        var r = _inner.Execute(action, plan, ct);
        _cts.Cancel();
        return r;
    }

    public bool Verify(PlannedAction action, ActionOutcome outcome) => _inner.Verify(action, outcome);
}

// Each test asserts the SAFE behaviour. A failing test is a confirmed defect, described in docs/AUDIT.md.
[Collection("serial")]
public sealed class AuditWindowsTests
{
    private readonly ITestOutputHelper _out;

    public AuditWindowsTests(ITestOutputHelper output) => _out = output;

    private static CleanerRule TempRule => new()
    {
        Id = "user-temp", Kind = CleanerRuleKind.Files, Roots = ["%TEMP%"], Recursive = true, MinAgeHours = 24,
        Name = new LocalizedText("t", "t"), Description = new LocalizedText("t", "t"),
    };

    private static string Sha(string p) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(World.X(p))));

    [Fact]
    public async Task Junctions_to_Windows_and_outside_symlinks_and_loops_are_never_followed_end_to_end()
    {
        using var w = new World();
        var winBefore = World.WindowsFingerprint();
        var good = w.Make(w.Temp + @"\old-setup.tmp", "old temp file");
        World.Cmd($"mklink /J \"{w.Temp}\\winjunction\" \"{Environment.GetFolderPath(Environment.SpecialFolder.Windows)}\"");
        World.Cmd($"mklink /J \"{w.Temp}\\outjunction\" \"{w.Outside}\"");
        World.Cmd($"mklink \"{w.Temp}\\precious-link.txt\" \"{w.Outside}\\precious.txt\"");
        Directory.CreateDirectory(w.Temp + @"\loop");
        World.Cmd($"mklink /D \"{w.Temp}\\loop\\self\" \"{w.Temp}\\loop\"");
        World.Cmd($"mklink /D \"{w.Temp}\\loop\\up\" \"..\\..\"");

        var scanner = new CleanerScanner(w.Fs, w.Policy, w.Locations, new ResourceGovernor(new NoActivityMonitor()));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var finding = await scanner.ScanRuleAsync(TempRule, cts.Token);
        _out.WriteLine("status=" + finding.StatusCode + " items=" + string.Join(";", finding.Items.Select(i => i.Path)) + " skipped=" + string.Join(",", finding.SkippedByReason.Select(kv => kv.Key + ":" + kv.Value)));
        Assert.Equal(ReasonCodes.Ok, finding.StatusCode);
        Assert.Equal([good], finding.Items.Select(i => i.Path).ToArray());

        var plan = CleanerScanner.CreatePlan([finding], DateTimeOffset.UtcNow);
        var exec = w.Executor();
        var r = exec.Execute(plan, World.All(plan));
        Assert.Equal(1, r.Succeeded);
        Assert.Equal(winBefore, World.WindowsFingerprint());
        Assert.True(File.Exists(w.Outside + @"\precious.txt"));
        Assert.True((File.GetAttributes(w.Temp + @"\winjunction") & FileAttributes.ReparsePoint) != 0);
        var item = Assert.Single(w.Store.Items);
        Assert.Equal(1, w.Restore(exec, item).Succeeded);
        Assert.Equal("old temp file", File.ReadAllText(good));
    }

    [Fact]
    public void Planned_target_whose_folder_is_swapped_for_a_junction_is_refused()
    {
        using var w = new World();
        var f = w.Make(w.Temp + @"\sub\x.tmp", "inside");
        var plan = w.Plan(w.Q("a", f));
        Directory.Move(w.Temp + @"\sub", w.Temp + @"\sub-old");
        World.Cmd($"mklink /J \"{w.Temp}\\sub\" \"{w.Outside}\"");
        var r = w.Executor().Execute(plan, World.All(plan));
        _out.WriteLine(string.Join(";", r.Outcomes.Select(o => o.Status + ":" + o.ReasonCode)));
        Assert.Equal(0, r.Succeeded);
        Assert.Empty(w.Store.Items);
    }

    [Fact]
    public void Replaced_file_TOCTOU_and_hardlink_are_skipped_and_untouched()
    {
        using var w = new World();
        var a = w.Make(w.Temp + @"\a.tmp", "original");
        var h = w.Make(w.Temp + @"\h.tmp", "linked");
        World.Cmd($"mklink /H \"{w.Temp}\\h2.tmp\" \"{h}\"");
        var plan = w.Plan(w.Q("a", a), w.Q("h", h));
        File.Delete(a);
        w.Make(a, "replacement!", 7);
        var r = w.Executor().Execute(plan, World.All(plan));
        _out.WriteLine(string.Join(";", r.Outcomes.Select(o => o.Status + ":" + o.ReasonCode)));
        Assert.Equal(0, r.Succeeded);
        Assert.Equal("replacement!", File.ReadAllText(a));
        Assert.True(File.Exists(h));
    }

    [Fact]
    public void File_locked_by_another_process_is_skipped_and_intact()
    {
        using var w = new World();
        var f = w.Make(w.Temp + @"\locked.tmp", "busy");
        // A separate process opens the file with no sharing and says LOCKED on stdout once it holds it.
        var script = $"$f=[IO.File]::Open('{f.Replace("'", "''")}','Open','Read','None'); [Console]::Out.WriteLine('LOCKED'); [Console]::Out.Flush(); Start-Sleep 60";
        var enc = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var ps = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -EncodedCommand " + enc) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        try
        {
            var line = ps.StandardOutput.ReadLineAsync();
            if (!(line.Wait(TimeSpan.FromSeconds(45)) && line.Result == "LOCKED"))
            {
                ps.Kill(true);
                Assert.Fail("setup: the other process could not lock the file: " + ps.StandardError.ReadToEnd());
            }
            Assert.ThrowsAny<IOException>(() => new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite).Dispose());

            var plan = w.Plan(w.Q("a", f));
            var r = w.Executor().Execute(plan, World.All(plan));
            _out.WriteLine(string.Join(";", r.Outcomes.Select(o => o.Status + ":" + o.ReasonCode)));
            Assert.Equal(ReasonCodes.InUse, r.Outcomes.Single().ReasonCode);
            Assert.True(File.Exists(f));
        }
        finally
        {
            ps.Kill(true);
            ps.WaitForExit();
        }

        Assert.Equal("busy", File.ReadAllText(f));
    }

    [Fact]
    public void Read_only_file_is_never_lost_and_restores_with_content_and_attribute()
    {
        using var w = new World();
        var f = w.Make(w.Temp + @"\ro.tmp", "read only content");
        File.SetAttributes(f, FileAttributes.ReadOnly);
        var plan = w.Plan(w.Q("a", f));
        var exec = w.Executor();
        var r = exec.Execute(plan, World.All(plan));
        _out.WriteLine(string.Join(";", r.Outcomes.Select(o => o.Status + ":" + o.ReasonCode)));
        if (r.Succeeded == 1)
        {
            Assert.False(File.Exists(f));
            Assert.Equal(1, w.Restore(exec, Assert.Single(w.Store.Items)).Succeeded);
        }

        Assert.Equal("read only content", File.ReadAllText(f));
        Assert.True((File.GetAttributes(f) & FileAttributes.ReadOnly) != 0);
    }

    [Fact]
    public async Task Long_path_over_260_and_unicode_names_roundtrip_byte_for_byte()
    {
        using var w = new World();
        var dir = w.Temp;
        while (dir.Length < 300)
        {
            dir += @"\cartella àèìòù 日本語 😀 Ελληνικά";
        }

        var f = w.Make(dir + @"\file-ñ-ü-😀.tmp", "contenuto unicode ✓ " + new string('z', 1000));
        var spoof = w.Make(w.Temp + "\\fattura\u202Efdp.exe", "spoof");
        Assert.True(f.Length > 260);
        var before = Sha(f);
        var scanner = new CleanerScanner(w.Fs, w.Policy, w.Locations, new ResourceGovernor(new NoActivityMonitor()));
        var finding = await scanner.ScanRuleAsync(TempRule, CancellationToken.None);
        Assert.Contains(f, finding.Items.Select(i => i.Path));
        Assert.DoesNotContain(finding.Items, i => i.Path.Contains('\u202E'));
        var plan = CleanerScanner.CreatePlan([finding], DateTimeOffset.UtcNow);
        var exec = w.Executor();
        Assert.Equal(1, exec.Execute(plan, World.All(plan)).Succeeded);
        Assert.False(File.Exists(World.X(f)));
        Assert.Equal(1, w.Restore(exec, Assert.Single(w.Store.Items)).Succeeded);
        Assert.Equal(before, Sha(f));
        Assert.True(File.Exists(World.X(spoof)));
    }

    [Fact]
    public void Restore_with_name_collision_keeps_both_files()
    {
        using var w = new World();
        var f = w.Make(w.Temp + @"\report.tmp", "old version");
        var exec = w.Executor();
        var plan = w.Plan(w.Q("a", f));
        Assert.Equal(1, exec.Execute(plan, World.All(plan)).Succeeded);
        w.Make(f, "new file with same name", 0);
        var item = Assert.Single(w.Store.Items);
        var r = w.Restore(exec, item);
        Assert.Equal(ReasonCodes.DestinationExists, r.Outcomes.Single().ReasonCode);
        Assert.Equal("new file with same name", File.ReadAllText(f));
        Assert.True(File.Exists(item.StoredPath));
        File.Move(f, f + ".mine");
        Assert.Equal(1, w.Restore(exec, item).Succeeded);
        Assert.Equal("old version", File.ReadAllText(f));
    }

    [Fact]
    public void Cancel_midway_leaves_rest_untouched_and_done_part_restorable()
    {
        using var w = new World();
        var files = Enumerable.Range(0, 4).Select(i => w.Make($@"{w.Temp}\c{i}.tmp", "c" + i)).ToList();
        using var cts = new CancellationTokenSource();
        var exec = w.Executor(new CancelAfterFirst(new QuarantineFileHandler(w.Policy, w.Fs, w.Store), cts));
        var plan = w.Plan(files.Select((f, i) => w.Q("a" + i, f)).ToArray());
        var r = exec.Execute(plan, World.All(plan), cts.Token);
        Assert.Equal(1, r.Succeeded);
        Assert.All(files.Skip(1), f => Assert.True(File.Exists(f)));
        Assert.Equal(1, w.Restore(exec, Assert.Single(w.Store.Items)).Succeeded);
        Assert.All(files, f => Assert.True(File.Exists(f)));
    }

    [Fact]
    public void Duplicates_go_to_the_real_Recycle_Bin_when_it_is_available()
    {
        if (Environment.GetEnvironmentVariable("TITAN_AUDIT_NORECYCLE") == "1")
        {
            return; // covered by the dedicated run below
        }

        using var w = new World();
        var pics = w.Profile + @"\Pictures";
        var keep = w.Make(pics + @"\a.jpg", "same bytes");
        var dup = w.Make(pics + @"\b.jpg", "same bytes");
        var e = w.Fs.Probe(dup)!;
        var r = w.Fs.RecycleVerified(dup, e.Identity!.Value, new OperationScope("duplicates", [pics]));
        _out.WriteLine(r.Success + ":" + r.ReasonCode + ":" + r.Detail);
        Assert.True(r.Success);
        Assert.False(File.Exists(dup));
        Assert.True(File.Exists(keep));
    }

    /// <summary>Run with the Recycle Bin disabled by policy (TITAN_AUDIT_NORECYCLE=1, set by audit.yml in HKCU of the runner).</summary>
    [Fact]
    public void Without_a_Recycle_Bin_duplicates_must_not_be_deleted_permanently()
    {
        if (Environment.GetEnvironmentVariable("TITAN_AUDIT_NORECYCLE") != "1")
        {
            return;
        }

        using var w = new World();
        var pics = w.Profile + @"\Pictures";
        w.Make(pics + @"\a.jpg", "same bytes");
        var dup = w.Make(pics + @"\b.jpg", "same bytes");
        var e = w.Fs.Probe(dup)!;
        var r = w.Fs.RecycleVerified(dup, e.Identity!.Value, new OperationScope("duplicates", [pics]));
        Thread.Sleep(500);
        var exists = File.Exists(dup);
        _out.WriteLine($"NORECYCLE result={r.Success}:{r.ReasonCode}:{r.Detail} fileStillExists={exists}");
        Assert.True(exists, $"File permanently deleted although the app reports '{r.ReasonCode}' and promises the Recycle Bin");
    }

    /// <summary>TITAN_AUDIT_NETDRIVE=N: mapped by audit.yml to \\localhost\titanaudit (folder with net.txt).</summary>
    [Fact]
    public void Mapped_network_drive_is_refused()
    {
        var drive = Environment.GetEnvironmentVariable("TITAN_AUDIT_NETDRIVE");
        if (string.IsNullOrEmpty(drive))
        {
            return;
        }

        var fs = new VoltMachyne.Titan.Platform.Windows.FileSystem.WindowsSecureFileSystem();
        var p = drive + @"\dir\net.txt";
        var e = fs.Probe(p);
        _out.WriteLine("probe=" + (e is null ? "null" : $"{e.Flags} id={e.Identity}"));
        Assert.True(File.Exists(p), "setup: share not mapped");
        if (e?.Identity is { } id)
        {
            var scope = new OperationScope("net", [drive + @"\dir"]);
            var mv = fs.MoveVerified(p, id, drive + @"\dir\moved.txt", scope, scope);
            var rc = fs.RecycleVerified(p, id, scope);
            _out.WriteLine($"move={mv.Success}:{mv.ReasonCode} recycle={rc.Success}:{rc.ReasonCode}");
            Assert.False(mv.Success);
            Assert.False(rc.Success);
        }

        Assert.True(File.Exists(p));
    }

    /// <summary>TITAN_AUDIT_VHD=V: a tiny NTFS VHD created by audit.yml; the disk is filled before quarantining.</summary>
    [Fact]
    public void Full_disk_quarantine_never_loses_track_of_a_file()
    {
        var drive = Environment.GetEnvironmentVariable("TITAN_AUDIT_VHD");
        if (string.IsNullOrEmpty(drive))
        {
            return;
        }

        using var w = new World(drive + @"\");
        var files = Enumerable.Range(0, 30).Select(i => w.Make($@"{w.Temp}\f{i}.tmp", new string('q', 3000 + i))).ToList();
        var plan = w.Plan(files.Select((f, i) => w.Q("a" + i, f)).ToArray());
        var filler = drive + @"\filler.bin";
        try
        {
            var s = new FileStream(filler, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.WriteThrough);
            foreach (var size in new[] { 1024 * 1024, 64 * 1024, 4096, 512 })
            {
                var buf = new byte[size];
                try { while (true) { s.Write(buf, 0, buf.Length); } } catch (IOException) { }
            }

            try { s.Dispose(); } catch (IOException) { }

            for (var i = 0; i < 5000; i++)
            {
                try { File.WriteAllBytes($@"{drive}\fill{i}", new byte[200]); } catch (IOException) { break; }
            }

            _out.WriteLine("free bytes after fill: " + new DriveInfo(drive).AvailableFreeSpace);
            var r = w.Executor().Execute(plan, World.All(plan));
            _out.WriteLine(string.Join(";", r.Outcomes.Select(o => o.ActionId + "=" + o.Status + ":" + o.ReasonCode)));
            var listed = w.Store.Items.Select(i => i.OriginalPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var lost = files.Where(f => !File.Exists(f) && !listed.Contains(f)).ToList();
            _out.WriteLine("lost track of: " + string.Join(", ", lost));
            Assert.Empty(lost);
        }
        finally
        {
            File.Delete(filler);
            foreach (var f in Directory.GetFiles(drive + @"\", "fill*"))
            {
                File.Delete(f);
            }
        }
    }

    [Fact]
    public void Startup_toggle_is_reversible_and_never_deletes_the_entry()
    {
        const string name = "TitanAuditDummy";
        const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        using (var k = Registry.CurrentUser.CreateSubKey(run))
        {
            k.SetValue(name, @"C:\Windows\notepad.exe");
        }

        using (var a0 = Registry.CurrentUser.CreateSubKey(approved))
        {
            a0.DeleteValue(name, false); // starts with no StartupApproved value, as a freshly installed program
        }

        try
        {
            var provider = new WindowsStartupProvider();
            var items = provider.List();
            var item = items.Single(i => i.Name == name);
            Assert.True(item.CanToggle);
            Assert.All(items.Where(i => i.Scope == VoltMachyne.Titan.Core.SystemInfo.StartupScope.AllUsers), i => Assert.False(i.CanToggle));
            Assert.All(items.Where(i => i.Name.Contains("SecurityHealth", StringComparison.OrdinalIgnoreCase)), i => Assert.False(i.CanToggle));
            var exec = new OperationExecutor([new StartupToggleHandler(provider)], new OpenGate(), new NullAudit());
            foreach (var enable in new[] { false, true })
            {
                var a = new PlannedAction("s0", ActionKind.SetStartupItemEnabled, item.Id, null, 0, RiskLevel.Low, "startup.toggle", true, new Dictionary<string, string> { ["enabled"] = enable ? "true" : "false", ["name"] = name });
                var plan = new OperationPlan("startup", "t", new OperationScope("startup", [@"C:\startup"]), [a], DateTimeOffset.UtcNow);
                Assert.Equal(1, exec.Execute(plan, World.All(plan)).Succeeded);
                using var k = Registry.CurrentUser.OpenSubKey(approved)!;
                if (enable)
                {
                    Assert.Null(k.GetValue(name)); // it had no StartupApproved value before: switching on puts back exactly that
                }
                else
                {
                    Assert.Equal(3, ((byte[])k.GetValue(name)!)[0]);
                }

                using var r = Registry.CurrentUser.OpenSubKey(run)!;
                Assert.Equal(@"C:\Windows\notepad.exe", r.GetValue(name));
                Assert.Equal(enable, provider.List().Single(i => i.Name == name).Enabled);
            }
        }
        finally
        {
            using var k = Registry.CurrentUser.CreateSubKey(run);
            k.DeleteValue(name, false);
            using var a = Registry.CurrentUser.CreateSubKey(approved);
            a.DeleteValue(name, false);
            using var before = Registry.CurrentUser.CreateSubKey(@"Software\VoltMachyne\Titan\StartupBefore\Run");
            before.DeleteValue(name, false);
        }
    }

    [Fact]
    public void System_and_program_paths_are_refused_even_inside_a_scope()
    {
        using var w = new World();
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (var p in new[] { win + @"\win.ini", win + @"\System32\notepad.exe", pf + @"\x\y.tmp", @"C:\Users\Default\NTUSER.DAT" })
        {
            var c = WindowsPath.Canonicalize(p).CanonicalPath!;
            var parent = WindowsPath.GetParent(c)!;
            var scope = WindowsPath.IsDriveRoot(parent) ? new OperationScope("x", [c]) : new OperationScope("x", [parent]);
            Assert.False(w.Policy.CheckTarget(c, scope).Allowed, p);
        }
    }
}

[CollectionDefinition("serial", DisableParallelization = true)]
public sealed class SerialCollection { }
