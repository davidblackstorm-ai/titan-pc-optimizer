using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32;
using VoltMachyne.Titan.Core.Audit;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Plugins;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Platform.Windows.FileSystem;
using VoltMachyne.Titan.Platform.Windows.Native;
using VoltMachyne.Titan.Platform.Windows.Providers;
using VoltMachyne.Titan.Testing;

namespace VoltMachyne.Titan.Platform.Windows.Tests;

/// <summary>Audio plugins on a real NTFS disk, with synthetic plugins only (never the runner's own plugins).</summary>
public sealed class PluginWindowsTests : IDisposable
{
    private readonly Sandbox _sb = new();
    private readonly WindowsSecureFileSystem _fs = new();
    private readonly string _vst3;
    private readonly string _vst2;
    private readonly string _clap;
    private readonly string _q;

    public PluginWindowsTests()
    {
        _vst3 = _sb.Profile + @"\AppData\Local\Programs\Common\VST3";
        _vst2 = _sb.Profile + @"\Audio\VSTPlugins";
        _clap = _sb.Profile + @"\AppData\Local\Programs\Common\CLAP";
        _q = _sb.Locations.AppDataRoot + @"\Quarantine";
        foreach (var d in new[] { _vst3, _vst2, _clap, _q })
        {
            Directory.CreateDirectory(d);
        }

        var bundle = _vst3 + @"\Acme Synth.vst3";
        Directory.CreateDirectory(bundle + @"\Contents\x86_64-win");
        Directory.CreateDirectory(bundle + @"\Contents\Resources");
        File.WriteAllBytes(bundle + @"\Contents\x86_64-win\Acme Synth.vst3",
            SyntheticPe.Build(["GetPluginFactory"], version: new Dictionary<string, string> { ["CompanyName"] = "Acme Audio", ["FileVersion"] = "2.4.1" }, padding: 70_000));
        File.WriteAllText(bundle + @"\Contents\Resources\moduleinfo.json", """{ "Name": "Acme Synth", "Version": "2.4.1", "Factory Info": { "Vendor": "Acme Audio", }, }""");
        File.WriteAllBytes(_vst3 + @"\Old Delay.vst3", SyntheticPe.Build(["GetPluginFactory"], machine: 0x14C));
        File.WriteAllBytes(_vst2 + @"\Comp76.dll", SyntheticPe.Build(["VSTPluginMain", "main"]));
        File.WriteAllText(_vst2 + @"\Comp76.ini", "[settings]");
        File.WriteAllBytes(_vst2 + @"\helper.dll", SyntheticPe.Build(["Helper"]));
        File.WriteAllBytes(_clap + @"\Surge.clap", SyntheticPe.Build(["clap_entry"]));
        File.WriteAllBytes(_vst3 + @"\ARC System 3.vst3", SyntheticPe.Build(["GetPluginFactory"], version: new Dictionary<string, string> { ["CompanyName"] = "IK Multimedia" }));
    }

    public void Dispose() => _sb.Dispose();

    private PluginRoot[] Roots => [new(_vst3, PluginRootKind.Vst3, "t"), new(_vst2, PluginRootKind.Vst2, "t"), new(_clap, PluginRootKind.Clap, "t")];

    private async Task<IReadOnlyList<AudioPlugin>> Scan(PluginProtection? p = null, IEnumerable<PluginRoot>? roots = null) =>
        (await new PluginCatalog(_fs, new ResourceGovernor(new NoActivityMonitor(), ResourceProfile.Performance))
            .ScanAsync(roots ?? Roots, [], p ?? new PluginProtection(null, null), CancellationToken.None)).Plugins;

    private (OperationExecutor Exec, QuarantineStore Store) Executor(Func<IReadOnlyList<string>> daws)
    {
        var policy = new ProtectionPolicy(_sb.Locations);
        var store = new QuarantineStore(_q, new InMemoryQuarantineIndex());
        return (new OperationExecutor([new PluginQuarantineHandler(policy, _fs, store, daws, () => new PluginProtection(null, null)), new QuarantineRestoreHandler(policy, _fs, store)],
            new AlwaysOpen(), new NoAudit()), store);
    }

    private static OperationReport Run(OperationExecutor e, OperationPlan plan) =>
        e.Execute(plan, Confirmation.For(plan, plan.Actions.Select(a => a.Id), RiskLevel.Medium, DateTimeOffset.UtcNow));

