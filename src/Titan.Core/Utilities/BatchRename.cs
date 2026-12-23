using System.Globalization;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.Utilities;

public sealed record RenameRule(string? Find = null, string? ReplaceWith = null, string? Prefix = null, string? Suffix = null, bool Numbering = false, int Start = 1, int Digits = 3, bool KeepExtension = true);

public sealed record RenamePreviewItem(string OldPath, string NewName, string? ProblemCode)
{
    public string OldName => WindowsPath.GetFileName(OldPath);

    public bool Changes => ProblemCode is null && !string.Equals(OldName, NewName, StringComparison.Ordinal);
}

/// <summary>Batch rename with preview. Conflicts are detected before anything runs; the plan is transactional.</summary>
public static class BatchRename
{
    /// <summary>Protected files (music projects, databases, plugins…) are left out of the batch with this reason; the rest is renamed.</summary>
    public const string ProtectedFile = "rename.protected-file";

    public static IReadOnlyList<RenamePreviewItem> Preview(string folder, IReadOnlyList<string> fileNames, RenameRule rule, ISet<string>? existingOtherNames = null, Func<string, bool>? inProjectFolder = null,
        Func<string, string?>? refusal = null)
    {
        ArgumentNullException.ThrowIfNull(fileNames);
        ArgumentNullException.ThrowIfNull(rule);
        var items = new List<RenamePreviewItem>();
        var n = rule.Start;
        foreach (var name in fileNames.OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase))
        {
            var ext = rule.KeepExtension ? Path.GetExtension(name) : string.Empty;
            var stem = rule.KeepExtension ? name[..^ext.Length] : name;
            if (!string.IsNullOrEmpty(rule.Find))
            {
                stem = stem.Replace(rule.Find, rule.ReplaceWith ?? string.Empty, StringComparison.Ordinal);
            }

            stem = (rule.Prefix ?? string.Empty) + stem + (rule.Suffix ?? string.Empty);
            if (rule.Numbering)
            {
                stem += "_" + n.ToString("D" + Math.Clamp(rule.Digits, 1, 8), CultureInfo.InvariantCulture);
                n++;
            }

            var newName = stem + ext;
            string? problem = null;
            var check = WindowsPath.Combine(folder, newName);
            var oldPath = folder + "\\" + name;
            if (ProtectionPolicy.ProtectedExtensions.Contains(Path.GetExtension(name)) || ProtectionPolicy.IsInStudioProjectTree(oldPath)
                || inProjectFolder?.Invoke(oldPath) == true || refusal?.Invoke(oldPath) is not null)
            {
                items.Add(new RenamePreviewItem(oldPath, name, ProtectedFile));
                continue;
            }

            if (string.IsNullOrWhiteSpace(stem) || !check.Allowed)
            {
                problem = check.Allowed ? "rename.empty-name" : check.ReasonCode;
            }
            else if (!newName.Equals(name, StringComparison.Ordinal) && refusal?.Invoke(check.CanonicalPath!) is { } refused)
            {
                problem = refused; // the same rules the rename itself applies to the new name (user's protections, …)
            }

            items.Add(new RenamePreviewItem(folder + "\\" + name, newName, problem));
        }

        // Conflicts: duplicates among new names, or a new name equal to a file that is not part of the batch / another file's old name.
        var oldNames = new HashSet<string>(fileNames, StringComparer.OrdinalIgnoreCase);
        var dupes = items.Where(i => i.ProblemCode is null).GroupBy(i => i.NewName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
        for (var i = 0; i < items.Count; i++)
        {
            var it = items[i];
            if (it.ProblemCode is not null)
            {
                continue;
            }

            if (dupes.Contains(it))
            {
                items[i] = it with { ProblemCode = "rename.duplicate-new-name" };
            }
            else if (!it.NewName.Equals(it.OldName, StringComparison.OrdinalIgnoreCase)
                && (oldNames.Contains(it.NewName) || (existingOtherNames?.Contains(it.NewName) ?? false)))
            {
                items[i] = it with { ProblemCode = "rename.target-exists" };
            }
        }

        return items;
    }

    public static OperationPlan CreatePlan(string folder, IReadOnlyList<RenamePreviewItem> preview, ISecureFileSystem fs, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(fs);
        if (preview.Any(p => p.ProblemCode is not null and not ProtectedFile))
        {
            throw new InvalidOperationException("Resolve conflicts before renaming.");
        }

        var actions = new List<PlannedAction>();
        var i = 0;
        foreach (var p in preview.Where(p => p.Changes))
        {
            var e = fs.Probe(p.OldPath);
            actions.Add(new PlannedAction($"r{i++}", ActionKind.RenameFile, p.OldPath, e?.Identity, 0, RiskLevel.Low, "rename", true, new Dictionary<string, string> { ["newPath"] = folder + "\\" + p.NewName }));
        }

        return new OperationPlan("rename", "Batch rename", new OperationScope("rename", [folder]), actions, now) { Transactional = true };
    }
}
