using VoltMachyne.Titan.Core.Duplicates;
using VoltMachyne.Titan.Core.Safeguard;
using Xunit;

namespace VoltMachyne.Titan.Core.Tests;

public sealed class KeepRulesTests
{
    private static DuplicateFile F(string p, int day) => new(p, 10, new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc), new FileIdentity("v", p, 10, 0));

    private static readonly DuplicateGroup G = new("h", 10, [F(@"C:\U\Foto\2024\viaggio\a.jpg", 5), F(@"C:\U\Desktop\a.jpg", 9), F(@"C:\U\Foto\a.jpg", 1)], false);

    [Theory]
    [InlineData(KeepRule.Newest, @"C:\U\Desktop\a.jpg")]
    [InlineData(KeepRule.Oldest, @"C:\U\Foto\a.jpg")]
    [InlineData(KeepRule.ShortestPath, @"C:\U\Foto\a.jpg")]
    public void Each_rule_keeps_exactly_one_existing_copy(KeepRule rule, string expected)
    {
        var keep = KeepRules.Pick(G, rule);
        Assert.Equal(expected, keep);
        Assert.Contains(G.Files, f => f.Path == keep);
    }

    [Fact]
    public void In_folder_keeps_the_reference_copy_or_nothing()
    {
        Assert.Equal(@"C:\U\Foto\2024\viaggio\a.jpg", KeepRules.Pick(G, KeepRule.InFolder, @"C:\U\Foto\2024"));
        Assert.Null(KeepRules.Pick(G, KeepRule.InFolder, @"C:\U\Musica"));
        Assert.Null(KeepRules.Pick(G, KeepRule.InFolder, @"C:\U\Fot")); // a prefix is not a folder
        Assert.Null(KeepRules.Pick(G, KeepRule.InFolder, null));
    }

    [Fact]
    public void Ties_do_not_depend_on_the_scan_order()
    {
        var a = new DuplicateGroup("h", 1, [F(@"C:\B\x", 1), F(@"C:\A\x", 1)], false);
        var b = new DuplicateGroup("h", 1, [F(@"C:\A\x", 1), F(@"C:\B\x", 1)], false);
        foreach (var r in new[] { KeepRule.Newest, KeepRule.Oldest, KeepRule.ShortestPath })
        {
            Assert.Equal(KeepRules.Pick(a, r), KeepRules.Pick(b, r));
        }
    }
}