    [Fact]
    public async Task Real_disk_scan_finds_every_format_and_reads_pe_without_loading()
    {
        var list = await Scan();
        Assert.Equal(["ARC System 3", "Acme Synth", "Comp76", "Old Delay", "Surge"], list.Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        var acme = list.Single(p => p.Name == "Acme Synth");
        Assert.True(acme.IsBundle);
        Assert.Equal("Acme Audio", acme.Vendor);
        Assert.Equal(PeArchitecture.X64, acme.Architecture);
        Assert.True(acme.SizeBytes > 70_000);
        Assert.Equal(PeArchitecture.X86, list.Single(p => p.Name == "Old Delay").Architecture);
        Assert.True(list.Single(p => p.Name == "ARC System 3").IsProtected);

        // Titan reads plugin files, it never loads them: the scanned DLLs are not modules of this process.
        // (GetModuleHandle asks the loader directly; listing Process.Modules can fail at random while other DLLs load.)
        Assert.Equal(IntPtr.Zero, GetModuleHandleW(_vst2 + @"\Comp76.dll"));
        Assert.Equal(IntPtr.Zero, GetModuleHandleW("Comp76.dll"));
    }

    [Fact]
    public async Task Junction_inside_a_plugin_folder_is_never_followed_and_a_junction_root_is_not_scanned()
    {
        Directory.CreateDirectory(_sb.Outside + @"\Secret.vst3\Contents\x86_64-win");
        var before = _sb.OutsideSnapshot();
        Sandbox.Junction(_vst3 + @"\Escape", _sb.Outside);
        Sandbox.Junction(_sb.Profile + @"\LinkRoot", _sb.Outside);
        var list = await Scan(roots: [.. Roots, new PluginRoot(_sb.Profile + @"\LinkRoot", PluginRootKind.Any, "user")]);
        Assert.DoesNotContain(list, p => p.Path.Contains("Secret", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(before, _sb.OutsideSnapshot());
    }

    [Fact]
    public async Task Remove_and_restore_on_ntfs_are_byte_for_byte()
    {
        var acme = (await Scan()).Single(p => p.Name == "Acme Synth");
        var hashes = Directory.EnumerateFiles(acme.Path, "*", SearchOption.AllDirectories).ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));
        var pr = PluginRemoval.CreatePlan(acme, _fs, new PluginProtection(null, null), DateTimeOffset.UtcNow);
        Assert.Null(pr.RefusalCode);
        var (exec, store) = Executor(() => []);
        Assert.Equal(2, Run(exec, pr.Plan!).Succeeded);
        PluginRemoval.RemoveEmptyFolders(acme, _fs);
        Assert.False(Directory.Exists(acme.Path));

        var restore = new OperationPlan("cleaner", "restore", store.Scope,
            store.Items.Select((it, i) => new PlannedAction("r" + i, ActionKind.RestoreQuarantineItem, it.OriginalPath, null, it.Size, RiskLevel.Low, "restore", true, new Dictionary<string, string> { ["itemId"] = it.Id })).ToList(),
            DateTimeOffset.UtcNow) { Transactional = true }; // a removed plugin goes back whole or not at all
        Assert.Equal(2, Run(exec, restore).Succeeded);
        foreach (var (f, h) in hashes)
        {
            Assert.Equal(h, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));
        }
    }

