using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.Cleaning;

public enum CleanerRuleKind
{
    /// <summary>Files inside verified folders, moved to quarantine.</summary>
    Files,

    /// <summary>Recycle Bin: emptied only through the official shell API, never preselected.</summary>
    RecycleBin,

    /// <summary>Shown for information only; the app never touches it (e.g. browser data).</summary>
    Informational,

    /// <summary>Opens an official Windows tool where the user decides (e.g. Disk Cleanup).</summary>
    LaunchTool,
}

public sealed record LocalizedText(string It, string En)
{
    public string Get(string lang) => lang.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? En : It;
}

public sealed record CleanerRule
{
    public required string Id { get; init; }

    public int Version { get; init; } = 1;

    public CleanerRuleKind Kind { get; init; }

    public string Category { get; init; } = "temp";

    public RiskLevel Risk { get; init; } = RiskLevel.Low;

    public bool DefaultSelected { get; init; }

    public IReadOnlyList<string> Roots { get; init; } = [];

    public IReadOnlyList<string>? FileNamePatterns { get; init; }

    public bool Recursive { get; init; } = true;

    /// <summary>Recently modified files are skipped as a safety margin (they may be in use). Never a deletion criterion.</summary>
    public int MinAgeHours { get; init; } = 24;

    public required LocalizedText Name { get; init; }

    public required LocalizedText Description { get; init; }

    public LocalizedText? NotActionableReason { get; init; }

    public string? Tool { get; init; }
}

public sealed record CleanerRuleSet(int SchemaVersion, string RulesVersion, IReadOnlyList<CleanerRule> Rules)
{
    public const int SupportedSchema = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public static CleanerRuleSet Parse(string json)
    {
        var set = JsonSerializer.Deserialize<CleanerRuleSet>(json, Options) ?? throw new InvalidDataException("Empty rule set.");
        if (set.SchemaVersion != SupportedSchema)
        {
            throw new InvalidDataException($"Unsupported cleaner rules schema {set.SchemaVersion}.");
        }

        // A damaged file can carry JSON nulls where the C# types say "never null": refuse it, never crash.
        if (set.Rules is null || set.RulesVersion is null || set.Rules.Any(r => r is null || r.Id is null || r.Roots is null || r.Category is null
            || r.Name?.It is null || r.Name.En is null || r.Description?.It is null || r.Description.En is null
            || (r.FileNamePatterns?.Any(x => x is null) ?? false) || r.Roots.Any(x => x is null)))
        {
            throw new InvalidDataException("Incomplete rule set.");
        }

        if (set.Rules.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count() != set.Rules.Count)
        {
            throw new InvalidDataException("Duplicate rule id.");
        }

        foreach (var r in set.Rules)
        {
            if (r.Kind == CleanerRuleKind.RecycleBin && r.DefaultSelected)
            {
                throw new InvalidDataException("The Recycle Bin must never be preselected.");
            }

            if (r.Kind == CleanerRuleKind.Files && r.Roots.Count == 0)
            {
                throw new InvalidDataException($"Rule {r.Id} has no roots.");
            }

            if (r.Kind == CleanerRuleKind.Files && r.Roots.Any(x => !x.StartsWith('%')))
            {
                throw new InvalidDataException($"Rule {r.Id}: roots must be known-folder tokens.");
            }
        }

        return set;
    }

    public static CleanerRuleSet LoadEmbedded()
    {
        using var s = typeof(CleanerRuleSet).Assembly.GetManifestResourceStream("cleaner-rules.v1.json")
            ?? throw new InvalidOperationException("Embedded cleaner rules missing.");
        using var reader = new StreamReader(s);
        return Parse(reader.ReadToEnd());
    }
}

/// <summary>Resolves rule root tokens and verifies each folder is the expected, standard location.</summary>
public static class RuleRootResolver
{
    public static (string? Path, string Code) Resolve(string token, KnownLocations loc)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(loc);
        var standardTemp = loc.LocalAppData + "\\Temp";
        string? raw;
        if (token.Equals("%TEMP%", StringComparison.OrdinalIgnoreCase))
        {
            if (!loc.UserTemp.Equals(standardTemp, StringComparison.OrdinalIgnoreCase))
            {
                return (null, "rule.temp-not-standard");
            }

            raw = loc.UserTemp;
        }
        else if (token.StartsWith("%LOCALAPPDATA%\\", StringComparison.OrdinalIgnoreCase))
        {
            raw = loc.LocalAppData + token["%LOCALAPPDATA%".Length..];
        }
        else if (token.StartsWith("%APPDATA%\\", StringComparison.OrdinalIgnoreCase))
        {
            raw = loc.RoamingAppData + token["%APPDATA%".Length..];
        }
        else if (token.StartsWith("%TITANDATA%\\", StringComparison.OrdinalIgnoreCase))
        {
            raw = loc.AppDataRoot + token["%TITANDATA%".Length..];
        }
        else
        {
            return (null, "rule.unknown-token");
        }

        var c = WindowsPath.Canonicalize(raw);
        if (!c.Allowed || c.CanonicalPath is null)
        {
            return (null, c.ReasonCode);
        }

        if (!WindowsPath.IsSameOrUnder(c.CanonicalPath, loc.CurrentUserProfile) || c.CanonicalPath.Equals(loc.CurrentUserProfile, StringComparison.OrdinalIgnoreCase))
        {
            return (null, "rule.root-outside-profile");
        }

        return (c.CanonicalPath, ReasonCodes.Ok);
    }
}
