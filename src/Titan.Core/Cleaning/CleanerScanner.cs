using System.IO.Enumeration;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.Cleaning;

public sealed record CleanerItem(string Path, long Size, FileIdentity Identity, DateTime LastWriteUtc);

public sealed record CleanerFinding(CleanerRule Rule, IReadOnlyList<string> ResolvedRoots, IReadOnlyList<CleanerItem> Items, IReadOnlyDictionary<string, int> SkippedByReason, string StatusCode)
{
    public long TotalBytes => Items.Sum(i => i.Size);

    public bool IsActionable => Rule.Kind == CleanerRuleKind.Files && StatusCode == ReasonCodes.Ok && Items.Count > 0;
}

/// <summary>Discovery + dry-run for Smart Cleaner. Read-only: never modifies anything.</summary>
public sealed class CleanerScanner
{
    private readonly ISecureFileSystem _fs;
    private readonly ProtectionPolicy _policy;
    private readonly KnownLocations _loc;
    private readonly ResourceGovernor _governor;
    private readonly TimeProvider _time;

    public CleanerScanner(ISecureFileSystem fs, ProtectionPolicy policy, KnownLocations locations, ResourceGovernor governor, TimeProvider? time = null)
    {
        _fs = fs;
        _policy = policy;
        _loc = locations;
        _governor = governor;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Most files one rule collects per analysis (below the executor's limit of 20 000 actions).</summary>
    public const int MaxItemsPerRule = 10_000;

    public const string LimitReached = "scan.limit-reached";

    public async Task<IReadOnlyList<CleanerFinding>> ScanAsync(CleanerRuleSet rules, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var results = new List<CleanerFinding>();
        foreach (var rule in rules.Rules)
        {
            progress?.Report(rule.Id);
            results.Add(rule.Kind == CleanerRuleKind.Files
                ? await ScanRuleAsync(rule, cancellationToken).ConfigureAwait(false)
                : new CleanerFinding(rule, [], [], new Dictionary<string, int>(), ReasonCodes.Ok));
        }

        return results;
    }

    public async Task<CleanerFinding> ScanRuleAsync(CleanerRule rule, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var skipped = new Dictionary<string, int>(StringComparer.Ordinal);
        var items = new List<CleanerItem>();
        var roots = new List<string>();
        var minAge = TimeSpan.FromHours(Math.Max(1, rule.MinAgeHours));
        var now = _time.GetUtcNow().UtcDateTime;

        foreach (var token in rule.Roots)
        {
            var (root, code) = RuleRootResolver.Resolve(token, _loc);
            if (root is null)
            {
                return new CleanerFinding(rule, [], [], skipped, code);
            }

            var rootEntry = _fs.Probe(root);
            if (rootEntry is null)
            {
                continue; // Folder simply absent: nothing to clean.
            }

            if (!rootEntry.IsDirectory || rootEntry.IsReparsePoint || _fs.HasReparsePointInPath(root))
            {
                return new CleanerFinding(rule, [], [], skipped, ReasonCodes.ReparsePoint);
            }

            if (!_policy.CheckProtected(root).Allowed)
            {
                return new CleanerFinding(rule, [], [], skipped, ReasonCodes.ProtectedLocation);
            }

            roots.Add(root);
        }

        if (roots.Count == 0)
        {
            return new CleanerFinding(rule, [], [], skipped, ReasonCodes.Ok);
        }

        var scope = new OperationScope(rule.Id, roots);
        long index = 0;
        foreach (var root in roots)
        {
            foreach (var e in _fs.Enumerate(root, rule.Recursive, cancellationToken))
            {
                await _governor.CheckpointAsync(index++, cancellationToken).ConfigureAwait(false);
                if (e.IsDirectory && !e.IsReparsePoint)
                {
                    continue;
                }

                string? reason = null;
                if (e.IsReparsePoint)
                {
                    reason = ReasonCodes.ReparsePoint;
                }
                else if (e.IsCloudPlaceholder)
                {
                    reason = ReasonCodes.CloudPlaceholder;
                }
                else if (e.LinkCount > 1)
                {
                    reason = ReasonCodes.HardLink;
                }
                else if (e.Identity is null)
                {
                    reason = ReasonCodes.AccessDenied;
                }
                else if (now - e.LastWriteUtc < minAge)
                {
                    reason = "rule.recently-modified";
                }
                else if (rule.FileNamePatterns is { Count: > 0 } pats && !pats.Any(p => FileSystemName.MatchesSimpleExpression(p, WindowsPath.GetFileName(e.Path), ignoreCase: true)))
                {
                    reason = "rule.pattern-not-matched";
                }
                else
                {
                    var check = _policy.CheckTarget(e.Path, scope);
                    if (!check.Allowed)
                    {
                        reason = check.ReasonCode;
                    }
                }

                if (reason is null && items.Count >= MaxItemsPerRule)
                {
                    // Bounded memory: the rest is left for a later run (and the executor would refuse more anyway).
                    skipped[LimitReached] = skipped.GetValueOrDefault(LimitReached) + 1;
                    break;
                }

                if (reason is null)
                {
                    items.Add(new CleanerItem(e.Path, e.Size, e.Identity!.Value, e.LastWriteUtc));
                }
                else if (reason != "rule.pattern-not-matched")
                {
                    skipped[reason] = skipped.GetValueOrDefault(reason) + 1;
                }
            }
        }

        return new CleanerFinding(rule, roots, items, skipped, ReasonCodes.Ok);
    }

    /// <summary>Builds the dry-run plan for the selected findings. Only actionable file rules produce actions.</summary>
    public static OperationPlan CreatePlan(IEnumerable<CleanerFinding> selected, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(selected);
        var list = selected.Where(f => f.IsActionable).ToList();
        var roots = list.SelectMany(f => f.ResolvedRoots).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (roots.Count == 0)
        {
            throw new InvalidOperationException("Nothing selected that can be cleaned.");
        }

        var actions = new List<PlannedAction>();
        var n = 0;
        foreach (var f in list)
        {
            foreach (var i in f.Items)
            {
                actions.Add(new PlannedAction(
                    $"a{n++}",
                    ActionKind.QuarantineFile,
                    i.Path,
                    i.Identity,
                    i.Size,
                    f.Rule.Risk,
                    "cleaner." + f.Rule.Id,
                    Reversible: true,
                    new Dictionary<string, string> { ["source"] = f.Rule.Id }));
            }
        }

        return new OperationPlan("cleaner", "Smart Cleaner", new OperationScope("cleaner", roots), actions, now);
    }
}
