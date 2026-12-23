using VoltMachyne.Titan.Core.Audit;
using VoltMachyne.Titan.Core.Cleaning;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Platform.Windows.FileSystem;
using VoltMachyne.Titan.Platform.Windows.Native;

namespace VoltMachyne.Titan.Platform.Windows.Tests;

public sealed class SecureFileSystemTests : IDisposable
{
    private readonly Sandbox _sb = new();
    private readonly WindowsSecureFileSystem _fs = new();

    public void Dispose() => _sb.Dispose();

    [Fact]
    public void Without_a_safety_ledger_nothing_is_recycled()
    {
        var f = _sb.File1("a.tmp");
        var e = _fs.Probe(f)!;
        var r = _fs.RecycleVerified(f, e.Identity!.Value, TempScope);
        Assert.False(r.Success);
        Assert.True(File.Exists(Win32Path.Extended(f)));
    }

    [Fact]
    public void A_crash_right_after_the_safety_link_leaves_nothing_behind_after_the_next_start()
    {
        var ledger = _sb.Profile + @"\AppData\SafetyLinks";
        var fs = new WindowsSecureFileSystem(ledger) { AfterSafetyLink = _ => throw new InvalidOperationException("power cut") };
        var f = _sb.File1("crash.tmp", "data");
        var e = fs.Probe(f)!;
        if (WindowsSecureFileSystem.RecycleBinUnavailable(f, e.Identity!.Value.Size) is not null)
        {
            return; // no Recycle Bin on this volume: nothing to test
        }

        Assert.Throws<InvalidOperationException>(() => fs.RecycleVerified(f, e.Identity!.Value, TempScope));
        var keeps = Directory.GetFiles(Win32Path.Extended(_sb.Temp), "~titan-keep-*.tmp");
        Assert.Single(keeps);                                   // what a crash leaves: the extra name and its note
        Assert.Single(Directory.GetFiles(ledger, "*.json"));

        Assert.False(Assert.Single(new WindowsSecureFileSystem(ledger).RecoverSafetyLinks()).PutBack); // next start: extra name removed
        Assert.Empty(Directory.GetFiles(Win32Path.Extended(_sb.Temp), "~titan-keep-*.tmp"));
        Assert.Empty(Directory.GetFiles(ledger, "*.json"));
        Assert.Equal("data", File.ReadAllText(Win32Path.Extended(f)));   // the file itself untouched
        Assert.Equal(1, _fs.Probe(f)!.LinkCount);               // and no longer hard-linked (so not blocked later)
    }

    [Fact]
    public void A_note_that_is_not_exactly_ours_or_whose_drive_is_away_is_never_acted_on_and_kept()
    {
        var ledger = _sb.Profile + @"\AppData\SafetyLinks";
        Directory.CreateDirectory(ledger);
        var f = _sb.File1("elsewhere.tmp", "mine");
        var id = _fs.Probe(f)!.Identity!.Value;
        var keep = _sb.Temp + @"\~titan-keep-" + Guid.NewGuid().ToString("N") + ".tmp";
        Assert.True(NativeMethods.CreateHardLink(Win32Path.Extended(keep), Win32Path.Extended(f), IntPtr.Zero));
        File.Delete(Win32Path.Extended(f));
        var target = _sb.Outside + @"\planted.tmp";                       // a note pointing to another folder
        var wrong = Path.Combine(ledger, Path.GetFileNameWithoutExtension(keep) + ".json");
        File.WriteAllText(wrong, System.Text.Json.JsonSerializer.Serialize(new WindowsSecureFileSystem.SafetyLink(keep, target, id.VolumeSerial, id.FileId), VoltMachyne.Titan.Core.Storage.AtomicFile.JsonOptions));
        var away = Path.Combine(ledger, "~titan-keep-away.json");          // a USB disk that is not plugged in
        File.WriteAllText(away, System.Text.Json.JsonSerializer.Serialize(new WindowsSecureFileSystem.SafetyLink(@"Q:\Samples\~titan-keep-away.tmp", @"Q:\Samples\x.wav", "1", "2"), VoltMachyne.Titan.Core.Storage.AtomicFile.JsonOptions));

        Assert.Empty(new WindowsSecureFileSystem(ledger).RecoverSafetyLinks());
        Assert.False(File.Exists(Win32Path.Extended(target)));               // nothing moved there
        Assert.Equal("mine", File.ReadAllText(Win32Path.Extended(keep)));
        Assert.True(File.Exists(wrong));
        Assert.True(File.Exists(away));                                       // kept for when the drive is back
    }

