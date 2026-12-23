using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.Cleaning;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Testing;

namespace VoltMachyne.Titan.Core.Tests;

public class CleanerTests
{
    private const string Temp = @"C:\Users\mario\AppData\Local\Temp";
    private readonly InMemoryFileSystem _fs = new();
    private readonly KnownLocations _loc = TestLocations.Default();
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    private CleanerScanner Scanner(KnownLocations? loc = null) =>
        new(_fs, new ProtectionPolicy(loc ?? _loc), loc ?? _loc, new ResourceGovernor(new NoActivityMonitor(), ResourceProfile.Performance), _time);

    [Fact]
    public void Embedded_rules_load_and_are_safe_by_construction()
    {
        var set = CleanerRuleSet.LoadEmbedded();
        Assert.Equal(1, set.SchemaVersion);
        Assert.False(string.IsNullOrEmpty(set.RulesVersion));
        Assert.False(set.Rules.Single(r => r.Kind == CleanerRuleKind.RecycleBin).DefaultSelected);
        Assert.All(set.Rules.Where(r => r.Category == "browser"), r => Assert.Equal(CleanerRuleKind.Informational, r.Kind));
        Assert.All(set.Rules, r => Assert.False(string.IsNullOrWhiteSpace(r.Name.It) || string.IsNullOrWhiteSpace(r.Name.En)));
        Assert.All(set.Rules.Where(r => r.Kind == CleanerRuleKind.Files), r => Assert.True(r.MinAgeHours >= 24));
    }

    [Fact]
    public void Rule_set_rejects_preselected_recycle_bin() =>
        Assert.Throws<InvalidDataException>(() => CleanerRuleSet.Parse("""
            {"schemaVersion":1,"rulesVersion":"x","rules":[{"id":"rb","kind":"RecycleBin","defaultSelected":true,"name":{"it":"a","en":"a"},"description":{"it":"a","en":"a"}}]}
            """));

    [Fact]
    public void Rule_set_rejects_literal_paths_and_unknown_schema()
    {
        Assert.Throws<InvalidDataException>(() => CleanerRuleSet.Parse("""
            {"schemaVersion":1,"rulesVersion":"x","rules":[{"id":"r","kind":"Files","roots":["C:\\Windows"],"name":{"it":"a","en":"a"},"description":{"it":"a","en":"a"}}]}
            """));
        Assert.Throws<InvalidDataException>(() => CleanerRuleSet.Parse("""{"schemaVersion":2,"rulesVersion":"x","rules":[]}"""));
    }

    [Fact]
    public void Non_standard_temp_disables_the_rule()
    {
        var loc = _loc with { UserTemp = @"C:\" };
        var (path, code) = RuleRootResolver.Resolve("%TEMP%", loc);
        Assert.Null(path);
        Assert.Equal("rule.temp-not-standard", code);
    }

    [Fact]
    public async Task Scanner_skips_recent_reparse_hardlink_placeholder_and_protected_types()
    {
        _fs.AddDirectory(Temp);
        var old = _time.Now.UtcDateTime.AddDays(-5);
        _fs.AddFile(Temp + @"\old.tmp", 100, old);
        _fs.AddFile(Temp + @"\sub\old2.log", 200, old);
        _fs.AddFile(Temp + @"\fresh.tmp", 300, _time.Now.UtcDateTime.AddHours(-1));
        _fs.AddFile(Temp + @"\link.tmp", 1, old, reparse: true);
        _fs.AddFile(Temp + @"\hard.tmp", 1, old, links: 3);
        _fs.AddFile(Temp + @"\cloud.tmp", 1, old, placeholder: true);
        _fs.AddFile(Temp + @"\cache.sqlite", 1, old);
        _fs.AddDirectory(Temp + @"\junction", reparse: true);
        _fs.AddFile(Temp + @"\junction\outside.txt", 999, old);

        var rule = CleanerRuleSet.LoadEmbedded().Rules.Single(r => r.Id == "user-temp");
        var f = await Scanner().ScanRuleAsync(rule, CancellationToken.None);

        Assert.Equal(ReasonCodes.Ok, f.StatusCode);
        Assert.Equal(new[] { Temp + @"\old.tmp", Temp + @"\sub\old2.log" }, f.Items.Select(i => i.Path).OrderBy(x => x));
        Assert.Equal(300, f.TotalBytes);
        Assert.Equal(1, f.SkippedByReason["rule.recently-modified"]);
        Assert.Equal(2, f.SkippedByReason[ReasonCodes.ReparsePoint]);
        Assert.Equal(1, f.SkippedByReason[ReasonCodes.HardLink]);
        Assert.Equal(1, f.SkippedByReason[ReasonCodes.CloudPlaceholder]);
        Assert.Equal(1, f.SkippedByReason[ReasonCodes.ProtectedExtension]);
        Assert.DoesNotContain(f.Items, i => i.Path.Contains("junction", StringComparison.Ordinal));
        Assert.Empty(_fs.Mutations);
    }

    [Fact]
    public async Task Temp_root_that_is_a_junction_disables_the_rule()
    {
        _fs.AddDirectory(Temp, reparse: true);
        var rule = CleanerRuleSet.LoadEmbedded().Rules.Single(r => r.Id == "user-temp");
        var f = await Scanner().ScanRuleAsync(rule, CancellationToken.None);
        Assert.Equal(ReasonCodes.ReparsePoint, f.StatusCode);
        Assert.False(f.IsActionable);
    }

    [Fact]
    public async Task Pattern_rules_only_take_matching_files()
    {
        var dumps = @"C:\Users\mario\AppData\Local\CrashDumps";
        _fs.AddFile(dumps + @"\app.exe.1234.dmp", 10);
        _fs.AddFile(dumps + @"\readme.txt", 10);
        var rule = CleanerRuleSet.LoadEmbedded().Rules.Single(r => r.Id == "crash-dumps");
        var f = await Scanner().ScanRuleAsync(rule, CancellationToken.None);
        Assert.Single(f.Items);
        Assert.EndsWith(".dmp", f.Items[0].Path, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plan_contains_only_actionable_items_with_rule_risk()
    {
        _fs.AddFile(Temp + @"\a.tmp", 10, _time.Now.UtcDateTime.AddDays(-3));
        var set = CleanerRuleSet.LoadEmbedded();
        var findings = await Scanner().ScanAsync(set, null, CancellationToken.None);
        var plan = CleanerScanner.CreatePlan(findings, _time.Now);
        var a = Assert.Single(plan.Actions);
        Assert.Equal(RiskLevel.Low, a.Risk);
        Assert.NotNull(a.Identity);
        Assert.Equal(Temp, Assert.Single(plan.Scope.AllowedRoots));
    }

    [Fact]
    public async Task Scan_honours_cancellation()
    {
        for (var i = 0; i < 50; i++)
        {
            _fs.AddFile(Temp + $@"\f{i}.tmp", 1);
        }

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var rule = CleanerRuleSet.LoadEmbedded().Rules.Single(r => r.Id == "user-temp");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Scanner().ScanRuleAsync(rule, cts.Token));
    }
}
