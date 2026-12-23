namespace VoltMachyne.Titan.Core.Duplicates;

/// <summary>Which copy of a group to keep, chosen for every group at once (the user can still change each one).</summary>
public enum KeepRule
{
    Newest,
    Oldest,
    ShortestPath,

    /// <summary>Keeps the copy inside the reference folder; groups with no copy there keep their current choice.</summary>
    InFolder,
}

public static class KeepRules
{
    /// <summary>
    /// The path to keep in <paramref name="group"/> under <paramref name="rule"/>. Always one of the group's files, so at
    /// least one copy is never selected. Null with <see cref="KeepRule.InFolder"/> when no copy is in that folder.
    /// Ties are broken by path, so the result never depends on the scan order.
    /// </summary>
    public static string? Pick(DuplicateGroup group, KeepRule rule, string? folder = null)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (group.Files.Count == 0)
        {
            return null;
        }

        var byPath = group.Files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase);
        return rule switch
        {
            KeepRule.Newest => byPath.OrderByDescending(f => f.LastWriteUtc).First().Path,
            KeepRule.Oldest => byPath.OrderBy(f => f.LastWriteUtc).First().Path,
            KeepRule.ShortestPath => byPath.OrderBy(f => f.Path.Length).First().Path,
            KeepRule.InFolder => string.IsNullOrEmpty(folder) ? null
                : byPath.FirstOrDefault(f => Safeguard.WindowsPath.IsSameOrUnder(f.Path, folder))?.Path,
            _ => null,
        };
    }
}