    [Fact]
    public async Task Locked_file_rolls_back_the_whole_plugin()
    {
        var acme = (await Scan()).Single(p => p.Name == "Acme Synth");
        var pr = PluginRemoval.CreatePlan(acme, _fs, new PluginProtection(null, null), DateTimeOffset.UtcNow);
        var (exec, store) = Executor(() => []);
        OperationReport r;
        using (new FileStream(Win32Path.Extended(acme.BinaryPath!), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            r = Run(exec, pr.Plan!);
        }

        Assert.Equal(0, r.Succeeded);
        Assert.All(pr.Files, f => Assert.True(File.Exists(f), f));
        Assert.Empty(store.Items);
    }

    [Fact]
    public async Task Read_only_vst2_with_companion_moves_and_comes_back_read_only()
    {
        File.SetAttributes(_vst2 + @"\Comp76.dll", FileAttributes.ReadOnly);
        var comp = (await Scan()).Single(p => p.Name == "Comp76");
        var pr = PluginRemoval.CreatePlan(comp, _fs, new PluginProtection(null, null), DateTimeOffset.UtcNow);
        Assert.Equal(2, pr.Files.Count);
        var (exec, store) = Executor(() => []);
        var r = Run(exec, pr.Plan!);
        Assert.Equal(2, r.Succeeded);
        Assert.True(File.Exists(_vst2 + @"\helper.dll"));
        var restore = new OperationPlan("cleaner", "restore", store.Scope,
            store.Items.Select((it, i) => new PlannedAction("r" + i, ActionKind.RestoreQuarantineItem, it.OriginalPath, null, it.Size, RiskLevel.Low, "restore", true, new Dictionary<string, string> { ["itemId"] = it.Id })).ToList(),
            DateTimeOffset.UtcNow) { Transactional = true }; // a removed plugin goes back whole or not at all
        Assert.Equal(2, Run(exec, restore).Succeeded);
        Assert.True((File.GetAttributes(_vst2 + @"\Comp76.dll") & FileAttributes.ReadOnly) != 0);
        File.SetAttributes(_vst2 + @"\Comp76.dll", FileAttributes.Normal);
    }

    [Fact]
    public async Task Long_unicode_paths_are_found_removed_and_restored()
    {
        var deep = _vst3 + @"\" + string.Join(@"\", Enumerable.Range(0, 8).Select(i => $"Cartella è ü ñ 音 {i:D2} " + new string('x', 20)));
        Directory.CreateDirectory(Win32Path.Extended(deep));
        var file = deep + @"\Ünïcødé Verb 音.vst3";
        File.WriteAllBytes(Win32Path.Extended(file), SyntheticPe.Build(["GetPluginFactory"]));
        Assert.True(file.Length > 260);
        var p = (await Scan()).Single(x => x.Name == "Ünïcødé Verb 音");
        var pr = PluginRemoval.CreatePlan(p, _fs, new PluginProtection(null, null), DateTimeOffset.UtcNow);
        var (exec, store) = Executor(() => []);
        Assert.Equal(1, Run(exec, pr.Plan!).Succeeded);
        Assert.False(File.Exists(Win32Path.Extended(file)));
        var it = store.Items.Single();
        var restore = new OperationPlan("cleaner", "restore", store.Scope,
            [new PlannedAction("r", ActionKind.RestoreQuarantineItem, it.OriginalPath, null, it.Size, RiskLevel.Low, "restore", true, new Dictionary<string, string> { ["itemId"] = it.Id })], DateTimeOffset.UtcNow) { Transactional = true };
        Assert.Equal(1, Run(exec, restore).Succeeded);
        Assert.True(File.Exists(Win32Path.Extended(file)));
    }

    [Fact]
    public async Task A_process_named_like_a_DAW_blocks_removal()
    {
        var fake = _sb.Temp + @"\reaper.exe";
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), fake);
        using var daw = Process.Start(new ProcessStartInfo(fake, "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        try
        {
            Thread.Sleep(300);
            Assert.Contains("reaper", WindowsActivityMonitor.RunningDaws(), StringComparer.OrdinalIgnoreCase);
            var acme = (await Scan()).Single(p => p.Name == "Acme Synth");
            var pr = PluginRemoval.CreatePlan(acme, _fs, new PluginProtection(null, null), DateTimeOffset.UtcNow);
            var (exec, store) = Executor(WindowsActivityMonitor.RunningDaws);
            var r = Run(exec, pr.Plan!);
            Assert.Equal(0, r.Succeeded);
            Assert.Contains(r.Outcomes, o => o.ReasonCode == PluginRemoval.DawRunning);
            Assert.True(Directory.Exists(acme.Path));
            Assert.Empty(store.Items);
        }
        finally
        {
            daw.Kill();
            daw.WaitForExit();
        }
    }

    [Fact]
    public void Vst2_path_is_read_from_a_test_registry_key()
    {
        var key = @"SOFTWARE\VoltMachyneTitanTests\" + Guid.NewGuid().ToString("N")[..8] + @"\VST";
        using (var k = Registry.CurrentUser.CreateSubKey(key))
        {
            k.SetValue("VSTPluginsPath", _vst2);
        }

        try
        {
            var loc = new WindowsPluginLocations(Registry.CurrentUser, null, key, n => n == "LOCALAPPDATA" ? _sb.Profile + @"\AppData\Local" : null);
            var roots = loc.StandardRoots();
            Assert.Contains(roots, r => r.Path == _vst2 && r.Kind == PluginRootKind.Vst2 && r.Origin.StartsWith("HKCU", StringComparison.Ordinal));
            Assert.Contains(roots, r => r.Path == _vst3);
            Assert.Contains(roots, r => r.Path == _clap);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(key[..key.LastIndexOf('\\')]);
        }
    }

    [Fact]
    public async Task Five_thousand_plugins_on_disk_scan_within_bounds()
    {
        var big = _sb.Profile + @"\Audio\Big";
        Directory.CreateDirectory(big);
        var pe = SyntheticPe.Build(["GetPluginFactory"]);
        for (var i = 0; i < 5000; i++)
        {
            File.WriteAllBytes($@"{big}\P{i:D4}.vst3", pe);
        }

        var sw = Stopwatch.StartNew();
        var list = await Scan(roots: [new PluginRoot(big, PluginRootKind.Vst3, "t")]);
        Assert.Equal(5000, list.Count);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), sw.Elapsed.ToString());
    }

    private sealed class AlwaysOpen : IModificationGate
    {
        public string CheckModificationsAllowed() => RefusalCodes.None;
    }

    private sealed class NoAudit : IAuditLog
    {
        public void Write(string module, string evt, string outcome, string? operationId = null, string? target = null, string? detail = null)
        {
        }

        public IReadOnlyList<AuditEntry> ReadRecent(int max) => [];
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr GetModuleHandleW(string name);
}
