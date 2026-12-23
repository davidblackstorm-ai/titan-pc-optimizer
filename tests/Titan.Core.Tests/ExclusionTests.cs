using VoltMachyne.Titan.Core.Exclusions;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Testing;

namespace VoltMachyne.Titan.Core.Tests;

/// <summary>«Non toccare mai più»: one list, Windows path rules, used by the policy for every scanner and action.</summary>
public class ExclusionTests
{
    private const string Temp = @"C:\Users\mario\AppData\Local\Temp";

    [Theory]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp\Keep", @"c:\users\MARIO\appdata\local\temp\keep\a.tmp", true)]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp\Keep", @"C:\Users\mario\AppData\Local\Temp\KEEP", true)]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp\Keep", @"C:\Users\mario\AppData\Local\Temp\Keeper\a.tmp", false)]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp\Keep", @"C:\Users\mario\AppData\Local\Temp\Kee", false)]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp\Keep\", @"C:\Users\mario\AppData\Local\Temp\Keep\x\y.tmp", true)]
    [InlineData(@"C:/Users/mario/AppData/Local/Temp/Keep", @"C:\Users\mario\AppData\Local\Temp\Keep\y.tmp", true)]
    public void Path_rules_are_case_insensitive_and_cover_only_the_folder_and_below(string rule, string path, bool excluded)
    {
        var s = new ExclusionService([ExclusionRule.PathRule(rule)!.Serialize()]);
        Assert.Equal(excluded, s.IsExcluded(path));
    }

    [Theory]
    [InlineData(".WAV", @"C:\x\Loop.wav", true)]
    [InlineData("wav", @"C:\x\Loop.WAV", true)]
    [InlineData(".wav", @"C:\x\Loop.wave", false)]
    [InlineData(".wav", @"C:\x\wav", false)]
    public void Extension_rules_match_the_file_type_only(string ext, string path, bool excluded)
    {
        var s = new ExclusionService([ExclusionRule.ExtensionRule(ext)!.Serialize()]);
        Assert.Equal(excluded, s.IsExcluded(path));
    }

    [Theory]
    [InlineData(@"**\node_modules", @"C:\dev\app\NODE_MODULES\left-pad\index.js", true)]
    [InlineData(@"**\node_modules", @"C:\dev\app\node_modules_old\a.js", false)]
    [InlineData(@"*.bak", @"C:\Users\mario\Documents\tesi.BAK", true)]
    [InlineData(@"C:\Users\*\Music\*.als", @"C:\Users\mario\Music\song.als", true)]
    [InlineData(@"C:\Users\*\Music\*.als", @"C:\Users\mario\Music\sub\song.als", false)]
    [InlineData(@"C:\Users\**\*.als", @"C:\Users\mario\Music\sub\song.als", true)]
    [InlineData(@"cache?", @"C:\x\cache1\f", true)]
    [InlineData(@"cache?", @"C:\x\cache12\f", false)]
    public void Glob_rules_use_star_double_star_and_question_mark(string glob, string path, bool excluded)
    {
        var s = new ExclusionService(["glob:" + glob]);
        Assert.Equal(excluded, s.IsExcluded(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("nothing")]
    [InlineData("glob:*")]
    [InlineData("glob:**\\")]
    [InlineData("ext:")]
    [InlineData("ext:.a/b")]
    [InlineData(@"path:..\..\Windows")]
    [InlineData(@"path:\\server\share")]
    [InlineData("other:C:\\x")]
    public void Malformed_or_too_broad_rules_are_ignored_never_widened(string stored)
    {
        var s = new ExclusionService([stored]);
        Assert.Empty(s.Rules);
        Assert.False(s.IsExcluded(@"C:\Users\mario\AppData\Local\Temp\a.tmp"));
    }

    [Fact]
    public void A_wildcard_rule_with_many_stars_never_throws_or_stalls_a_scan()
    {
        var s = new ExclusionService(["glob:" + string.Concat(Enumerable.Repeat("*a", 30)) + "*b"]);
        var long1 = Temp + @"" + new string('a', 200) + ".txt";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = Record.Exception(() => s.IsExcluded(long1));
        Assert.Null(r);
        Assert.False(s.IsExcluded(long1)); // checked properly, not just skipped
        Assert.True(s.IsExcluded(Temp + @"" + new string('a', 40) + "b"));
        Assert.True(sw.ElapsedMilliseconds < 2000, $"{sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Add_remove_round_trip_and_duplicates_ignored()
    {
        var s = new ExclusionService();
        var changes = 0;
        s.Changed += (_, _) => changes++;
        var r = ExclusionRule.PathRule(Temp + @"\Keep")!;
        Assert.True(s.Add(r));
        Assert.False(s.Add(ExclusionRule.PathRule((Temp + @"\KEEP").ToLowerInvariant())!));
        Assert.Equal(1, changes);
        var copy = new ExclusionService(s.Serialize());
        Assert.Single(copy.Rules);
        Assert.True(copy.IsExcluded(Temp + @"\Keep\a.tmp"));
        Assert.True(s.Remove(r));
        Assert.False(s.IsExcluded(Temp + @"\Keep\a.tmp"));
    }

    [Fact]
    public void The_policy_refuses_excluded_paths_for_scanners_and_for_actions()
    {
        var ex = new ExclusionService(["path:" + Temp + @"\Keep", "ext:.wav"]);
        var policy = new ProtectionPolicy(TestLocations.Default(), ex);
        var scope = new OperationScope("cleaner", [Temp]);
        Assert.Equal(ReasonCodes.UserExcluded, policy.CheckTarget(Temp + @"\keep\a.tmp", scope).ReasonCode);
        Assert.Equal(ReasonCodes.UserExcluded, policy.CheckProtected(Temp + @"\Keep").ReasonCode);
        Assert.Equal(ReasonCodes.UserExcluded, policy.CheckTarget(Temp + @"\loop.WAV", scope).ReasonCode);
        Assert.True(policy.CheckTarget(Temp + @"\other.tmp", scope).Allowed);

        // Live: a rule added later applies at once (no restart, no stale copy).
        ex.Add(ExclusionRule.ExtensionRule("tmp")!);
        Assert.False(policy.CheckTarget(Temp + @"\other.tmp", scope).Allowed);
    }

    [Fact]
    public void An_exclusion_never_makes_a_protected_path_reachable()
    {
        var policy = new ProtectionPolicy(TestLocations.Default(), new ExclusionService(["path:C:\\Windows\\Temp"]));
        Assert.False(policy.CheckTarget(@"C:\Windows\System32\kernel32.dll", new OperationScope("x", [@"C:\Windows"])).Allowed);
    }
}
