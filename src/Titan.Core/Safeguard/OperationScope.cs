namespace VoltMachyne.Titan.Core.Safeguard;

/// <summary>
/// The narrow allowlist of folders a single operation may act inside. An action target must lie strictly
/// beneath one of <see cref="AllowedRoots"/> (the root folder itself is never acted on).
/// </summary>
public sealed class OperationScope
{
    public OperationScope(string name, IEnumerable<string> allowedRoots)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(allowedRoots);
        Name = name;
        var roots = new List<string>();
        foreach (var r in allowedRoots)
        {
            var c = WindowsPath.Canonicalize(r);
            if (!c.Allowed || c.CanonicalPath is null)
            {
                throw new ArgumentException($"Scope root is not a valid canonical path ({c.ReasonCode}).", nameof(allowedRoots));
            }

            if (WindowsPath.IsDriveRoot(c.CanonicalPath))
            {
                throw new ArgumentException("A drive root can never be an operation scope.", nameof(allowedRoots));
            }

            roots.Add(c.CanonicalPath);
        }

        if (roots.Count == 0)
        {
            throw new ArgumentException("A scope needs at least one root.", nameof(allowedRoots));
        }

        AllowedRoots = roots;
    }

    /// <summary>
    /// The scope for actions on files found under <paramref name="analysedRoot"/>. A whole drive («D:\») is never a scope:
    /// then each file's own folder is, and a file lying directly on the drive root is reachable by nothing (refused).
    /// </summary>
    public static OperationScope ForTargets(string name, string? analysedRoot, IEnumerable<string> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var root = WindowsPath.Canonicalize(analysedRoot);
        if (root.Allowed && root.CanonicalPath is { } r && !WindowsPath.IsDriveRoot(r))
        {
            return new OperationScope(name, [r]);
        }

        var parents = targets.Select(t => WindowsPath.Canonicalize(t)).Where(c => c.Allowed && c.CanonicalPath is not null)
            .Select(c => WindowsPath.GetParent(c.CanonicalPath!)).Where(p => p is not null && !WindowsPath.IsDriveRoot(p))
            .Select(p => p!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var drive = root.CanonicalPath is { Length: >= 3 } d ? d[..3] : "C:\\";
        return new OperationScope(name, parents.Count > 0 ? parents : [drive + NoTargetFolder]);
    }

    /// <summary>A folder name that holds nothing: a scope made of it lets no action through.</summary>
    public const string NoTargetFolder = ".titan-nothing-reachable";

    public string Name { get; }

    public IReadOnlyList<string> AllowedRoots { get; }

    public bool ContainsStrictly(string canonicalPath) =>
        AllowedRoots.Any(r => WindowsPath.IsSameOrUnder(canonicalPath, r) && !canonicalPath.Equals(r, StringComparison.OrdinalIgnoreCase));
}
