using VoltMachyne.Titan.Core.Audit;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.History;

/// <summary>How an operation of the «Cronologia» can be undone (never by deleting anything).</summary>
public enum UndoKind
{
    /// <summary>Nothing to undo (a read, a restore, a refused operation) or not reversible (permanent deletion).</summary>
    None,

    /// <summary>The files of this operation that are still in TITAN's quarantine go back to their place.</summary>
    RestoreFromQuarantine,

    /// <summary>Startup entries switched off (or on) go back to the state they had.</summary>
    StartupBack,

    /// <summary>Renamed files get their old names back.</summary>
    RenameBack,

    /// <summary>Files sent to the Windows Recycle Bin: put back from the Recycle Bin itself (TITAN never reads it).</summary>
    FromRecycleBin,

    /// <summary>Studio Mode tuning (power plan, USB): put back from the snapshot saved before the change.</summary>
    StudioRevert,
}

public sealed record HistoryAction(string Kind, string Target, bool Succeeded, string? RestoreToken);

/// <summary>One operation as it was really carried out, read back from the append-only, hash-chained audit log.</summary>
public sealed record HistoryEntry(string OperationId, string Module, DateTimeOffset When, string Title, IReadOnlyList<HistoryAction> Actions, bool Undone)
{
    /// <summary>The action kind of a Studio Mode tuning entry (not an executor action: it has its own snapshot).</summary>
    public const string StudioTuningKind = "StudioTuning";

    public int SucceededCount => Actions.Count(a => a.Succeeded);

    /// <summary>
    /// False when the start of this operation is older than the part of the log that was read: its list of actions may be
    /// missing some, so an undo planned from it (names, startup entries) would put back only part of it.
    /// </summary>
    public bool Complete { get; init; } = true;

    public UndoKind Undo => Undone || SucceededCount == 0 ? UndoKind.None : Actions.Where(a => a.Succeeded).Select(a => a.Kind).FirstOrDefault() switch
    {
        nameof(ActionKind.QuarantineFile) or nameof(ActionKind.QuarantinePlugin) => UndoKind.RestoreFromQuarantine,
        nameof(ActionKind.SetStartupItemEnabled) => UndoKind.StartupBack,
        nameof(ActionKind.RenameFile) => UndoKind.RenameBack,
        nameof(ActionKind.RecycleFile) => UndoKind.FromRecycleBin,
        StudioTuningKind => UndoKind.StudioRevert,
        _ => UndoKind.None,
    };
}

/// <summary>
/// The «Cronologia»: what TITAN changed, newest first, and the plan that undoes it. Undo plans go through the same
/// executor as every change (preview, specific confirmation, identity check, log). Nothing is ever overwritten: a file
/// whose name is taken again is restored next to it as «nome (ripristinato).ext» («Tieni entrambi»).
/// </summary>
public static class HistoryService
{
    /// <summary>The marker written to the log when an operation was undone, so it is not offered twice.</summary>
    public const string UndoneEvent = "history.undone";