    [Fact]
    public void A_safety_link_that_is_the_only_name_left_goes_back_under_its_name_and_never_over_another_file()
    {
        var ledger = _sb.Profile + @"\AppData\SafetyLinks";
        Directory.CreateDirectory(ledger);
        foreach (var (name, occupied) in new[] { ("lost.tmp", false), ("taken.tmp", true) })
        {
            var f = _sb.File1(name, "kept");
            var id = _fs.Probe(f)!.Identity!.Value;
            var keep = _sb.Temp + @"\~titan-keep-" + Guid.NewGuid().ToString("N") + ".tmp";
            Assert.True(NativeMethods.CreateHardLink(Win32Path.Extended(keep), Win32Path.Extended(f), IntPtr.Zero));
            File.WriteAllText(Path.Combine(ledger, Path.GetFileNameWithoutExtension(keep) + ".json"),
                System.Text.Json.JsonSerializer.Serialize(new WindowsSecureFileSystem.SafetyLink(keep, f, id.VolumeSerial, id.FileId), VoltMachyne.Titan.Core.Storage.AtomicFile.JsonOptions));
            File.Delete(Win32Path.Extended(f));                  // Windows deleted it for good after the crash
            if (occupied)
            {
                File.WriteAllText(Win32Path.Extended(f), "someone else's");
            }

            var done = new WindowsSecureFileSystem(ledger).RecoverSafetyLinks();
            if (occupied)
            {
                Assert.Equal("someone else's", File.ReadAllText(Win32Path.Extended(f))); // never written over
                var r = Assert.Single(done);
                Assert.Equal(_sb.Temp + @"\taken (TITAN).tmp", r.KeptAs);               // the only copy, under a readable name
                Assert.Equal("kept", File.ReadAllText(Win32Path.Extended(r.KeptAs!)));
                Assert.False(File.Exists(Win32Path.Extended(keep)));
            }
            else
            {
                Assert.Equal("kept", File.ReadAllText(Win32Path.Extended(f)));
                Assert.False(File.Exists(Win32Path.Extended(keep)));
                Assert.True(Assert.Single(done).PutBack);            // reported, so it is logged and told
            }
        }
    }

    private OperationScope TempScope => new("t", [_sb.Temp]);

    private OperationScope QScope => new("q", [_sb.Profile + @"\Q"]);

    private string QDir()
    {
        Directory.CreateDirectory(_sb.Profile + @"\Q");
        var q = _sb.Profile + @"\Q\item";
        var r = _fs.EnsureDirectory(q, QScope);
        Assert.True(r.Success, r.ReasonCode + " " + r.Detail);
        return q;
    }

    [Fact]
    public void Probe_returns_identity_and_single_link()
    {
        var p = _sb.File1("a.tmp", "hello");
        var e = _fs.Probe(p)!;
        Assert.NotNull(e.Identity);
        Assert.Equal(5, e.Size);
        Assert.Equal(1, e.LinkCount);
        Assert.False(e.IsReparsePoint);
        Assert.Null(_fs.Probe(_sb.Temp + @"\missing.tmp"));
    }

    [Fact]
    public void Move_verified_moves_the_same_object()
    {
        var p = _sb.File1("m.tmp", "payload");
        var id = _fs.Probe(p)!.Identity!.Value;
        var dst = QDir() + @"\data.bin";
        var r = _fs.MoveVerified(p, id, dst, TempScope, QScope);
        Assert.True(r.Success, r.ReasonCode + " " + r.Detail);
        Assert.False(File.Exists(p));
        Assert.Equal("payload", File.ReadAllText(dst));
        Assert.Equal(id.FileId, _fs.Probe(dst)!.Identity!.Value.FileId);
    }

