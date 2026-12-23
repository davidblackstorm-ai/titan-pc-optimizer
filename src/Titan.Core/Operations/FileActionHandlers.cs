using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.Operations;

/// <summary>Shared re-validation for every file action: policy, reparse points, hard links, placeholders, identity.</summary>
internal static class FileTargetValidator
{
    public static (FileEntry? Entry, string Code) Validate(ProtectionPolicy policy, ISecureFileSystem fs, PlannedAction action, OperationScope scope, Func<string, OperationScope, PathCheckResult>? pathCheck = null)
    {
        var check = pathCheck is null ? policy.CheckTarget(action.Target, scope) : pathCheck(action.Target, scope);
        if (!check.Allowed)
        {
            return (null, check.ReasonCode);
        }

        if (action.Identity is null)
        {
            return (null, ReasonCodes.IdentityChanged);
        }

        if (fs.HasReparsePointInPath(check.CanonicalPath!))
        {
            return (null, ReasonCodes.ReparsePoint);
        }

        var e = fs.Probe(check.CanonicalPath!);
        if (e is null)
        {
            return (null, ReasonCodes.NotFound);
        }

        if (e.IsReparsePoint)
        {
            return (null, ReasonCodes.ReparsePoint);
        }

        if (e.IsDirectory)
        {
            return (null, ReasonCodes.ProtectedLocation);
        }

        if (e.IsCloudPlaceholder)
        {
            return (null, ReasonCodes.CloudPlaceholder);
        }

        if (e.LinkCount > 1)
        {
            return (null, ReasonCodes.HardLink);
        }

        if (e.Identity is null || !e.Identity.Value.SameObjectAndContent(action.Identity.Value))
        {
            return (null, ReasonCodes.IdentityChanged);
        }

        return (e, ReasonCodes.Ok);
    }
}

public sealed class QuarantineFileHandler : IActionHandler
{
    private readonly ProtectionPolicy _policy;
    private readonly ISecureFileSystem _fs;
    private readonly QuarantineStore _store;
    private readonly TimeProvider _time;

    private readonly Func<string, OperationScope, PathCheckResult>? _pathCheck;
    private readonly string? _source;