    public static IReadOnlyList<HistoryEntry> Build(IReadOnlyList<AuditEntry> log)
    {
        ArgumentNullException.ThrowIfNull(log);
        var undone = log.Where(e => e.Event == UndoneEvent && e.Target is not null).Select(e => e.Target!).ToHashSet(StringComparer.Ordinal);
        var list = new List<HistoryEntry>();
        foreach (var g in log.Where(e => e.OperationId is not null && (e.Event.StartsWith("action.", StringComparison.Ordinal) || e.Event == "operation.start"))
                     .GroupBy(e => e.OperationId!, StringComparer.Ordinal))
        {
            var start = g.FirstOrDefault(e => e.Event == "operation.start");
            var actions = g.Where(e => e.Event.StartsWith("action.", StringComparison.Ordinal) && e.Event != "action.rollback")
                .Select(e => new HistoryAction(e.Event["action.".Length..], e.Target ?? string.Empty, e.Outcome.StartsWith(nameof(ActionStatus.Succeeded), StringComparison.Ordinal), e.Detail))
                .ToList();
            if (actions.Count == 0)
            {
                continue;
            }

            // A rolled-back action changed nothing in the end; one whose rollback failed or never ran (TITAN closed meanwhile)
            // still holds its change and stays undoable.
            var rolledBack = g.Where(e => e.Event == "action.rollback" && e.Outcome == "ok" && e.Target is not null)
                .Select(e => e.Target!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (rolledBack.Count > 0)
            {
                actions = actions.Select(a => rolledBack.Contains(a.Target) ? a with { Succeeded = false } : a).ToList();
            }

            var title = start?.Detail is { } d ? d.Split(';')[0] : g.First().Module;
            list.Add(new HistoryEntry(g.Key, g.First().Module, (start ?? g.First()).TimestampUtc, title, actions, undone.Contains(g.Key)) { Complete = start is not null });
        }

        // Studio Mode tuning: logged as «studio.apply» (ok, studio.applied); undone by a later successful «studio.revert».
        foreach (var a in log.Where(e => e.Module == "studio" && e.Event == "studio.apply" && e.Outcome == "ok" && e.Detail == "studio.applied"))
        {
            var reverted = log.Any(r => r.Module == "studio" && r.Event == "studio.revert" && r.Outcome == "ok" && r.TimestampUtc >= a.TimestampUtc);
            list.Add(new HistoryEntry("studio:" + a.Hash, "studio", a.TimestampUtc, "studio", [new HistoryAction(HistoryEntry.StudioTuningKind, "power", true, null)], reverted));
        }

        return list.OrderByDescending(e => e.When).ToList();
    }

    /// <summary>«nome (ripristinato).ext» in the same folder; «(ripristinato 2)» and so on if that is taken too.</summary>
    public static string KeepBothName(string path, Func<string, bool> exists, string suffix = "ripristinato")
    {
        ArgumentNullException.ThrowIfNull(exists);
        // Windows paths split by hand: System.IO.Path on Linux (CI) does not treat «\\» as a separator.
        var dir = WindowsPath.GetParent(path) ?? string.Empty;
        var file = path[(path.LastIndexOf('\\') + 1)..];
        var dot = file.LastIndexOf('.');
        var name = dot > 0 ? file[..dot] : file;
        var ext = dot > 0 ? file[dot..] : string.Empty;
        for (var i = 1; i < 1000; i++)
        {
            var tail = $" ({suffix}{(i == 1 ? string.Empty : " " + i)}){ext}";
            // A file name on Windows holds at most 255 characters: a long name is shortened before the suffix.
            var stem = name.Length + tail.Length > 255 ? name[..Math.Max(1, 255 - tail.Length)].TrimEnd(' ', '.') : name;
            var candidate = $"{dir}\\{stem}{tail}";
            if (!exists(candidate))
            {
                return candidate;
            }
        }

        throw new IOException("No free name.");
    }

    /// <summary>Restore plan for the files of <paramref name="entry"/> still in the quarantine. Taken names → «Tieni entrambi».</summary>
    public static (OperationPlan Plan, int KeepBoth) PlanRestore(HistoryEntry entry, QuarantineStore store, ISecureFileSystem fs, DateTimeOffset now, string suffix = "ripristinato")
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(store);
        return PlanRestoreItems(store.Items.Where(i => i.OperationId == entry.OperationId), store, fs, now, suffix, "history", "undo:" + entry.OperationId);
    }

