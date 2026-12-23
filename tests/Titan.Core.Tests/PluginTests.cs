using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Plugins;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Testing;
using Xunit;

namespace VoltMachyne.Titan.Core.Tests;

public sealed class PluginTests
{
    private const string Vst3 = @"C:\Program Files\Common Files\VST3";
    private const string Vst2 = @"C:\Program Files\VSTPlugins";
    private const string Clap = @"C:\Program Files\Common Files\CLAP";
    private const string QRoot = @"C:\Users\mario\AppData\Local\VoltMachyne\TitanEdition\Quarantine";
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    private static readonly Dictionary<string, string> AcmeVersion = new()
    {
        ["CompanyName"] = "Acme Audio GmbH", ["ProductName"] = "Acme Synth", ["FileVersion"] = "2.4.1", ["FileDescription"] = "Acme Synth VST",
    };

    private static PluginRoot[] Roots() =>
    [
        new(Vst3, PluginRootKind.Vst3, "standard"), new(Vst2, PluginRootKind.Vst2, "standard"), new(Clap, PluginRootKind.Clap, "standard"),
    ];

    private static InMemoryFileSystem World()
    {
        var fs = new InMemoryFileSystem();
        foreach (var d in new[] { Vst3, Vst2, Clap, QRoot, @"C:\Users\mario\AppData\Local\VoltMachyne\TitanEdition" })
        {
            fs.AddDirectory(d);
        }

        // VST3 bundle with moduleinfo.json and a 64-bit binary
        var b = Vst3 + @"\Acme Synth.vst3";
        fs.AddDirectory(b);
        fs.AddDirectory(b + @"\Contents");
        fs.AddDirectory(b + @"\Contents\x86_64-win");
        fs.AddDirectory(b + @"\Contents\Resources");
        Put(fs, b + @"\Contents\x86_64-win\Acme Synth.vst3", SyntheticPe.Build(["GetPluginFactory"], version: AcmeVersion));
        Put(fs, b + @"\Contents\Resources\moduleinfo.json", System.Text.Encoding.UTF8.GetBytes("""
            { // JSON5 style
              "Name": "Acme Synth", "Version": "2.4.1",
              "Factory Info": { "Vendor": "Acme Audio", },
              "Classes": [ { "Name": "Acme Synth", "Category": "Audio Module Class", "Vendor": "Acme Audio", }, ],
            }
            """));
        Put(fs, b + @"\Contents\Resources\Snapshots\a.png", new byte[300]);

        // single-file VST3, 32-bit
        Put(fs, Vst3 + @"\Old Delay.vst3", SyntheticPe.Build(["GetPluginFactory"], machine: 0x14C));

        // VST2: plugin with VSTPluginMain + companion .ini, helper DLL without the export, old-style "main"
        Put(fs, Vst2 + @"\Comp76.dll", SyntheticPe.Build(["VSTPluginMain", "main"], version: new Dictionary<string, string> { ["CompanyName"] = "Retro Labs", ["FileVersion"] = "1.0" }));
        Put(fs, Vst2 + @"\Comp76.ini", new byte[20]);
        Put(fs, Vst2 + @"\Comp76-manual.pdf", new byte[20]);
        Put(fs, Vst2 + @"\msvcp_helper.dll", SyntheticPe.Build(["SomeHelper"]));
        Put(fs, Vst2 + @"\OldVerb.dll", SyntheticPe.Build(["main"]));
        Put(fs, Vst2 + @"\notape.dll", new byte[10]); // not even a PE

        // CLAP
        Put(fs, Clap + @"\Surge XT.clap", SyntheticPe.Build(["clap_entry"]));

        // IK Multimedia ARC: protected by default
        Put(fs, Vst3 + @"\ARC System 3.vst3", SyntheticPe.Build(["GetPluginFactory"], version: new Dictionary<string, string> { ["CompanyName"] = "IK Multimedia", ["ProductName"] = "ARC System 3" }));
        return fs;
    }

    private static void Put(InMemoryFileSystem fs, string path, byte[] content)
    {
        fs.AddFile(path, content.Length);
        fs.SetContent(path, content);
    }

    private static PluginCatalog Catalog(InMemoryFileSystem fs) => new(fs, new ResourceGovernor(new NoActivityMonitor(), ResourceProfile.Performance));

    private static async Task<IReadOnlyList<AudioPlugin>> Scan(InMemoryFileSystem fs, IReadOnlyList<InstalledProgram>? programs = null, PluginProtection? prot = null) =>
        (await Catalog(fs).ScanAsync(Roots(), programs ?? [], prot ?? new PluginProtection(null, null), CancellationToken.None)).Plugins;

