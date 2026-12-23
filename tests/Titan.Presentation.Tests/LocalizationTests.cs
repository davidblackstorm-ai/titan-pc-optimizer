using System.Reflection;
using System.Text.RegularExpressions;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Core.Utilities;
using VoltMachyne.Titan.Presentation.Localization;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace VoltMachyne.Titan.Presentation.Tests;

public sealed partial class LocalizationTests
{
    [Fact]
    public void Italian_and_English_have_exactly_the_same_keys()
    {
        var it = Loc.Keys("it").ToHashSet();
        var en = Loc.Keys("en").ToHashSet();
        Assert.Empty(it.Except(en));
        Assert.Empty(en.Except(it));
        Assert.True(it.Count > 400);
    }

    [Fact]
    public void Placeholders_match_between_languages_and_no_value_is_empty()
    {
        Loc.Instance.Language = "it";
        var itValues = Loc.Keys("it").ToDictionary(k => k, k => Loc.T(k));
        Loc.Instance.Language = "en";
        foreach (var key in Loc.Keys("en"))
        {
            var en = Loc.T(key);
            Assert.False(string.IsNullOrWhiteSpace(en), key);
            Assert.False(string.IsNullOrWhiteSpace(itValues[key]), key);
            Assert.Equal(Placeholders(itValues[key]), Placeholders(en));
        }
    }

    [Fact]
    public void Forbidden_claims_never_appear_in_texts()
    {
        foreach (var lang in Loc.Languages)
        {
            Loc.Instance.Language = lang;
            foreach (var key in Loc.Keys(lang))
            {
                var v = Loc.T(key).ToLowerInvariant();
                Assert.DoesNotContain("protezione in tempo reale", v);
                Assert.DoesNotContain("real-time protection", v);
                Assert.DoesNotContain("health score:", v);
            }
        }
    }

    [Fact]
    public void Every_reason_and_refusal_code_has_a_text()
    {
        var codes = typeof(ReasonCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Concat(typeof(RefusalCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!);
        foreach (var c in codes)
        {
            Assert.True(Loc.Has("it", "reason." + c), "reason." + c);
        }
    }

    [Fact]
    public void Every_enum_shown_in_the_ui_has_a_text()
    {
        foreach (var v in Enum.GetValues<RiskLevel>())
        {
            Assert.True(Loc.Has("it", "risk." + v.ToString().ToLowerInvariant()));
        }

        foreach (var v in Enum.GetValues<ToolKind>())
        {
            Assert.True(Loc.Has("it", "tool." + v.ToString().ToLowerInvariant()), v.ToString());
        }

        foreach (var v in Enum.GetValues<FindingSeverity>())
        {
            Assert.True(Loc.Has("it", "severity." + v.ToString().ToLowerInvariant()));
        }

        foreach (var v in Enum.GetValues<SignatureStatus>())
        {
            Assert.True(Loc.Has("it", "signature." + v.ToString().ToLowerInvariant()));
        }

        foreach (var v in Enum.GetValues<ResourceProfile>())
        {
            Assert.True(Loc.Has("it", "profile." + v.ToString().ToLowerInvariant()));
        }

        foreach (var v in Enum.GetValues<PauseReason>().Where(p => p != PauseReason.None))
        {
            Assert.True(Loc.Has("it", "pause." + v.ToString().ToLowerInvariant()));
        }
    }

    [Fact]
    public void Doctor_findings_have_title_and_explanation()
    {
        var ids = typeof(SystemDoctor).Assembly.GetTypes()
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Where(s => s.StartsWith("doctor.", StringComparison.Ordinal))
            .ToList();
        var source = SourceFiles("src/Titan.Core", "*.cs").SelectMany(f => DoctorId().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value));
        foreach (var id in ids.Concat(source).Distinct())
        {
            Assert.True(Loc.Has("it", id), id);
            Assert.True(Loc.Has("it", id + ".desc"), id + ".desc");
        }
    }

    [Fact]
    public void Every_literal_key_in_source_and_xaml_exists()
    {
        var missing = new List<string>();
        foreach (var f in SourceFiles("src/Titan.Presentation", "*.cs").Concat(SourceFiles("src/Titan.App", "*.cs")))
        {
            foreach (Match m in CodeKey().Matches(File.ReadAllText(f)))
            {
                if (!Loc.Has("it", m.Groups[1].Value))
                {
                    missing.Add(Path.GetFileName(f) + ": " + m.Groups[1].Value);
                }
            }
        }

        foreach (var f in SourceFiles("src/Titan.App", "*.xaml"))
        {
            foreach (Match m in XamlKey().Matches(File.ReadAllText(f)))
            {
                if (!Loc.Has("it", m.Groups[1].Value))
                {
                    missing.Add(Path.GetFileName(f) + ": " + m.Groups[1].Value);
                }
            }
        }

        Assert.Empty(missing);
    }

    internal static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "PcOptimizerPro.sln")))
        {
            d = d.Parent;
        }

        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static IEnumerable<string> SourceFiles(string relative, string pattern)
    {
        var dir = Path.Combine(RepoRoot(), relative);
        return Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, pattern, SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            : [];
    }

    private static string Placeholders(string s) => string.Join(",", PlaceholderRx().Matches(s).Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));

    [GeneratedRegex(@"\{(\d+)(?::[^}]*)?\}")]
    private static partial Regex PlaceholderRx();

    [GeneratedRegex(@"Loc\.[TF]\(""([^""]+)""\s*[,)]")]
    private static partial Regex CodeKey();

    [GeneratedRegex(@"\{(?:l:)?Tr\s+(?:Key=)?([a-z][a-z0-9.-]+)\}")]
    private static partial Regex XamlKey();

    [GeneratedRegex(@"""(doctor\.[a-z-]+)""")]
    private static partial Regex DoctorId();
}
