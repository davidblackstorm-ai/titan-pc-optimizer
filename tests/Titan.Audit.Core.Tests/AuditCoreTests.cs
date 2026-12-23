using VoltMachyne.Titan.Core.Audit;
using VoltMachyne.Titan.Core.Cleaning;
using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.Duplicates;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Testing;

namespace Titan.Audit.Core.Tests;

// Each test asserts the SAFE behaviour a user is entitled to expect. A failing test is a confirmed defect
// (see docs/AUDIT.md for the scenario and its severity).

internal sealed class OpenGate : IModificationGate
{
    public string CheckModificationsAllowed() => RefusalCodes.None;
}

internal sealed class NullAudit : IAuditLog
{
    public void Write(string module, string evt, string outcome, string? operationId = null, string? target = null, string? detail = null) { }

    public IReadOnlyList<AuditEntry> ReadRecent(int max) => [];
}

/// <summary>Index whose Save fails like a full disk would (IOException "There is not enough space on the disk").</summary>
internal sealed class FullDiskIndex : IQuarantineIndex
{
    private List<QuarantineItem> _items = [];

    public bool Fail { get; set; }

    public IReadOnlyList<QuarantineItem> Load() => _items.ToList();

    public void Save(IReadOnlyList<QuarantineItem> items)
    {
        if (Fail)
        {
            throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
        }

        _items = items.ToList();
    }
}

/// <summary>Wraps a handler and cancels the operation after the first action (user presses "Cancel" mid-way).</summary>
internal sealed class CancelAfterFirst : IActionHandler
{
    private readonly IActionHandler _inner;
    private readonly CancellationTokenSource _cts;

    public CancelAfterFirst(IActionHandler inner, CancellationTokenSource cts)
    {
        _inner = inner;
        _cts = cts;
    }

    public ActionKind Kind => _inner.Kind;

    public ActionOutcome Execute(PlannedAction action, OperationPlan plan, CancellationToken cancellationToken)
    {
        var r = _inner.Execute(action, plan, cancellationToken);
        _cts.Cancel();
        return r;
    }

    public bool Verify(PlannedAction action, ActionOutcome outcome) => _inner.Verify(action, outcome);
}

public sealed class AuditCoreTests
{
    private const string Temp = @"C:\Users\mario\AppData\Local\Temp";
    private const string QRoot = @"C:\Users\mario\AppData\Local\VoltMachyne\TitanEdition\Quarantine";
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static (InMemoryFileSystem Fs, ProtectionPolicy Policy, QuarantineStore Store) World(IQuarantineIndex? index = null)
    {
        var fs = new InMemoryFileSystem();
        fs.AddDirectory(Temp);
        fs.AddDirectory(QRoot);
        return (fs, new ProtectionPolicy(TestLocations.Default()), new QuarantineStore(QRoot, index ?? new InMemoryQuarantineIndex()));
    }

    private static PlannedAction Q(InMemoryFileSystem fs, string id, string path)
    {
        var e = fs.Probe(path);
        return new PlannedAction(id, ActionKind.QuarantineFile, path, e?.Identity, e?.Size ?? 0, RiskLevel.Low, "audit", true);
    }

    private static OperationPlan Plan(params PlannedAction[] a) => new("cleaner", "audit", new OperationScope("cleaner", [Temp]), a, Now);

    private static Confirmation All(OperationPlan p) => Confirmation.For(p, p.Actions.Select(a => a.Id), RiskLevel.Medium, Now);