    [Fact]
    public void Pe_reader_finds_architecture_exports_and_version_without_loading()
    {
        using var s = new MemoryStream(SyntheticPe.Build(["VSTPluginMain", "main"], version: AcmeVersion));
        var pe = PeFile.Read(s)!;
        Assert.Equal(PeArchitecture.X64, pe.Architecture);
        Assert.True(pe.IsDll);
        Assert.True(pe.HasExport("VSTPluginMain"));
        Assert.Equal("Acme Audio GmbH", pe.CompanyName);
        Assert.Equal("Acme Synth", pe.ProductName);
        Assert.Equal("2.4.1", pe.FileVersion);
        using var s32 = new MemoryStream(SyntheticPe.Build(["x"], machine: 0x14C));
        Assert.Equal(PeArchitecture.X86, PeFile.Read(s32)!.Architecture);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Pe_reader_never_throws_on_damaged_files(int kind)
    {
        var good = SyntheticPe.Build(["VSTPluginMain"], version: AcmeVersion);
        var bad = kind switch
        {
            0 => good[..100],
            1 => good.Select((b, i) => i is >= 0x80 and < 0x200 ? (byte)0xFF : b).ToArray(),
            2 => new byte[] { 0x4D, 0x5A },
            _ => good.Select((b, i) => i > 0x200 ? (byte)(b ^ 0x5A) : b).ToArray(),
        };
        using var s = new MemoryStream(bad);
        var r = PeFile.Read(s); // must not throw; may be null or partial
        Assert.True(r is null || r.Exports.Count < 70_000);
    }

    [Fact]
    public async Task Scan_finds_bundles_single_files_vst2_by_export_and_clap()
    {
        var list = await Scan(World());
        var names = list.Select(p => p.Name + "|" + p.Format).ToList();
        Assert.Contains("Acme Synth|Vst3", names);
        Assert.Contains("Old Delay|Vst3", names);
        Assert.Contains("Comp76|Vst2", names);
        Assert.Contains("OldVerb|Vst2", names);
        Assert.Contains("Surge XT|Clap", names);
        Assert.DoesNotContain(list, p => p.Name is "msvcp_helper" or "notape"); // helper DLLs are not plugins
        var acme = list.Single(p => p.Name == "Acme Synth");
        Assert.True(acme.IsBundle);
        Assert.Equal("Acme Audio", acme.Vendor);
        Assert.Equal("2.4.1", acme.Version);
        Assert.Equal(PeArchitecture.X64, acme.Architecture);
        Assert.True(acme.SizeBytes > 300);
        Assert.Equal(PeArchitecture.X86, list.Single(p => p.Name == "Old Delay").Architecture);
        Assert.Equal("Retro Labs", list.Single(p => p.Name == "Comp76").Vendor);
    }

    [Fact]
    public async Task Arc_is_protected_by_default_and_user_patterns_add_more()
    {
        var list = await Scan(World(), prot: new PluginProtection(["Retro Labs"], [Clap + @"\Surge XT.clap"]));
        Assert.True(list.Single(p => p.Name == "ARC System 3").IsProtected);
        Assert.Equal("default", list.Single(p => p.Name == "ARC System 3").ProtectedBy);
        Assert.True(list.Single(p => p.Name == "Comp76").IsProtected);
        Assert.True(list.Single(p => p.Name == "Surge XT").IsProtected);
        Assert.False(list.Single(p => p.Name == "Acme Synth").IsProtected);
        Assert.Equal("default", new PluginProtection(null, null).ProtectedBy("Anything", "IK Multimedia Production srl", @"C:\x.vst3"));
    }

    [Fact]
    public void Program_match_needs_install_folder_or_vendor_and_name()
    {
        InstalledProgram P(string name, string? pub, string? loc) => new("id" + name, name, pub, "1", null, null, "u.exe", null, StartupScope.AllUsers, false, loc);
        var programs = new[] { P("Acme Synth 2", "Acme Audio", null), P("Acme Other", "Acme Audio", null), P("Retro Bundle", "Retro", Vst2 + @"\Retro") };
        Assert.Equal("Acme Synth 2", PluginCatalog.MatchProgram(Vst3 + @"\Acme Synth.vst3", "Acme Synth", "Acme Audio GmbH", programs)?.Name);
        Assert.Null(PluginCatalog.MatchProgram(Vst3 + @"\Bass.vst3", "Bass", "Acme Audio", programs)); // vendor alone is not enough
        Assert.Equal("Retro Bundle", PluginCatalog.MatchProgram(Vst2 + @"\Retro\x.dll", "x", null, programs)?.Name);
    }

    [Fact]
    public async Task Junction_root_is_not_scanned_and_links_inside_are_never_followed()
    {
        var fs = World();
        fs.AddDirectory(Vst3 + @"\Escape", reparse: true);
        fs.AddFile(Vst3 + @"\Escape\Evil.vst3", 10);
        var linkRoot = @"C:\Users\mario\Plugins";
        fs.AddDirectory(linkRoot, reparse: true);
        fs.AddFile(linkRoot + @"\Hidden.vst3", 10);
        var r = await Catalog(fs).ScanAsync([.. Roots(), new PluginRoot(linkRoot, PluginRootKind.Any, "user")], [], new PluginProtection(null, null), CancellationToken.None);
        Assert.DoesNotContain(r.Plugins, p => p.Name is "Evil" or "Hidden");
        Assert.True(r.Skipped.ContainsKey(PluginCatalog.RootIsLink));
    }

    [Fact]
    public async Task Nested_roots_keep_the_specific_folder_and_never_double_count()
    {
        var fs = World();
        PluginRoot[] roots = [new PluginRoot(@"C:\Program Files", PluginRootKind.Vst2, "HKLM"), .. Roots()];
        var r = await Catalog(fs).ScanAsync(roots, [], new PluginProtection(null, null), CancellationToken.None);
        Assert.Single(r.Plugins, p => p.Name == "Acme Synth");
        Assert.Equal(Vst3, r.Plugins.Single(p => p.Name == "Acme Synth").RootPath);
    }

    private static (OperationExecutor Exec, QuarantineStore Store, List<string> Daws) Executor(InMemoryFileSystem fs)
    {
        var policy = new ProtectionPolicy(TestLocations.Default());
        var store = new QuarantineStore(QRoot, new InMemoryQuarantineIndex());
        var daws = new List<string>();
        var exec = new OperationExecutor(
            [new PluginQuarantineHandler(policy, fs, store, () => daws, () => new PluginProtection(null, null), new FakeTime(Now)), new QuarantineRestoreHandler(policy, fs, store, () => daws)],
            new Gate(), new MemoryAudit(), new FakeTime(Now));
        return (exec, store, daws);
    }

    private static OperationReport Run(OperationExecutor exec, OperationPlan plan) =>
        exec.Execute(plan, Confirmation.For(plan, plan.Actions.Select(a => a.Id), RiskLevel.Medium, Now));

    [Fact]
    public async Task History_and_quarantine_list_restores_of_a_plugin_never_mix_versions_or_leave_half_bundles()
    {
        var fs = World();
        var acme = (await Scan(fs)).Single(p => p.Name == "Acme Synth");
        var (exec, store, _) = Executor(fs);
        Assert.Equal(3, Run(exec, PluginRemoval.CreatePlan(acme, fs, new PluginProtection(null, null), Now).Plan!).Succeeded);
        var items = store.Items.OrderBy(i => i.OriginalPath, StringComparer.Ordinal).ToList();

        // One row only (quarantine list): the plan widens to the whole bundle, all-or-nothing, no «keep both».
        var (one, keepBoth) = VoltMachyne.Titan.Core.History.HistoryService.PlanRestoreItems([items[0]], store, fs, Now);
        Assert.True(one.Transactional);
        Assert.Equal(0, keepBoth);
        Assert.Equal(3, one.Actions.Count);
        Assert.All(one.Actions, a => Assert.Null(a.Param("restoreAs")));

        // A newer version put a file back: nothing of the old one returns, every record stays.
        fs.AddFile(items[^1].OriginalPath, 7);
        var (plan, _) = VoltMachyne.Titan.Core.History.HistoryService.PlanRestoreItems(items, store, fs, Now);
        Assert.Equal(0, Run(exec, plan).Succeeded);
        Assert.All(items.Take(2), i => Assert.False(fs.Exists(i.OriginalPath)));
        Assert.Equal(3, store.Items.Count);

        // A hand-made plan (half bundle, not all-or-nothing) is refused by the backend itself.
        var half = new OperationPlan("quarantine", "restore", store.Scope,
            [new PlannedAction("x", ActionKind.RestoreQuarantineItem, items[0].OriginalPath, null, 1, RiskLevel.Safe, "restore", true, new Dictionary<string, string> { ["itemId"] = items[0].Id })], Now);
        var hr = Run(exec, half);
        Assert.Equal(0, hr.Succeeded);
        Assert.Equal(QuarantineRestoreHandler.RestoreWhole, hr.Outcomes.Single().ReasonCode);
        Assert.False(fs.Exists(items[0].OriginalPath));
    }

    [Fact]
    public void An_ordinary_file_quarantined_from_a_folder_now_looking_like_a_plugin_folder_still_goes_back()
    {
        var fs = World();
        const string doc = @"C:\Users\mario\Documents\VST\manual.pdf";
        fs.AddDirectory(@"C:\Users\mario\Documents\VST");
        fs.AddDirectory(QRoot + @"\old");
        var stored = QRoot + @"\old\manual.pdf";
        fs.AddFile(stored, 10);
        var (exec, store, _) = Executor(fs);
        var id = fs.Probe(stored)!.Identity!.Value;
        Assert.True(store.TryAdd(new QuarantineItem("old1", doc, stored, @"C:\Users\mario", 10, id, Now, "op-old", "files"), out _));
        store.EndMove("old1");
        var (plan, _) = VoltMachyne.Titan.Core.History.HistoryService.PlanRestoreItems(store.Items.ToList(), store, fs, Now);
        Assert.False(plan.Transactional);
        Assert.Equal(1, Run(exec, plan).Succeeded);
        Assert.True(fs.Exists(doc));
        Assert.Empty(store.Items);
    }

    [Fact]
    public void Ordinary_restores_keep_nothing_in_memory_for_rollback()
    {
        var fs = World();
        var policy = new ProtectionPolicy(TestLocations.Default());
        var store = new QuarantineStore(QRoot, new InMemoryQuarantineIndex());
        var restore = new QuarantineRestoreHandler(policy, fs, store);
        var exec = new OperationExecutor([restore], new Gate(), new MemoryAudit(), new FakeTime(Now));
        fs.AddDirectory(QRoot + @"\old");
        fs.AddDirectory(@"C:\Users\mario\Documents");
        for (var i = 0; i < 200; i++)
        {
            var stored = QRoot + $@"\old\f{i}.txt";
            fs.AddFile(stored, 5);
            Assert.True(store.TryAdd(new QuarantineItem("o" + i, $@"C:\Users\mario\Documents\f{i}.txt", stored, @"C:\Users\mario", 5, fs.Probe(stored)!.Identity!.Value, Now, "op", "files"), out _));
            store.EndMove("o" + i);
        }

        var (plan, _) = VoltMachyne.Titan.Core.History.HistoryService.PlanRestoreItems(store.Items.ToList(), store, fs, Now);
        Assert.Equal(200, Run(exec, plan).Succeeded);
        Assert.Equal(0, restore.PendingRollbacks);
    }

    [Fact]
    public async Task Two_plugin_restores_running_at_the_same_time_never_break_each_others_all_or_nothing()
    {
        var fs = World();
        var list = await Scan(fs);
        var policy = new ProtectionPolicy(TestLocations.Default());
        var store = new QuarantineStore(QRoot, new InMemoryQuarantineIndex());
        Action? during = null;
        var calls = 0;
        IReadOnlyList<string> Daws()
        {
            if (++calls == 2 && during is { } d)
            {
                during = null;
                d(); // plan B runs in the middle of plan A
            }

            return [];
        }

        var exec = new OperationExecutor(
            [new PluginQuarantineHandler(policy, fs, store, () => [], () => new PluginProtection(null, null), new FakeTime(Now)), new QuarantineRestoreHandler(policy, fs, store, Daws)],
            new Gate(), new MemoryAudit(), new FakeTime(Now));
        var acme = list.Single(p => p.Name == "Acme Synth");
        var delay = list.Single(p => p.Name == "Old Delay");
        Assert.Equal(3, Run(exec, PluginRemoval.CreatePlan(acme, fs, new PluginProtection(null, null), Now).Plan!).Succeeded);
        var acmeItems = store.Items.OrderBy(i => i.OriginalPath, StringComparer.Ordinal).ToList();
        Assert.True(Run(exec, PluginRemoval.CreatePlan(delay, fs, new PluginProtection(null, null), Now).Plan!).Succeeded > 0);
        var delayItems = store.Items.Except(acmeItems).ToList();
        fs.AddFile(acmeItems[^1].OriginalPath, 7); // A will hit this one and must undo all it did

        var (planB, _) = VoltMachyne.Titan.Core.History.HistoryService.PlanRestoreItems(delayItems, store, fs, Now);
        OperationReport? rb = null;
        during = () => rb = Run(exec, planB);
        var (planA, _) = VoltMachyne.Titan.Core.History.HistoryService.PlanRestoreItems(acmeItems, store, fs, Now);
        var ra = Run(exec, planA);

        Assert.Equal(0, ra.Succeeded);
        Assert.DoesNotContain(ra.Outcomes, o => o.Detail == "rollback-failed");
        Assert.All(acmeItems.Take(2), i => Assert.False(fs.Exists(i.OriginalPath))); // no half bundle of A
        Assert.Equal(3, store.Items.Count(i => acmeItems.Any(a => a.Id == i.Id)));
        Assert.Equal(delayItems.Count, rb!.Succeeded); // B stayed done
        Assert.All(delayItems, i => Assert.True(fs.Exists(i.OriginalPath)));
    }

    [Fact]
    public async Task A_plugin_restore_that_cannot_finish_puts_nothing_back_and_keeps_every_record()
    {
        var fs = World();
        var acme = (await Scan(fs)).Single(p => p.Name == "Acme Synth");
        var (exec, store, _) = Executor(fs);
        Assert.Equal(3, Run(exec, PluginRemoval.CreatePlan(acme, fs, new PluginProtection(null, null), Now).Plan!).Succeeded);
        var items = store.Items.Where(i => i.Source == PluginRemoval.QuarantineSource).OrderBy(i => i.OriginalPath, StringComparer.Ordinal).ToList();
        fs.AddFile(items[^1].OriginalPath, 7); // a newer version put one of its files back meanwhile
        var actions = items.Select((it, i) => new PlannedAction("r" + i, ActionKind.RestoreQuarantineItem, it.OriginalPath, null, it.Size, RiskLevel.Safe, "restore", true,
            new Dictionary<string, string> { ["itemId"] = it.Id })).ToList();
        var r = Run(exec, new OperationPlan("quarantine", "restore", store.Scope, actions, Now) { Transactional = true });
        Assert.Equal(0, r.Succeeded);
        Assert.All(items.Take(2), i => Assert.False(fs.Exists(i.OriginalPath))); // not one file of the old version is back
        Assert.Equal(3, store.Items.Count(i => i.Source == PluginRemoval.QuarantineSource)); // all still listed and restorable
        Assert.All(items, i => Assert.True(fs.Exists(i.StoredPath)));
    }

    [Fact]
    public async Task Remove_moves_the_whole_bundle_to_quarantine_and_restore_brings_it_back_byte_for_byte()
    {
        var fs = World();
        var acme = (await Scan(fs)).Single(p => p.Name == "Acme Synth");
        var binary = acme.BinaryPath!;
        var before = ReadAll(fs, binary);
        var pr = PluginRemoval.CreatePlan(acme, fs, new PluginProtection(null, null), Now);
        Assert.Null(pr.RefusalCode);
        Assert.Equal(3, pr.Files.Count); // binary, moduleinfo, snapshot: the exact files shown in the confirmation
        var (exec, store, _) = Executor(fs);
        var r = Run(exec, pr.Plan!);
        Assert.Equal(3, r.Succeeded);
        PluginRemoval.RemoveEmptyFolders(acme, fs);
        Assert.False(fs.Exists(acme.Path));
        Assert.Equal(3, store.Items.Count(i => i.Source == PluginRemoval.QuarantineSource));

        var restore = new OperationPlan("cleaner", "restore", store.Scope,
            store.Items.Select((it, i) => new PlannedAction("r" + i, ActionKind.RestoreQuarantineItem, it.OriginalPath, null, it.Size, RiskLevel.Low, "restore", true, new Dictionary<string, string> { ["itemId"] = it.Id })).ToList(), Now) { Transactional = true };
        var rr = Run(exec, restore);
        Assert.Equal(3, rr.Succeeded);
        Assert.Equal(before, ReadAll(fs, binary));
        Assert.True(fs.Exists(acme.Path + @"\Contents\Resources\moduleinfo.json"));
        Assert.Empty(store.Items);
    }

    [Fact]
    public async Task A_music_program_that_opens_half_way_keeps_the_moved_files_in_quarantine_never_back_in_the_folder()
    {
        var fs = World();
        var acme = (await Scan(fs)).Single(p => p.Name == "Acme Synth");
        var policy = new ProtectionPolicy(TestLocations.Default());
        var store = new QuarantineStore(QRoot, new InMemoryQuarantineIndex());
        var calls = 0;
        IReadOnlyList<string> Daws() => ++calls > 1 ? ["Ableton Live"] : [];
        var exec = new OperationExecutor(
            [new PluginQuarantineHandler(policy, fs, store, Daws, () => new PluginProtection(null, null), new FakeTime(Now)), new QuarantineRestoreHandler(policy, fs, store, Daws)],
            new Gate(), new MemoryAudit(), new FakeTime(Now));
        var plan = PluginRemoval.CreatePlan(acme, fs, new PluginProtection(null, null), Now).Plan!;
        var first = plan.Actions[0].Target;
        var r = Run(exec, plan);
        Assert.Equal(1, r.Succeeded); // honestly reported: that file is in the quarantine, its rollback was held back
        Assert.False(fs.Exists(first)); // not put back while the DAW runs
        var kept = Assert.Single(store.Items);
        Assert.Equal(first, kept.OriginalPath, ignoreCase: true); // listed and restorable later
        Assert.Contains(r.Outcomes, o => o.Detail == "rollback-failed");
    }

    [Fact]
    public async Task No_plugin_is_put_back_while_a_music_program_is_open_whoever_asks_for_it()
    {
        var fs = World();
        var acme = (await Scan(fs)).Single(p => p.Name == "Acme Synth");
        var (exec, store, daws) = Executor(fs);
        Run(exec, PluginRemoval.CreatePlan(acme, fs, new PluginProtection(null, null), Now).Plan!);
        daws.Add("Ableton Live");
        var restore = new OperationPlan("history", "restore", store.Scope,
            store.Items.Select((it, i) => new PlannedAction("r" + i, ActionKind.RestoreQuarantineItem, it.OriginalPath, null, it.Size, RiskLevel.Low, "restore", true, new Dictionary<string, string> { ["itemId"] = it.Id })).ToList(), Now) { Transactional = true };
        var rr = Run(exec, restore);
        Assert.Equal(0, rr.Succeeded);
        Assert.All(rr.Outcomes, o => Assert.Equal(PluginRemoval.DawRunning, o.ReasonCode));
        Assert.Equal(3, store.Items.Count); // still safely in the quarantine
        Assert.False(fs.Exists(acme.BinaryPath!));
    }

    [Fact]
    public async Task Vst2_removal_takes_its_companion_ini_but_nothing_else()
    {
        var fs = World();
        var comp = (await Scan(fs)).Single(p => p.Name == "Comp76");
        var pr = PluginRemoval.CreatePlan(comp, fs, new PluginProtection(null, null), Now);
        Assert.Equal([Vst2 + @"\Comp76.dll", Vst2 + @"\Comp76.ini"], pr.Files.Order(StringComparer.OrdinalIgnoreCase).ToArray());
        var (exec, _, _) = Executor(fs);
        Assert.Equal(2, Run(exec, pr.Plan!).Succeeded);
        Assert.True(fs.Exists(Vst2 + @"\Comp76-manual.pdf"));
        Assert.True(fs.Exists(Vst2 + @"\msvcp_helper.dll"));
    }

    [Fact]
    public async Task Removal_is_refused_while_a_DAW_runs_and_nothing_moves()
    {
        var fs = World();
        var acme = (await Scan(fs)).Single(p => p.Name == "Acme Synth");
        var pr = PluginRemoval.CreatePlan(acme, fs, new PluginProtection(null, null), Now);
        var (exec, store, daws) = Executor(fs);
        daws.Add("Ableton Live 12 Suite");
        var r = Run(exec, pr.Plan!);
        Assert.Equal(0, r.Succeeded);
        Assert.Contains(r.Outcomes, o => o.ReasonCode == PluginRemoval.DawRunning);
        Assert.True(fs.Exists(acme.BinaryPath!));
        Assert.Empty(store.Items);
    }

    [Fact]
    public async Task Protected_plugin_is_refused_at_planning_and_again_by_the_backend()
    {
        var fs = World();
        var arc = (await Scan(fs)).Single(p => p.Name == "ARC System 3");
        Assert.Equal(PluginRemoval.Protected, PluginRemoval.CreatePlan(arc, fs, new PluginProtection(null, null), Now).RefusalCode);

        // A plan built by hand (bypassing the page) is still refused by the handler.
        var e = fs.Probe(arc.Path)!;
        var plan = new OperationPlan("plugins", "x", new OperationScope("plugins", [Vst3]),
            [new PlannedAction("a", ActionKind.QuarantinePlugin, arc.Path, e.Identity, e.Size, RiskLevel.Medium, "x", true, new Dictionary<string, string> { ["name"] = "Something", ["vendor"] = "IK Multimedia", ["plugin"] = arc.Path })], Now)
        { Transactional = true };
        var (exec, _, _) = Executor(fs);
        var r = Run(exec, plan);
        Assert.Equal(PluginRemoval.Protected, r.Outcomes.Single().ReasonCode);
        Assert.True(fs.Exists(arc.Path));
    }

    [Fact]
    public async Task A_locked_file_in_the_bundle_rolls_back_every_file_already_moved()
    {
        var fs = World();
        var acme = (await Scan(fs)).Single(p => p.Name == "Acme Synth");
        var pr = PluginRemoval.CreatePlan(acme, fs, new PluginProtection(null, null), Now);
        fs.SetLocked(pr.Files[^1], true);
        var (exec, store, _) = Executor(fs);
        var r = Run(exec, pr.Plan!);
        Assert.Equal(0, r.Succeeded);
        Assert.All(pr.Files, f => Assert.True(fs.Exists(f), f));
        Assert.Empty(store.Items);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\vstplug.dll", @"C:\Windows\System32")]
    [InlineData(@"C:\Program Files\Common Files\evil.dll", @"C:\Program Files\Common Files")]
    [InlineData(@"C:\Program Files\x.dll", @"C:\Program Files")]
    [InlineData(@"C:\x.dll", @"C:\")]
    [InlineData(@"C:\Users\luigi\VST\x.dll", @"C:\Users\luigi\VST")]
    [InlineData(@"C:\Users\mario\OneDrive\VST\x.dll", @"C:\Users\mario\OneDrive\VST")]
    [InlineData(@"C:\Program Files\Common Files\VST3\..\..\..\Windows\x.dll", @"C:\Program Files\Common Files\VST3")]
    [InlineData(@"C:\ProgramData\VST\x.dll", @"C:\ProgramData\VST")]
    [InlineData(@"C:\Program Files\WindowsApps\VST\x.dll", @"C:\Program Files\WindowsApps\VST")]
    public void Plugin_path_rule_refuses_system_and_broad_folders(string target, string root)
    {
        var policy = new ProtectionPolicy(TestLocations.Default());
        if (root.Length > 3)
        {
            Assert.False(policy.CheckPluginTarget(target, new OperationScope("plugins", [root])).Allowed);
        }
        else
        {
            Assert.ThrowsAny<ArgumentException>(() => new OperationScope("plugins", [root])); // a drive root is never a scope
        }
    }

    [Theory]
    [InlineData(@"C:\Program Files\Common Files\VST3\A.vst3\Contents\x86_64-win\A.vst3", @"C:\Program Files\Common Files\VST3")]
    [InlineData(@"C:\Program Files\VSTPlugins\Comp.dll", @"C:\Program Files\VSTPlugins")]
    [InlineData(@"C:\Users\mario\AppData\Local\Programs\Common\VST3\B.vst3", @"C:\Users\mario\AppData\Local\Programs\Common\VST3")]
    [InlineData(@"D:\Audio\Plugins\Ü-Verb ünïcødé.clap", @"D:\Audio\Plugins")]
    public void Plugin_path_rule_allows_real_plugin_folders(string target, string root)
    {
        var policy = new ProtectionPolicy(TestLocations.Default());
        Assert.True(policy.CheckPluginTarget(target, new OperationScope("plugins", [root])).Allowed);
    }

    [Fact]
    public async Task Export_lists_every_plugin_and_neutralises_formula_cells()
    {
        var list = (await Scan(World())).ToList();
        list.Add(list[0] with { Name = "=HYPERLINK(\"x\")", Id = "evil" });
        var csv = PluginExport.ToCsv(list);
        Assert.Contains("'=HYPERLINK", csv);
        Assert.Equal(list.Count + 1, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains(@"C:\Program Files\Common Files\VST3\Acme Synth.vst3", PluginExport.ToText(list));
    }

    [Fact]
    public async Task Html_export_escapes_every_value_and_loads_nothing()
    {
        var list = (await Scan(World())).ToList();
        list.Add(list[0] with { Name = "<script>alert(1)</script>", Vendor = "A & B \"q\"", Id = "evil", Path = @"C:\Program Files\VSTPlugins\<img src=x>.dll" });
        var html = PluginExport.ToHtml(list, "Plugin <audio>");
        Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("A &amp; B", html, StringComparison.Ordinal);
        Assert.Contains("default-src 'none'", html, StringComparison.Ordinal);
        Assert.Contains(list.Count + " plugins", html, StringComparison.Ordinal);
        Assert.Contains(@"C:\Program Files\Common Files\VST3\Acme Synth.vst3", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicates_are_the_same_plugin_in_another_folder_or_bitness_never_another_format()
    {
        AudioPlugin P(string name, PluginFormat f, string path, PeArchitecture a = PeArchitecture.X64) =>
            new() { Id = path, Name = name, Format = f, Path = path, RootPath = path[..path.LastIndexOf('\\')], Architecture = a };
        var a64 = P("Serum", PluginFormat.Vst2, @"C:\Program Files\VSTPlugins\Serum_x64.dll");
        var a32 = P("Serum", PluginFormat.Vst2, @"C:\Program Files (x86)\VSTPlugins\Serum.dll", PeArchitecture.X86);
        var other = P("Serum (64-bit)", PluginFormat.Vst2, @"D:\Plugins\Serum (64-bit).dll");
        var vst3 = P("Serum", PluginFormat.Vst3, @"C:\Program Files\Common Files\VST3\Serum.vst3");
        var single = P("Diva", PluginFormat.Vst2, @"C:\Program Files\VSTPlugins\Diva.dll");
        var all = new[] { a64 with { Name = "Serum_x64" }, a32, other, vst3, single };
        var d = PluginDuplicates.Find(all);
        Assert.Equal(2, d[a64.Path].Count);
        Assert.Contains(d[a32.Path], x => x.Path == other.Path);
        Assert.False(d.ContainsKey(vst3.Path)); // VST3 and VST2 are different formats, not copies
        Assert.False(d.ContainsKey(single.Path));
    }

    [Fact]
    public async Task Scan_reports_progress()
    {
        var reports = new List<PluginScanProgress>();
        var progress = new SyncProgress<PluginScanProgress>(reports.Add);
        var r = await Catalog(World()).ScanAsync(Roots(), [], new PluginProtection(null, null), CancellationToken.None, progress);
        Assert.NotEmpty(r.Plugins);
        Assert.NotEmpty(reports);
        Assert.All(reports, x => Assert.False(string.IsNullOrEmpty(x.Folder)));
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    [Fact]
    public async Task Five_thousand_plugins_scan_with_bounded_time()
    {
        var fs = new InMemoryFileSystem();
        fs.AddDirectory(Vst3);
        var pe = SyntheticPe.Build(["GetPluginFactory"], version: AcmeVersion);
        for (var i = 0; i < 5000; i++)
        {
            Put(fs, $@"{Vst3}\P{i:D4}.vst3", pe);
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await Catalog(fs).ScanAsync([new PluginRoot(Vst3, PluginRootKind.Vst3, "standard")], [], new PluginProtection(null, null), CancellationToken.None);
        Assert.Equal(5000, r.Plugins.Count);
        Assert.True(sw.ElapsedMilliseconds < 20_000, sw.ElapsedMilliseconds + " ms");
    }

    private static byte[] ReadAll(InMemoryFileSystem fs, string path)
    {
        using var s = fs.OpenReadNoFollow(path);
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    [Theory]
    [InlineData("ARC 3", null, @"C:\Program Files\VSTPlugins\ARC 3.dll")]
    [InlineData("ARC4", null, @"C:\Program Files\VSTPlugins\ARC4.dll")]
    [InlineData("arc_system", null, @"C:\Program Files\VSTPlugins\arc_system.dll")]
    [InlineData("Room", null, @"C:\Program Files\VSTPlugins\IK Multimedia\Room.dll")]
    [InlineData("Correction", null, @"C:\Program Files\Common Files\VST3\ARC System 3\Correction.vst3")]
    [InlineData("", null, "")]
    [InlineData("Unknown", null, @"\\?\GLOBALROOT\Device\x.dll")]
    public void Arc_is_protected_by_name_or_path_even_without_vendor_and_fails_closed(string name, string? vendor, string path) =>
        Assert.Equal("default", new PluginProtection(null, null).ProtectedBy(name, vendor, path));

    [Theory]
    [InlineData("Arcade", "Output", @"C:\Program Files\Common Files\VST3\Arcade.vst3")]
    [InlineData("Search Synth", null, @"C:\Program Files\Common Files\VST3\Search Synth.vst3")]
    [InlineData("Arctic Pad", null, @"C:\Program Files\VSTPlugins\Arctic Pad.dll")]
    public void Words_that_only_contain_arc_are_not_protected(string name, string? vendor, string path) =>
        Assert.Null(new PluginProtection(null, null).ProtectedBy(name, vendor, path));

    [Fact]
    public void User_pattern_also_matches_the_path() =>
        Assert.Equal("user", new PluginProtection(["MyStudio"], null).ProtectedBy("Comp", null, @"C:\Program Files\VSTPlugins\MyStudio\Comp.dll"));

    [Fact]
    public async Task A_removed_plugin_comes_back_even_after_its_folder_was_protected()
    {
        var fs = World();
        var acme = (await Scan(fs)).Single(p => p.Name == "Acme Synth");
        var policy = new ProtectionPolicy(TestLocations.Default());
        var store = new QuarantineStore(QRoot, new InMemoryQuarantineIndex());
        var exec = new OperationExecutor(
            [new PluginQuarantineHandler(policy, fs, store, () => [], () => new PluginProtection(null, null), new FakeTime(Now)), new QuarantineRestoreHandler(policy, fs, store, () => [])],
            new Gate(), new MemoryAudit(), new FakeTime(Now));
        Assert.Equal(3, Run(exec, PluginRemoval.CreatePlan(acme, fs, new PluginProtection(null, null), Now).Plan!).Succeeded);
        var items = store.Items.ToList();
        policy.Exclusions.Add(VoltMachyne.Titan.Core.Exclusions.ExclusionRule.PathRule(Vst3)!);
        var (plan, _) = VoltMachyne.Titan.Core.History.HistoryService.PlanRestoreItems(items, store, fs, Now);
        Assert.Equal(3, Run(exec, plan).Succeeded);
        Assert.Empty(store.Items);
        // A new removal there is still refused: the protection holds for everything but putting the plugin back.
        Assert.Equal(VoltMachyne.Titan.Core.Safeguard.ReasonCodes.UserExcluded, policy.CheckPluginTarget(items[0].OriginalPath, new VoltMachyne.Titan.Core.Safeguard.OperationScope("p", [Vst3])).ReasonCode);
    }
}