    [Fact]
    public void A_case_only_rename_on_a_real_disk_is_one_step_on_the_same_file()
    {
        var p = _sb.File1("IMG_1.tmp", "photo");
        var id = _fs.Probe(p)!.Identity!.Value;
        var dst = WindowsPath.GetParent(p) + @"\img_1.tmp";
        var r = _fs.MoveVerified(p, id, dst, TempScope, TempScope);
        Assert.True(r.Success, r.ReasonCode + " " + r.Detail);
        var names = Directory.GetFiles(WindowsPath.GetParent(p)!).Select(Path.GetFileName).ToList();
        Assert.Contains("img_1.tmp", names, StringComparer.Ordinal);
        Assert.DoesNotContain("IMG_1.tmp", names, StringComparer.Ordinal);
        Assert.Equal("photo", File.ReadAllText(dst));
        Assert.Equal(id.FileId, _fs.Probe(dst)!.Identity!.Value.FileId);
    }

    [Fact]
    public void Move_never_overwrites_destination()
    {
        var p = _sb.File1("o.tmp", "new");
        var dst = QDir() + @"\data.bin";
        File.WriteAllText(dst, "existing");
        var r = _fs.MoveVerified(p, _fs.Probe(p)!.Identity!.Value, dst, TempScope, QScope);
        Assert.False(r.Success);
        Assert.Equal("existing", File.ReadAllText(dst));
        Assert.True(File.Exists(p));
    }

    [Fact]
    public void Hard_link_is_refused()
    {
        var p = _sb.File1("h.tmp");
        var link = _sb.Outside + @"\hardlink-to-temp.tmp";
        Assert.True(NativeMethods.CreateHardLink(link, p, IntPtr.Zero));
        try
        {
            var e = _fs.Probe(p)!;
            Assert.Equal(2, e.LinkCount);
            var r = _fs.MoveVerified(p, e.Identity!.Value, QDir() + @"\x", TempScope, QScope);
            Assert.Equal(ReasonCodes.HardLink, r.ReasonCode);
            Assert.Equal(ReasonCodes.HardLink, _fs.DeleteVerified(p, e.Identity!.Value, TempScope).ReasonCode);
            Assert.True(File.Exists(p));
        }
        finally
        {
            File.Delete(link);
        }
    }

    [Fact]
    public void File_symlink_is_reported_and_refused()
    {
        var link = _sb.Temp + @"\link.tmp";
        File.CreateSymbolicLink(link, _sb.Outside + @"\precious.txt");
        var e = _fs.Probe(link)!;
        Assert.True(e.IsReparsePoint);
        var r = _fs.DeleteVerified(link, new FileIdentity("x", "y", 0, 0), TempScope);
        Assert.Equal(ReasonCodes.ReparsePoint, r.ReasonCode);
        Assert.True(File.Exists(_sb.Outside + @"\precious.txt"));
    }

    [Fact]
    public void Junction_is_never_descended_and_its_children_are_refused()
    {
        var j = _sb.Temp + @"\junction";
        Sandbox.Junction(j, _sb.Outside);
        Assert.True(_fs.HasReparsePointInPath(j + @"\precious.txt"));
        var entries = _fs.Enumerate(_sb.Temp, recursive: true, CancellationToken.None).ToList();
        Assert.Contains(entries, e => e.Path.Equals(j, StringComparison.OrdinalIgnoreCase) && e.IsReparsePoint);
        Assert.DoesNotContain(entries, e => e.Path.Contains("precious", StringComparison.OrdinalIgnoreCase));

        // Even with the right identity in hand (obtained by following the junction), deletion through it is refused.
        var outsideId = _fs.Probe(_sb.Outside + @"\precious.txt")!.Identity!.Value;
        Assert.Equal(ReasonCodes.ReparsePoint, _fs.DeleteVerified(j + @"\precious.txt", outsideId, TempScope).ReasonCode);
        Assert.Equal(ReasonCodes.ReparsePoint, _fs.MoveVerified(j + @"\precious.txt", outsideId, QDir() + @"\x", TempScope, QScope).ReasonCode);
    }