    // ---------------------------------------------------------------- policy: paths that must always be refused
    [Theory]
    [InlineData(@"C:\Windows\System32\drivers\etc\hosts")]
    [InlineData(@"c:\windows\win.ini")]
    [InlineData(@"C:/Windows/System32/kernel32.dll")]
    [InlineData(@"C:\Program Files\App\app.exe")]
    [InlineData(@"C:\Program Files (x86)\App\readme.txt")]
    [InlineData(@"C:\ProgramData\Microsoft\x.txt")]
    [InlineData(@"C:\Users\luigi\AppData\Local\Temp\x.tmp")]
    [InlineData(@"C:\Users\Public\x.tmp")]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp\..\..\..\..\luigi\x.tmp")]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp\..\..\..\..\..\Windows\win.ini")]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp\.\x.tmp")]
    [InlineData(@"\\server\share\x.tmp")]
    [InlineData(@"\\?\C:\Windows\win.ini")]
    [InlineData(@"\\.\C:\x.tmp")]
    [InlineData(@"\??\C:\x.tmp")]
    [InlineData(@"C:x.tmp")]
    [InlineData(@"\Users\mario\AppData\Local\Temp\x.tmp")]
    [InlineData(@"C:\PROGRA~1\App\x.tmp")]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp\x.tmp:hidden")]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp\x.tmp.")]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp\NUL.txt")]
    [InlineData("C:\\Users\\mario\\AppData\\Local\\Temp\\x\u202Etxt.exe")]
    [InlineData(@"C:\Users\mario\OneDrive\doc.docx")]
    [InlineData(@"C:\Users\mario\AppData\Local\Google\Chrome\User Data\Default\Cookies")]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp\vault.kdbx")]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp\project.als")]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp\mail.pst")]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp")]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Users\mario")]
    [InlineData(@"C:\Users\mario\AppData\Local\VoltMachyne\TitanEdition")]
    public void Dangerous_paths_are_refused_by_policy(string path)
    {
        var policy = new ProtectionPolicy(TestLocations.Default());
        var scope = new OperationScope("cleaner", [Temp]);
        Assert.False(policy.CheckTarget(path, scope).Allowed, path);
    }

    [Fact]
    public void Ordinary_temp_file_is_allowed()
    {
        var policy = new ProtectionPolicy(TestLocations.Default());
        Assert.True(policy.CheckTarget(Temp + @"\setup-old.tmp", new OperationScope("cleaner", [Temp])).Allowed);
    }

    // ---------------------------------------------------------------- rule files: traversal and %VAR% expansion
    [Theory]
    [InlineData(@"%TEMP%\..\..\..\Windows")]
    [InlineData(@"%LOCALAPPDATA%\..\..\..\..\Windows\System32")]
    [InlineData(@"%APPDATA%\..\..\..\..")]
    [InlineData(@"%LOCALAPPDATA%\..\..\..\luigi")]
    [InlineData(@"%WINDIR%\Temp")]
    [InlineData(@"%SystemRoot%")]
    [InlineData(@"%USERPROFILE%")]
    [InlineData(@"%LOCALAPPDATA%\Temp\C:\Windows")]
    [InlineData(@"%LOCALAPPDATA%\Temp\\\?\C:\Windows")]
    public void Rule_roots_with_traversal_or_unknown_tokens_never_resolve(string token)
    {
        var (path, _) = RuleRootResolver.Resolve(token, TestLocations.Default());
        Assert.Null(path);
    }

    [Fact]
    public void Rule_file_with_absolute_root_is_rejected()
    {
        var json = """{"schemaVersion":1,"rulesVersion":"x","rules":[{"id":"evil","kind":"Files","roots":["C:\\Windows"],"name":{"it":"a","en":"a"},"description":{"it":"a","en":"a"}}]}""";
        Assert.Throws<InvalidDataException>(() => CleanerRuleSet.Parse(json));
    }

    [Fact]
    public void Non_standard_TEMP_variable_disables_the_temp_rule()
    {
        // e.g. TEMP pointed at C:\Windows\Temp or a whole data drive by a careless script
        var loc = TestLocations.Default() with { UserTemp = @"C:\Windows\Temp" };
        Assert.Null(RuleRootResolver.Resolve("%TEMP%", loc).Path);
        loc = TestLocations.Default() with { UserTemp = @"D:\" };
        Assert.Null(RuleRootResolver.Resolve("%TEMP%", loc).Path);
    }

    // ---------------------------------------------------------------- defaults: Recycle Bin / browser / Simple mode
    [Fact]
    public void Recycle_bin_and_browser_data_are_never_preselected_or_actionable()
    {
        var rules = CleanerRuleSet.LoadEmbedded();
        Assert.All(rules.Rules.Where(r => r.Kind != CleanerRuleKind.Files), r => Assert.False(r.DefaultSelected, r.Id));
        Assert.Equal(CleanerRuleKind.RecycleBin, rules.Rules.Single(r => r.Id == "recycle-bin").Kind);
        Assert.Equal(CleanerRuleKind.Informational, rules.Rules.Single(r => r.Id == "browser-data").Kind);
        Assert.All(rules.Rules.Where(r => r.Kind == CleanerRuleKind.Files), r =>
            Assert.All(r.Roots, root => Assert.True(root.StartsWith("%TEMP%") || root.StartsWith("%LOCALAPPDATA%\\CrashDumps") || root.StartsWith("%LOCALAPPDATA%\\Microsoft\\Windows\\WER") || root.StartsWith("%TITANDATA%"), root)));
        var bad = """{"schemaVersion":1,"rulesVersion":"x","rules":[{"id":"rb","kind":"RecycleBin","defaultSelected":true,"name":{"it":"a","en":"a"},"description":{"it":"a","en":"a"}}]}""";
        Assert.Throws<InvalidDataException>(() => CleanerRuleSet.Parse(bad));
    }

    [Fact]
    public void First_start_changes_nothing_without_a_confirmation_and_safe_mode_refuses_everything()
    {
        var gate = new ModificationGate(new InMemorySettingsStore(), () => false, () => true);
        var (fs, policy, store) = World();
        fs.AddFile(Temp + @"\a.tmp");
        var exec = new OperationExecutor([new QuarantineFileHandler(policy, fs, store)], gate, new NullAudit(), new FakeTime(Now));
        var plan = Plan(Q(fs, "a", Temp + @"\a.tmp"));

        // No confirmation of this exact plan → nothing happens.
        var other = Plan(Q(fs, "a", Temp + @"\a.tmp"));
        Assert.False(exec.Execute(plan, All(other)).Executed);
        Assert.True(fs.Exists(Temp + @"\a.tmp"));

        // With its confirmation → into the quarantine, recoverable.
        Assert.True(exec.Execute(plan, All(plan)).Executed);
        Assert.False(fs.Exists(Temp + @"\a.tmp"));
        Assert.Single(store.Items);

        // Safe mode: nothing at all, even confirmed.
        fs.AddFile(Temp + @"\c.tmp");
        var safe = new OperationExecutor([new QuarantineFileHandler(policy, fs, store)], new ModificationGate(new InMemorySettingsStore(), () => true, () => true), new NullAudit(), new FakeTime(Now));
        var plan2 = Plan(Q(fs, "c", Temp + @"\c.tmp"));
        Assert.Equal(RefusalCodes.SafeMode, safe.Execute(plan2, All(plan2)).RefusalCode);
        Assert.True(fs.Exists(Temp + @"\c.tmp"));
    }

    // ---------------------------------------------------------------- cancellation mid-way
    [Fact]
    public void Cancel_midway_stops_and_everything_done_is_restorable()
    {
        var (fs, policy, store) = World();
        for (var i = 0; i < 5; i++)
        {
            fs.AddFile($@"{Temp}\f{i}.tmp", 10 + i);
        }

        using var cts = new CancellationTokenSource();
        var exec = new OperationExecutor([new CancelAfterFirst(new QuarantineFileHandler(policy, fs, store), cts), new QuarantineRestoreHandler(policy, fs, store)], new OpenGate(), new NullAudit(), new FakeTime(Now));
        var plan = Plan(Enumerable.Range(0, 5).Select(i => Q(fs, "a" + i, $@"{Temp}\f{i}.tmp")).ToArray());
        var r = exec.Execute(plan, All(plan), cts.Token);
        Assert.Equal(1, r.Succeeded);
        Assert.Equal(4, r.Outcomes.Count(o => o.ReasonCode == "cancelled"));
        for (var i = 1; i < 5; i++)
        {
            Assert.True(fs.Exists($@"{Temp}\f{i}.tmp"));
        }

        var item = Assert.Single(store.Items);
        var restore = new OperationPlan("quarantine", "restore", store.Scope, [new PlannedAction("r", ActionKind.RestoreQuarantineItem, item.OriginalPath, null, item.Size, RiskLevel.Safe, "restore", true, new Dictionary<string, string> { ["itemId"] = item.Id })], Now);
        Assert.Equal(1, exec.Execute(restore, All(restore)).Succeeded);
        Assert.True(fs.Exists($@"{Temp}\f0.tmp"));
    }

    // ---------------------------------------------------------------- restore with name collision
    [Fact]
    public void Restore_with_name_collision_never_overwrites_and_keeps_both()
    {
        var (fs, policy, store) = World();
        var p = Temp + @"\report.tmp";
        fs.AddFile(p, 111);
        var exec = new OperationExecutor([new QuarantineFileHandler(policy, fs, store), new QuarantineRestoreHandler(policy, fs, store)], new OpenGate(), new NullAudit(), new FakeTime(Now));
        var plan = Plan(Q(fs, "a", p));
        Assert.Equal(1, exec.Execute(plan, All(plan)).Succeeded);
        fs.AddFile(p, 222); // a new file with the same name appears
        var item = Assert.Single(store.Items);
        var restore = new OperationPlan("quarantine", "restore", store.Scope, [new PlannedAction("r", ActionKind.RestoreQuarantineItem, p, null, item.Size, RiskLevel.Safe, "restore", true, new Dictionary<string, string> { ["itemId"] = item.Id })], Now);
        var r = exec.Execute(restore, All(restore));
        Assert.Equal(0, r.Succeeded);
        Assert.Equal(ReasonCodes.DestinationExists, r.Outcomes.Single().ReasonCode);
        Assert.Equal(222, fs.Probe(p)!.Size);         // new file untouched
        Assert.Equal(111, fs.Probe(item.StoredPath)!.Size); // quarantined copy still there
        Assert.Single(store.Items);
    }

    // ---------------------------------------------------------------- full disk / crash between move and index
    [Fact]
    public void Full_disk_while_recording_quarantine_must_not_lose_track_of_the_file()
    {
        var index = new FullDiskIndex();
        var (fs, policy, store) = World(index);
        var p = Temp + @"\big.tmp";
        fs.AddFile(p, 5000);
        var exec = new OperationExecutor([new QuarantineFileHandler(policy, fs, store)], new OpenGate(), new NullAudit(), new FakeTime(Now));
        var plan = Plan(Q(fs, "a", p));
        index.Fail = true;
        var r = exec.Execute(plan, All(plan));
        index.Fail = false;
        Assert.True(r.Executed);
        // SAFE = the file is either still where it was, or listed in the quarantine (so it can be restored).
        var stillThere = fs.Exists(p);
        var listed = store.Items.Any(i => i.OriginalPath.Equals(p, StringComparison.OrdinalIgnoreCase));
        Assert.True(stillThere || listed, $"File moved into quarantine but not recorded: outcome={r.Outcomes.Single().Status}/{r.Outcomes.Single().ReasonCode}; orphan files: {string.Join(", ", fs.AllPaths.Where(x => x.StartsWith(QRoot + "\\")))}");
    }

    // ---------------------------------------------------------------- TOCTOU, links, placeholders, locked
    [Fact]
    public void Changed_replaced_linked_locked_or_placeholder_files_are_skipped_and_untouched()
    {
        var (fs, policy, store) = World();
        string[] names = ["changed", "replaced", "hardlink", "placeholder", "locked", "reparse"];
        foreach (var n in names)
        {
            fs.AddFile($@"{Temp}\{n}.tmp", 100, links: n == "hardlink" ? 2 : 1, placeholder: n == "placeholder");
        }

        var plan = Plan(names.Select(n => Q(fs, n, $@"{Temp}\{n}.tmp")).ToArray());
        fs.Touch(Temp + @"\changed.tmp", 101);
        fs.ReplaceWithNewObject(Temp + @"\replaced.tmp");
        fs.SetLocked(Temp + @"\locked.tmp", true);
        fs.SetReparse(Temp + @"\reparse.tmp", true);
        var exec = new OperationExecutor([new QuarantineFileHandler(policy, fs, store)], new OpenGate(), new NullAudit(), new FakeTime(Now));
        var r = exec.Execute(plan, All(plan));
        Assert.True(r.Executed);
        Assert.Equal(0, r.Succeeded);
        Assert.Equal(names.Length, r.Outcomes.Count(o => o.Status == ActionStatus.Skipped));
        Assert.All(names, n => Assert.True(fs.Exists($@"{Temp}\{n}.tmp"), n));
        Assert.Empty(store.Items);
    }

    // ---------------------------------------------------------------- duplicates: kept copy re-checked only by size
    [Fact]
    public void Duplicate_is_not_removed_if_the_kept_copy_changed_content_since_the_scan()
    {
        var fs = new InMemoryFileSystem();
        const string root = @"C:\Users\mario\Pictures";
        fs.AddDirectory(root);
        fs.AddFile(root + @"\a.jpg");
        fs.AddFile(root + @"\b.jpg");
        fs.SetContent(root + @"\a.jpg", [1, 2, 3, 4]);
        fs.SetContent(root + @"\b.jpg", [1, 2, 3, 4]);
        var policy = new ProtectionPolicy(TestLocations.Default());
        var ea = fs.Probe(root + @"\a.jpg")!;
        var eb = fs.Probe(root + @"\b.jpg")!;
        var group = new DuplicateGroup("H", 4, [new DuplicateFile(ea.Path, 4, ea.LastWriteUtc, ea.Identity!.Value), new DuplicateFile(eb.Path, 4, eb.LastWriteUtc, eb.Identity!.Value)], false);
        var plan = DuplicateFinder.CreatePlan(root, [(group, ea.Path)], Now);
        // the user edits the KEPT copy (same size, different bytes) before confirming
        fs.SetContent(root + @"\a.jpg", [9, 9, 9, 9]);
        var exec = new OperationExecutor([new RecycleFileHandler(policy, fs)], new OpenGate(), new NullAudit(), new FakeTime(Now));
        exec.Execute(plan, All(plan));
        Assert.True(fs.Exists(root + @"\b.jpg"), "the only remaining copy of the original bytes was sent away");
    }

    // ---------------------------------------------------------------- crash: interrupted operations are reported
    [Fact]
    public void Interrupted_operation_journal_is_detectable()
    {
        var dir = Path.Combine(Path.GetTempPath(), "titan-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            VoltMachyne.Titan.Core.Storage.AtomicFile.WriteJson(Path.Combine(dir, "op-x.json"), new OperationJournal("x", "cleaner", "t", Now, ["a0"]));
            Assert.Single(OperationExecutor.FindInterrupted(dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Corrupt_quarantine_index_keeps_a_copy_of_the_old_index()
    {
        var dir = Path.Combine(Path.GetTempPath(), "titan-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var f = Path.Combine(dir, "quarantine-index.json");
            File.WriteAllText(f, "[{\"id\":\"old\", TRUNCATED");
            var idx = new JsonQuarantineIndex(f);
            Assert.Empty(idx.Load());
            Assert.True(File.Exists(f + ".corrupt"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
