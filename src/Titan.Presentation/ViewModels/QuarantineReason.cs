using VoltMachyne.Titan.Presentation.Localization;

namespace VoltMachyne.Titan.Presentation.ViewModels;

/// <summary>Why a file is in the quarantine, from the module that put it there (the cleanup rule's own name for a cleanup).</summary>
public static class QuarantineReason
{
    private static readonly Lazy<IReadOnlyDictionary<string, VoltMachyne.Titan.Core.Cleaning.LocalizedText>> RuleNames = new(() =>
        VoltMachyne.Titan.Core.Cleaning.CleanerRuleSet.LoadEmbedded().Rules.ToDictionary(r => r.Id, r => r.Name, StringComparer.Ordinal));

    public static string Text(string? source) => source switch
    {
        "plugins" => Loc.T("quarantine.why-plugin"),
        "duplicates" => Loc.T("quarantine.why-duplicate"),
        "items" or null or "" => Loc.T("quarantine.why-user"),
        _ when RuleNames.Value.TryGetValue(source, out var n) => Loc.F("quarantine.why-cleanup", n.Get(Loc.Instance.Language)),
        _ => Loc.T("quarantine.why-user"),
    };
}