    [Fact]
    public void Destination_folder_that_is_a_junction_is_refused()
    {
        var p = _sb.File1("d.tmp");
        Directory.CreateDirectory(_sb.Profile + @"\Q");
        Sandbox.Junction(_sb.Profile + @"\Q\evil", _sb.Outside);
        var r = _fs.MoveVerified(p, _fs.Probe(p)!.Identity!.Value, _sb.Profile + @"\Q\evil\dropped.bin", TempScope, QScope);
        Assert.False(r.Success);
        Assert.True(File.Exists(p));
        Assert.False(File.Exists(_sb.Outside + @"\dropped.bin"));
    }

    [Fact]
    public void Replaced_file_fails_identity_check_TOCTOU()
    {
        var p = _sb.File1("swap.tmp", "one");
        var id = _fs.Probe(p)!.Identity!.Value;
        File.Delete(p);
        File.WriteAllText(p, "one");
        File.SetLastWriteTimeUtc(p, new DateTime(id.LastWriteUtcTicks, DateTimeKind.Utc));
        Assert.Equal(ReasonCodes.IdentityChanged, _fs.DeleteVerified(p, id, TempScope).ReasonCode);
        Assert.True(File.Exists(p));
    }

    [Fact]
    public void Locked_file_is_reported_in_use()
    {
        var p = _sb.File1("lock.tmp");
        var id = _fs.Probe(p)!.Identity!.Value;
        using (new FileStream(p, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(ReasonCodes.InUse, _fs.DeleteVerified(p, id, TempScope).ReasonCode);
        }

        Assert.True(_fs.DeleteVerified(p, id, TempScope).Success);
        Assert.False(File.Exists(p));
    }

    [Fact]
    public void Long_and_unicode_paths_work()
    {
        var deep = string.Join('\\', Enumerable.Repeat("cartella-molto-lunga-ÀÈÌÒÙ-文件", 10));
        var p = _sb.File1(deep + @"\🎵 traccia è.tmp", "ok");
        Assert.True(p.Length > 260);
        var e = _fs.Probe(p)!;
        Assert.NotNull(e.Identity);
        Assert.Contains(_fs.Enumerate(_sb.Temp, true, CancellationToken.None), x => x.Path == p);
        Assert.True(_fs.DeleteVerified(p, e.Identity!.Value, TempScope).Success);
    }

    [Fact]
    public void Scope_is_enforced_by_the_file_system_layer_too()
    {
        var precious = _sb.Outside + @"\precious.txt";
        var id = _fs.Probe(precious)!.Identity!.Value;
        Assert.Equal(ReasonCodes.OutsideAllowedScope, _fs.DeleteVerified(precious, id, TempScope).ReasonCode);
        Assert.Equal(ReasonCodes.OutsideAllowedScope, _fs.EnsureDirectory(_sb.Outside + @"\new", TempScope).ReasonCode);
    }

    [Fact]
    public void Delete_empty_directory_refuses_non_empty()
    {
        var d = _sb.Temp + @"\full";
        _sb.File1(@"full\x.tmp");
        Assert.False(_fs.DeleteEmptyDirectory(d, TempScope).Success);
        Assert.True(Directory.Exists(d));
    }

    [Fact]
    public void Open_read_refuses_symlinks()
    {
        var link = _sb.Temp + @"\l2.tmp";
        File.CreateSymbolicLink(link, _sb.Outside + @"\precious.txt");
        Assert.Throws<IOException>(() => _fs.OpenReadNoFollow(link).Dispose());
        var p = _sb.File1("r.tmp", "read me");
        using var s = new StreamReader(_fs.OpenReadNoFollow(p));
        Assert.Equal("read me", s.ReadToEnd());
    }

    [Fact]
    public void Volume_id_and_free_space_are_available()
    {
        Assert.False(string.IsNullOrEmpty(_fs.GetVolumeId(_sb.Temp)));
        Assert.Equal(ReasonCodes.NotFound, _fs.EnsureDirectory(_sb.Profile + @"\NoRoot\x", new OperationScope("n", [_sb.Profile + @"\NoRoot"])).ReasonCode);
        Assert.True(_fs.GetFreeBytes(_sb.Temp) > 0);
        Assert.Equal(_fs.GetVolumeId(_sb.Temp), _fs.GetVolumeId(_sb.Profile + @"\not\yet\created"));
    }

    [Fact]
    public async Task End_to_end_clean_quarantine_restore_on_real_disk()
    {
        var old = DateTime.UtcNow.AddDays(-5);
        var a = _sb.File1("old1.tmp", "1111", old);
        var b = _sb.File1(@"sub\old2.log", "22", old);
        var fresh = _sb.File1("fresh.tmp", "new", DateTime.UtcNow);
        Sandbox.Junction(_sb.Temp + @"\j", _sb.Outside);
        var locked = _sb.File1("locked.tmp", "L", old);

        var loc = _sb.Locations;
        var policy = new ProtectionPolicy(loc);
        var scanner = new CleanerScanner(_fs, policy, loc, new ResourceGovernor(new NoActivityMonitor(), ResourceProfile.Performance));
        var rule = CleanerRuleSet.LoadEmbedded().Rules.Single(r => r.Id == "user-temp");
        var finding = await scanner.ScanRuleAsync(rule, CancellationToken.None);
        Assert.Equal(ReasonCodes.Ok, finding.StatusCode);
        Assert.Equal(3, finding.Items.Count);
        Assert.DoesNotContain(finding.Items, i => i.Path == fresh);

        var qroot = loc.AppDataRoot + @"\Quarantine";
        Directory.CreateDirectory(Win32Path.Extended(qroot));
        var store = new QuarantineStore(qroot, new InMemoryQuarantineIndex());
        var auditDir = Path.Combine(Win32Path.Extended(_sb.Root), "audit");
        var exec = new OperationExecutor(
            [new QuarantineFileHandler(policy, _fs, store), new QuarantineRestoreHandler(policy, _fs, store)],
            new AllowAll(),
            new AuditLog(auditDir));
        var plan = CleanerScanner.CreatePlan([finding], DateTimeOffset.UtcNow);
        var report = default(OperationReport);
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Write))
        {
            report = exec.Execute(plan, Confirmation.For(plan, plan.Actions.Select(x => x.Id), RiskLevel.Low, DateTimeOffset.UtcNow));
        }