    public QuarantineFileHandler(ProtectionPolicy policy, ISecureFileSystem fs, QuarantineStore store, TimeProvider? time = null)
    {
        _policy = policy;
        _fs = fs;
        _store = store;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Same move-into-quarantine logic with another path rule (audio plugins) and a fixed source tag.</summary>
    internal QuarantineFileHandler(ProtectionPolicy policy, ISecureFileSystem fs, QuarantineStore store, Func<string, OperationScope, PathCheckResult> pathCheck, string source, TimeProvider? time = null)
        : this(policy, fs, store, time)
    {
        _pathCheck = pathCheck;
        _source = source;
    }

    /// <summary>Below this much free space the quarantine refuses to move anything.</summary>
    public const long MinFreeBytes = 1024 * 1024;

    public ActionKind Kind => ActionKind.QuarantineFile;

    public ActionOutcome Execute(PlannedAction action, OperationPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(plan);
        var (entry, code) = FileTargetValidator.Validate(_policy, _fs, action, plan.Scope, _pathCheck);
        if (entry is null)
        {
            return ActionOutcome.Skip(action.Id, code);
        }

        var srcVol = _fs.GetVolumeId(entry.Path);
        var dstVol = _fs.GetVolumeId(_store.Root);
        if (srcVol is null || dstVol is null || !string.Equals(srcVol, dstVol, StringComparison.OrdinalIgnoreCase))
        {
            return ActionOutcome.Skip(action.Id, ReasonCodes.DifferentVolume);
        }

        var itemId = Guid.NewGuid().ToString("N");
        var dirRes = WindowsPath.Combine(_store.Root, itemId);
        var dstRes = dirRes.Allowed ? WindowsPath.Combine(dirRes.CanonicalPath!, "data.bin") : dirRes;
        if (!dstRes.Allowed)
        {
            return ActionOutcome.Fail(action.Id, dstRes.ReasonCode);
        }

        // Never move on a completely full disk: the quarantine record could not be written.
        var free = _fs.GetFreeBytes(_store.Root);
        if (free is not null && free.Value < MinFreeBytes)
        {
            return ActionOutcome.Skip(action.Id, ReasonCodes.DiskFull, "free " + free.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        // The record is written BEFORE the move (atomic index write). If it cannot be written, nothing is moved.
        var scopeRoot = plan.Scope.AllowedRoots.First(r => WindowsPath.IsSameOrUnder(entry.Path, r));
        var item = new QuarantineItem(itemId, entry.Path, dstRes.CanonicalPath!, scopeRoot, entry.Size, action.Identity!.Value, _time.GetUtcNow(), plan.Id, _source ?? action.Param("source"));
        if (!_store.TryAdd(item, out var addError))
        {
            _store.EndMove(itemId);
            return ActionOutcome.Skip(action.Id, ReasonCodes.DiskFull, addError);
        }

        try
        {
            var mk = _fs.EnsureDirectory(dirRes.CanonicalPath!, _store.Scope);
            if (!mk.Success)
            {
                _store.TryRemove(itemId);
                return ActionOutcome.Fail(action.Id, mk.ReasonCode, mk.Detail);
            }

            var mv = _fs.MoveVerified(entry.Path, action.Identity.Value, dstRes.CanonicalPath!, plan.Scope, _store.Scope);
            if (!mv.Success && _fs.Probe(entry.Path) is null && _fs.Probe(dstRes.CanonicalPath!) is not null)
            {
                // The file did move, only the check after it failed: its record stays, so it is listed and restorable,
                // and a transactional plan puts it back like any other moved file.
                return new ActionOutcome(action.Id, ActionStatus.Failed, OperationExecutor.VerifyFailed, itemId, mv.ReasonCode + " " + mv.Detail);
            }

            if (!mv.Success)
            {
                // Roll back the record. If even that fails (disk full), Reconcile drops it: its stored file does not exist.
                _fs.DeleteEmptyDirectory(dirRes.CanonicalPath!, _store.Scope);
                _store.TryRemove(itemId);
                return mv.ReasonCode is ReasonCodes.InUse or ReasonCodes.IdentityChanged or ReasonCodes.NotFound or ReasonCodes.AccessDenied
                    ? ActionOutcome.Skip(action.Id, mv.ReasonCode, mv.Detail)
                    : ActionOutcome.Fail(action.Id, mv.ReasonCode, mv.Detail);
            }

            return ActionOutcome.Ok(action.Id, itemId);
        }
        finally
        {
            _store.EndMove(itemId);
        }
    }

    public bool Verify(PlannedAction action, ActionOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(outcome);
        var item = outcome.RestoreToken is null ? null : _store.Find(outcome.RestoreToken);
        return item is not null && _fs.Probe(action.Target) is null && _fs.Probe(item.StoredPath)?.Size == item.Size;
    }

    public ActionOutcome? Rollback(PlannedAction action, ActionOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(outcome);
        var item = outcome.RestoreToken is null ? null : _store.Find(outcome.RestoreToken);
        if (item is null)
        {
            return null;
        }

        return QuarantineRestoreHandler.RestoreItem(_policy, _fs, _store, item, action.Id);
    }
}

public sealed class QuarantineRestoreHandler : IActionHandler
{
    private readonly ProtectionPolicy _policy;
    private readonly ISecureFileSystem _fs;
    private readonly QuarantineStore _store;
    private readonly Func<IReadOnlyList<string>> _runningDaws;

    /// <param name="runningDaws">Music programs open now: no audio plugin is put back into a plugin folder while one runs.</param>
    public QuarantineRestoreHandler(ProtectionPolicy policy, ISecureFileSystem fs, QuarantineStore store, Func<IReadOnlyList<string>>? runningDaws = null)
    {
        _policy = policy;
        _fs = fs;
        _store = store;
        _runningDaws = runningDaws ?? (() => []);
    }

    public ActionKind Kind => ActionKind.RestoreQuarantineItem;

    public ActionOutcome Execute(PlannedAction action, OperationPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(plan);
        var item = _store.Find(action.Param("itemId") ?? string.Empty);
        if (item is not null && IsPlugin(item) && _runningDaws().Count > 0)
        {
            // Checked here, right before the files move: history «Annulla», the cleaner and start-up recovery included.
            return ActionOutcome.Fail(action.Id, Plugins.PluginRemoval.DawRunning);
        }

        if (item?.Source == Plugins.PluginRemoval.QuarantineSource)
        {
            // Backend rule, whoever builds the plan: a removed plugin goes back whole (all-or-nothing plan holding every file
            // of its removal) and under its own name. Never «keep both», never half a bundle.
            if (!plan.Transactional || !string.IsNullOrEmpty(action.Param("restoreAs")) || !HoldsWholeGroup(plan, item))
            {
                return ActionOutcome.Fail(action.Id, RestoreWhole);
            }
        }

        var r = item is null ? ActionOutcome.Skip(action.Id, ReasonCodes.NotFound) : RestoreItem(_policy, _fs, _store, item, action.Id, action.Param("restoreAs"));
        if (r.Status == ActionStatus.Succeeded && item is not null && plan.Transactional)
        {
            // Kept only while this plan runs (dropped in PlanFinished): plans running at the same time never touch each other's.
            _restored[plan.Id + "|" + action.Id] = item;
        }

        // All-or-nothing restores (a plugin bundle, start-up recovery): a file that cannot go back stops the whole plan.
        return plan.Transactional && r.Status == ActionStatus.Skipped ? ActionOutcome.Fail(action.Id, r.ReasonCode, r.Detail) : r;
    }

    public const string RestoreWhole = "plugins.restore-whole";

    private bool HoldsWholeGroup(OperationPlan plan, QuarantineItem item)
    {
        var group = item.OperationId ?? item.Id;
        var inPlan = plan.Actions.Select(a => a.Param("itemId")).Where(id => id is not null).ToHashSet(StringComparer.Ordinal);
        return _store.Items.Where(i => i.Source == Plugins.PluginRemoval.QuarantineSource && (i.OperationId ?? i.Id) == group).All(i => inPlan.Contains(i.Id));
    }

    private static bool IsPlugin(QuarantineItem item) =>
        item.Source == Plugins.PluginRemoval.QuarantineSource || ProtectionPolicy.IsPluginPath(item.OriginalPath);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, QuarantineItem> _restored = new(StringComparer.Ordinal);

    public void PlanFinished(OperationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        foreach (var k in _restored.Keys.Where(k => k.StartsWith(plan.Id + "|", StringComparison.Ordinal)).ToList())
        {
            _restored.TryRemove(k, out _);
        }
    }

    /// <summary>Restores kept in memory for a possible rollback (only of plans still running).</summary>
    internal int PendingRollbacks => _restored.Count;

    /// <summary>
    /// Undoes one restore of a transactional plan: the file goes back into its quarantine folder with its record. Never for a
    /// plugin while a music program is open (the restored file then simply stays where it belongs).
    /// </summary>
    public ActionOutcome? Rollback(PlannedAction action, ActionOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(outcome);
        var key = _restored.Keys.FirstOrDefault(k => k.EndsWith("|" + action.Id, StringComparison.Ordinal) && _restored.TryGetValue(k, out var v) && v.Id == outcome.RestoreToken);
        // (several plans may hold the same action id: the item id in the outcome tells which entry is this one)
        if (key is null || !_restored.TryRemove(key, out var item) || (IsPlugin(item) && _runningDaws().Count > 0))
        {
            return null;
        }

        var placed = _fs.Probe(item.OriginalPath);
        if (placed?.Identity is null || placed.Size != item.Size)
        {
            return null;
        }

        var dir = WindowsPath.GetParent(item.StoredPath)!;
        if (!_fs.EnsureDirectory(dir, _store.Scope).Success || !_store.TryAdd(item, out _))
        {
            return null;
        }

        try
        {
            var mv = _fs.MoveVerified(item.OriginalPath, placed.Identity.Value, item.StoredPath, new OperationScope("restore", [item.ScopeRoot]), _store.Scope);
            if (!mv.Success && !(_fs.Probe(item.OriginalPath) is null && _fs.Probe(item.StoredPath) is not null))
            {
                _store.TryRemove(item.Id);
                return null;
            }

            return ActionOutcome.Ok(action.Id, item.Id);
        }
        finally
        {
            _store.EndMove(item.Id);
        }
    }

    public bool Verify(PlannedAction action, ActionOutcome outcome) =>
        outcome is not null && action is not null && _fs.Probe(action.Target) is not null;

    /// <param name="restoreAs">
    /// «Tieni entrambi»: another name in the SAME folder as the original (e.g. «foto (ripristinato).jpg»), used when a file with
    /// the original name exists again. Never overwrites: if that name exists too, the item is skipped.
    /// </param>
    internal static ActionOutcome RestoreItem(ProtectionPolicy policy, ISecureFileSystem fs, QuarantineStore store, QuarantineItem item, string actionId, string? restoreAs = null)
    {
        var scope = new OperationScope("restore", [item.ScopeRoot]);
        var destination = item.OriginalPath;
        if (!string.IsNullOrEmpty(restoreAs))
        {
            var c = WindowsPath.Canonicalize(restoreAs);
            if (!c.Allowed || c.CanonicalPath is null
                || !string.Equals(WindowsPath.GetParent(c.CanonicalPath), WindowsPath.GetParent(item.OriginalPath), StringComparison.OrdinalIgnoreCase))
            {
                return ActionOutcome.Skip(actionId, ReasonCodes.Traversal);
            }

            destination = c.CanonicalPath;
        }

        // Ordinary files go back where they were even if the folder name now looks like a plugin or audio folder (they were
        // quarantined from there before that rule existed); the music-program check above still applies to those paths.
        var check = item.Source == Plugins.PluginRemoval.QuarantineSource
            ? policy.CheckPluginTarget(destination, scope, restoring: true)
            : policy.CheckTarget(destination, scope, restoring: true);
        if (!check.Allowed)
        {
            return ActionOutcome.Skip(actionId, check.ReasonCode);
        }

        destination = check.CanonicalPath ?? destination; // the checked form, never the raw text of the index

        if (fs.Probe(destination) is not null)
        {
            return ActionOutcome.Skip(actionId, ReasonCodes.DestinationExists);
        }

        var parent = WindowsPath.GetParent(destination)!;
        if (!parent.Equals(item.ScopeRoot, StringComparison.OrdinalIgnoreCase))
        {
            var mk = fs.EnsureDirectory(parent, scope);
            if (!mk.Success)
            {
                return ActionOutcome.Fail(actionId, mk.ReasonCode, mk.Detail);
            }
        }

        var stored = fs.Probe(item.StoredPath);
        if (stored?.Identity is null)
        {
            return ActionOutcome.Fail(actionId, ReasonCodes.NotFound);
        }

        var mv = fs.MoveVerified(item.StoredPath, stored.Identity.Value, destination, store.Scope, scope);
        if (!mv.Success && fs.Probe(item.StoredPath) is null && fs.Probe(destination) is { } back && back.Size == item.Size)
        {
            mv = FsResult.Ok; // it is back in its place, only the final check failed: no stale record is left behind
        }

        if (!mv.Success)
        {
            return ActionOutcome.Fail(actionId, mv.ReasonCode, mv.Detail);
        }

        fs.DeleteEmptyDirectory(WindowsPath.GetParent(item.StoredPath)!, store.Scope);
        store.TryRemove(item.Id); // a stale record (disk full) is dropped by Reconcile: its stored file is gone
        return ActionOutcome.Ok(actionId, item.Id);
    }
}

public sealed class QuarantinePurgeHandler : IActionHandler
{
    public const string PurgeWhole = "plugins.purge-whole";

    private readonly ISecureFileSystem _fs;
    private readonly QuarantineStore _store;

    public QuarantinePurgeHandler(ISecureFileSystem fs, QuarantineStore store)
    {
        _fs = fs;
        _store = store;
    }

    public ActionKind Kind => ActionKind.PurgeQuarantineItem;

    public ActionOutcome Execute(PlannedAction action, OperationPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        var item = _store.Find(action.Param("itemId") ?? string.Empty);
        if (item is null)
        {
            return ActionOutcome.Skip(action.Id, ReasonCodes.NotFound);
        }

        // A removed plugin goes away for good only whole: never half a bundle that a later restore would put back.
        if (item.Source == Plugins.PluginRemoval.QuarantineSource)
        {
            var group = item.OperationId ?? item.Id;
            var inPlan = plan.Actions.Select(a => a.Param("itemId")).Where(id => id is not null).ToHashSet(StringComparer.Ordinal);
            var members = _store.Items.Where(i => i.Source == item.Source && (i.OperationId ?? i.Id) == group).ToList();
            if (!members.All(i => inPlan.Contains(i.Id)))
            {
                return ActionOutcome.Skip(action.Id, PurgeWhole);
            }

            // A copy of the plugin that is there but cannot be opened would stay behind alone: then none goes.
            if (members.Any(i => _fs.Probe(i.StoredPath) is { Identity: null }))
            {
                return ActionOutcome.Skip(action.Id, ReasonCodes.AccessDenied);
            }
        }

        if (!WindowsPath.IsSameOrUnder(item.StoredPath, _store.Root) || !action.Target.Equals(item.StoredPath, StringComparison.OrdinalIgnoreCase))
        {
            return ActionOutcome.Skip(action.Id, ReasonCodes.OutsideAllowedScope);
        }

        var e = _fs.Probe(item.StoredPath);
        if (e is null)
        {
            _store.Remove(item.Id); // really gone: the record goes too
            return ActionOutcome.Skip(action.Id, ReasonCodes.NotFound);
        }

        if (e.Identity is null)
        {
            // There but cannot be opened (permissions, antivirus): the record stays, so the copy stays visible and
            // can be restored or deleted later.
            return ActionOutcome.Skip(action.Id, ReasonCodes.AccessDenied);
        }

        if (action.Identity is null || !e.Identity.Value.SameObjectAndContent(action.Identity.Value))
        {
            return ActionOutcome.Skip(action.Id, ReasonCodes.IdentityChanged);
        }

        var del = _fs.DeleteVerified(item.StoredPath, e.Identity.Value, _store.Scope);
        if (!del.Success)
        {
            return ActionOutcome.Fail(action.Id, del.ReasonCode, del.Detail);
        }

        _fs.DeleteEmptyDirectory(WindowsPath.GetParent(item.StoredPath)!, _store.Scope);
        _store.TryRemove(item.Id); // the file is deleted: a list that cannot be written now is fixed at the next check
        return ActionOutcome.Ok(action.Id);
    }

    public bool Verify(PlannedAction action, ActionOutcome outcome) => action is not null && _fs.Probe(action.Target) is null;
}

public sealed class RecycleFileHandler : IActionHandler
{
    private readonly ProtectionPolicy _policy;
    private readonly ISecureFileSystem _fs;

    public RecycleFileHandler(ProtectionPolicy policy, ISecureFileSystem fs)
    {
        _policy = policy;
        _fs = fs;
    }

    public ActionKind Kind => ActionKind.RecycleFile;

    public ActionOutcome Execute(PlannedAction action, OperationPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(plan);
        var (entry, code) = FileTargetValidator.Validate(_policy, _fs, action, plan.Scope);
        if (entry is null)
        {
            return ActionOutcome.Skip(action.Id, code);
        }

        // Duplicates: the kept copy must still exist with the same content size, otherwise nothing is removed.
        var keep = action.Param("keepPath");
        if (keep is not null)
        {
            var k = _fs.Probe(keep);
            if (k is null || k.Size != entry.Size || k.IsReparsePoint || k.IsCloudPlaceholder)
            {
                return ActionOutcome.Skip(action.Id, "duplicates.kept-copy-missing");
            }

            // Content, not only size: both copies are hashed again now and must still be identical.
            var keptHash = Sha256(keep, cancellationToken);
            var dupHash = Sha256(entry.Path, cancellationToken);
            if (keptHash is null || dupHash is null || !string.Equals(keptHash, dupHash, StringComparison.Ordinal))
            {
                return ActionOutcome.Skip(action.Id, "duplicates.kept-copy-changed");
            }
        }

        var r = _fs.RecycleVerified(entry.Path, action.Identity!.Value, plan.Scope);
        return r.Success ? ActionOutcome.Ok(action.Id) : ActionOutcome.Skip(action.Id, r.ReasonCode, r.Detail);
    }

    public bool Verify(PlannedAction action, ActionOutcome outcome) => action is not null && _fs.Probe(action.Target) is null;

    private string? Sha256(string path, CancellationToken ct)
    {
        try
        {
            using var s = _fs.OpenReadNoFollow(path);
            using var inc = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            var buf = new byte[64 * 1024];
            int n;
            while ((n = s.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                inc.AppendData(buf, 0, n);
            }

            return Convert.ToHexString(inc.GetHashAndReset());
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Renames a file inside its folder. Used by batch rename (transactional plans roll back on failure).</summary>
public sealed class RenameFileHandler : IActionHandler
{
    private readonly ProtectionPolicy _policy;
    private readonly ISecureFileSystem _fs;

    public RenameFileHandler(ProtectionPolicy policy, ISecureFileSystem fs)
    {
        _policy = policy;
        _fs = fs;
    }

    public ActionKind Kind => ActionKind.RenameFile;

    public ActionOutcome Execute(PlannedAction action, OperationPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(plan);
        var newPath = action.Param("newPath");
        var dst = _policy.CheckTarget(newPath, plan.Scope);
        if (!dst.Allowed)
        {
            return ActionOutcome.Fail(action.Id, dst.ReasonCode);
        }

        if (!string.Equals(WindowsPath.GetParent(dst.CanonicalPath!), WindowsPath.GetParent(action.Target), StringComparison.OrdinalIgnoreCase))
        {
            return ActionOutcome.Fail(action.Id, ReasonCodes.Traversal);
        }

        var (entry, code) = FileTargetValidator.Validate(_policy, _fs, action, plan.Scope);
        if (entry is null)
        {
            return ActionOutcome.Fail(action.Id, code);
        }

        // «IMG_1.jpg» → «img_1.jpg»: Windows sees the same name, so the "destination" is the file itself. One verified
        // rename of the same file (as Explorer does): nothing in between, nothing left over if it fails.
        if (!CaseOnly(entry.Path, dst.CanonicalPath!) && _fs.Probe(dst.CanonicalPath!) is not null)
        {
            return ActionOutcome.Fail(action.Id, ReasonCodes.DestinationExists);
        }

        var mv = _fs.MoveVerified(entry.Path, action.Identity!.Value, dst.CanonicalPath!, plan.Scope, plan.Scope);
        return mv.Success ? ActionOutcome.Ok(action.Id, dst.CanonicalPath) : ActionOutcome.Fail(action.Id, mv.ReasonCode, mv.Detail);
    }

    private static bool CaseOnly(string a, string b) =>
        a.Equals(b, StringComparison.OrdinalIgnoreCase) && !a.Equals(b, StringComparison.Ordinal);

    public bool Verify(PlannedAction action, ActionOutcome outcome)
    {
        if (action is null || outcome?.RestoreToken is null || _fs.Probe(outcome.RestoreToken) is not { } now)
        {
            return false;
        }

        return CaseOnly(action.Target, outcome.RestoreToken)
            ? action.Identity is { } id && now.Identity == id
            : _fs.Probe(action.Target) is null;
    }

    public ActionOutcome? Rollback(PlannedAction action, ActionOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(outcome);
        if (outcome.RestoreToken is null)
        {
            return null;
        }

        var e = _fs.Probe(outcome.RestoreToken);
        var caseOnly = CaseOnly(action.Target, outcome.RestoreToken);
        if (e?.Identity is null || (!caseOnly && _fs.Probe(action.Target) is not null))
        {
            return null;
        }

        var scope = new OperationScope("rename-rollback", [WindowsPath.GetParent(action.Target)!]);
        var mv = _fs.MoveVerified(outcome.RestoreToken, e.Identity.Value, action.Target, scope, scope);
        return mv.Success ? ActionOutcome.Ok(action.Id) : null;
    }
}