    /// <summary>
    /// Restore plan for any quarantined files (the quarantine page, «Cronologia»). A file whose original name is taken again
    /// goes back next to it as «nome (ripristinato).ext»: nothing is ever overwritten. Two items with the same original path
    /// get different names too.
    /// </summary>
    public static (OperationPlan Plan, int KeepBoth) PlanRestoreItems(IEnumerable<QuarantineItem> items, QuarantineStore store, ISecureFileSystem fs, DateTimeOffset now,
        string suffix = "ripristinato", string moduleId = "quarantine", string title = "restore")
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(fs);
        var list = items.ToList();
        var plugins = list.Where(IsPluginItem).ToList();
        if (plugins.Count > 0 && plugins.Count == list.Count)
        {
            // Removed plugins go back whole and under their own names, or not at all: never «keep both», never half a bundle,
            // never two versions mixed in a plugin folder. The whole group of each plugin is restored together.
            var groups = plugins.Select(GroupOf).ToHashSet(StringComparer.Ordinal);
            var whole = store.Items.Where(i => IsPluginItem(i) && groups.Contains(GroupOf(i))).ToList();
            var pluginActions = whole.Select((it, n) => new PlannedAction("u" + n, ActionKind.RestoreQuarantineItem, it.OriginalPath, null, it.Size, RiskLevel.Safe, "restore", true,
                new Dictionary<string, string> { ["itemId"] = it.Id, ["group"] = GroupOf(it) })).ToList();
            return (new OperationPlan(moduleId, title, store.Scope, pluginActions, now) { Transactional = true }, 0);
        }

        var keepBoth = 0;
        var actions = new List<PlannedAction>();
        var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in list.Where(i => !IsPluginItem(i))) // plugins mixed with other files: left out, restored on their own
        {
            var p = new Dictionary<string, string> { ["itemId"] = it.Id };
            var target = it.OriginalPath;
            if (fs.Probe(it.OriginalPath) is not null || planned.Contains(it.OriginalPath))
            {
                target = KeepBothName(it.OriginalPath, x => planned.Contains(x) || fs.Probe(x) is not null, suffix);
                p["restoreAs"] = target;
                keepBoth++;
            }

            planned.Add(target);
            actions.Add(new PlannedAction("u" + actions.Count, ActionKind.RestoreQuarantineItem, target, null, it.Size, RiskLevel.Safe, "restore", true, p));
        }

        return (new OperationPlan(moduleId, title, store.Scope, actions, now), keepBoth);
    }

    /// <summary>A quarantined audio plugin file (restored only whole, from its plugin group).</summary>
    public static bool IsPluginItem(QuarantineItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Source == Plugins.PluginRemoval.QuarantineSource;
    }

    /// <summary>How many of these items a mixed restore leaves out (plugins mixed with ordinary files).</summary>
    public static int PluginItemsLeftOut(IReadOnlyCollection<QuarantineItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var n = items.Count(IsPluginItem);
        return n == items.Count ? 0 : n;
    }

    private static string GroupOf(QuarantineItem i) => i.OperationId ?? i.Id;

    /// <summary>Puts each startup entry this operation switched back to the state it had (recorded with the change).</summary>
    public static OperationPlan PlanStartupBack(HistoryEntry entry, string profile, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var actions = entry.Actions.Where(a => a.Succeeded && a.Kind == nameof(ActionKind.SetStartupItemEnabled) && a.RestoreToken is "true" or "false")
            .Select((a, i) => new PlannedAction("u" + i, ActionKind.SetStartupItemEnabled, a.Target, null, 0, RiskLevel.Low, "history.undo", true,
                new Dictionary<string, string> { ["enabled"] = a.RestoreToken!, ["name"] = a.Target }))
            .ToList();
        return new OperationPlan("history", "undo:" + entry.OperationId, new OperationScope("startup", [profile + "\\.startup"]), actions, now);
    }

    /// <summary>Gives renamed files their old names back, in one all-or-nothing step (like the rename itself).</summary>
    public static OperationPlan PlanRenameBack(HistoryEntry entry, ISecureFileSystem fs, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(fs);
        var done = entry.Actions.Where(a => a.Succeeded && a.Kind == nameof(ActionKind.RenameFile) && a.RestoreToken is not null).ToList();
        var folder = done.Select(a => WindowsPath.GetParent(a.Target)).FirstOrDefault() ?? string.Empty;
        var actions = done.Select((a, i) => new PlannedAction("u" + i, ActionKind.RenameFile, a.RestoreToken!, fs.Probe(a.RestoreToken!)?.Identity, 0, RiskLevel.Low, "history.undo", true,
            new Dictionary<string, string> { ["newPath"] = a.Target })).ToList();
        return new OperationPlan("history", "undo:" + entry.OperationId, new OperationScope("rename", [folder]), actions, now) { Transactional = true };
    }
}