        Assert.True(report.Succeeded == 2, string.Join("; ", report.Outcomes.Select(o => o.ReasonCode + " " + o.Detail)));
        Assert.Equal(ReasonCodes.InUse, report.Outcomes.Single(o => plan.Actions.Single(x => x.Id == o.ActionId).Target == locked).ReasonCode);
        Assert.False(File.Exists(a));
        Assert.False(File.Exists(b));
        Assert.True(File.Exists(locked));
        Assert.Equal(2, store.Items.Count);
        Assert.Equal(-1, AuditLog.Verify(Directory.GetFiles(auditDir).Single()));

        var restore = store.Items.Select((it, i) => new PlannedAction("r" + i, ActionKind.RestoreQuarantineItem, it.OriginalPath, null, it.Size, RiskLevel.Safe, "restore", true, new Dictionary<string, string> { ["itemId"] = it.Id })).ToList();
        var rplan = new OperationPlan("quarantine", "restore", store.Scope, restore, DateTimeOffset.UtcNow);
        var rr = exec.Execute(rplan, Confirmation.For(rplan, rplan.Actions.Select(x => x.Id), RiskLevel.Safe, DateTimeOffset.UtcNow));
        Assert.Equal(2, rr.Succeeded);
        Assert.Equal("1111", File.ReadAllText(a));
        Assert.Equal("22", File.ReadAllText(b));
    }

    private sealed class AllowAll : IModificationGate
    {
        public string CheckModificationsAllowed() => RefusalCodes.None;
    }
}
