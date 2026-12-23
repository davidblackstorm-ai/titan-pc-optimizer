using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.Plugins;

/// <summary>
/// «Rimuovi plugin»: every file of the plugin (whole .vst3 bundle, or the DLL / .clap and its known companion files) is
/// MOVED into Titan's quarantine as one transactional plan: if one file cannot be moved, all files already moved go back.
/// Nothing is deleted; everything is restorable from the Quarantine list.
/// </summary>
public static class PluginRemoval
{
    public const string QuarantineSource = "plugins";
    public const string DawRunning = "plugins.daw-running";
    public const string Protected = "plugins.protected";
    public const string HasLinks = "plugins.has-links";
    public const string TooManyFiles = "plugins.too-many-files";
    public const int MaxFilesPerPlugin = 5_000;

    /// <summary>Files next to a VST2 DLL with the same name that belong to it (settings, symbols). Never anything else.</summary>
    public static readonly IReadOnlySet<string> CompanionExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".ini", ".xml", ".json", ".pdb" };

    public sealed record PlanResult(OperationPlan? Plan, IReadOnlyList<string> Files, string? RefusalCode);

    /// <summary>Builds the plan for one plugin (dry-run): lists the exact files, refuses protected plugins, links and placeholders.</summary>
    public static PlanResult CreatePlan(AudioPlugin plugin, ISecureFileSystem fs, PluginProtection protection, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(fs);
        ArgumentNullException.ThrowIfNull(protection);
        if (plugin.IsProtected || protection.ProtectedBy(plugin.Name, plugin.Vendor, plugin.Path) is not null)
        {
            return new PlanResult(null, [], Protected);
        }

        var root = plugin.RootPath;
        if (fs.HasReparsePointInPath(plugin.Path))
        {
            return new PlanResult(null, [], HasLinks);
        }

        var files = new List<FileEntry>();
        if (plugin.IsBundle)
        {
            var top = fs.Probe(plugin.Path);
            if (top is null || !top.IsDirectory || top.IsReparsePoint)
            {
                return new PlanResult(null, [], top is null ? ReasonCodes.NotFound : HasLinks);
            }

            foreach (var e in fs.Enumerate(plugin.Path, true, CancellationToken.None, withIdentity: true))
            {
                if (e.IsReparsePoint)
                {
                    return new PlanResult(null, [], HasLinks); // a link inside the bundle: never move half of something we cannot see
                }

                if (e.IsDirectory)
                {
                    continue;
                }

                if (e.IsCloudPlaceholder)
                {
                    return new PlanResult(null, [], ReasonCodes.CloudPlaceholder);
                }

                if (e.LinkCount > 1)
                {
                    return new PlanResult(null, [], ReasonCodes.HardLink);
                }

                files.Add(e);
                if (files.Count > MaxFilesPerPlugin)
                {
                    return new PlanResult(null, [], TooManyFiles);
                }
            }
        }
        else
        {
            var main = fs.Probe(plugin.Path);
            if (main is null || main.IsDirectory || main.IsReparsePoint)
            {
                return new PlanResult(null, [], main is null ? ReasonCodes.NotFound : HasLinks);
            }

            if (main.LinkCount > 1)
            {
                return new PlanResult(null, [], ReasonCodes.HardLink);
            }

            files.Add(main);
            if (plugin.Format == PluginFormat.Vst2)
            {
                var folder = WindowsPath.GetParent(plugin.Path)!;
                var stem = WindowsPath.GetFileName(plugin.Path)[..^WindowsPath.GetExtension(plugin.Path).Length];
                foreach (var e in fs.Enumerate(folder, false, CancellationToken.None, withIdentity: true))
                {
                    var name = WindowsPath.GetFileName(e.Path);
                    var ext = WindowsPath.GetExtension(e.Path);
                    if (!e.IsDirectory && !e.IsReparsePoint && e.LinkCount <= 1 && !e.IsCloudPlaceholder && CompanionExtensions.Contains(ext)
                        && name[..^ext.Length].Equals(stem, StringComparison.OrdinalIgnoreCase))
                    {
                        files.Add(e);
                    }
                }
            }
        }

        if (files.Count == 0 || files.Any(f => f.Identity is null))
        {
            return new PlanResult(null, [], ReasonCodes.NotFound);
        }

        var i = 0;
        var actions = files.Select(f => new PlannedAction(
            "p" + i++.ToString(System.Globalization.CultureInfo.InvariantCulture), ActionKind.QuarantinePlugin, f.Path, f.Identity, f.Size, RiskLevel.Medium, "plugins.remove", true,
            new Dictionary<string, string> { ["plugin"] = plugin.Path, ["name"] = plugin.Name, ["vendor"] = plugin.Vendor ?? string.Empty, ["source"] = QuarantineSource })).ToList();
        var plan = new OperationPlan("plugins", plugin.Name, new OperationScope("plugins", [root]), actions, now) { Transactional = true };
        return new PlanResult(plan, files.Select(f => f.Path).ToList(), null);
    }

    /// <summary>After a successful removal, the now empty folders of the bundle are removed (never anything with files in it).</summary>
    public static void RemoveEmptyFolders(AudioPlugin plugin, ISecureFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(fs);
        if (!plugin.IsBundle || fs.Probe(plugin.Path) is not { IsDirectory: true, IsReparsePoint: false })
        {
            return;
        }

        var scope = new OperationScope("plugins", [plugin.RootPath]);
        var dirs = fs.Enumerate(plugin.Path, true, CancellationToken.None, withIdentity: false).Where(e => e.IsDirectory && !e.IsReparsePoint)
            .Select(e => e.Path).OrderByDescending(p => p.Length).ToList();
        foreach (var d in dirs)
        {
            fs.DeleteEmptyDirectory(d, scope);
        }

        fs.DeleteEmptyDirectory(plugin.Path, scope);
    }
}

/// <summary>
/// Executes «Rimuovi plugin» actions. Rechecks everything in the backend at execution time: DAW running → refused;
/// protected (built-in ARC list or user list) → refused; plugin path rule; identity, links, placeholders. Any problem is a
/// failure, so the transactional plan puts back the files already moved.
/// </summary>
public sealed class PluginQuarantineHandler : IActionHandler
{
    private readonly QuarantineFileHandler _inner;
    private readonly Func<IReadOnlyList<string>> _runningDaws;
    private readonly Func<PluginProtection> _protection;

    public PluginQuarantineHandler(ProtectionPolicy policy, ISecureFileSystem fs, QuarantineStore store, Func<IReadOnlyList<string>> runningDaws, Func<PluginProtection> protection, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        _inner = new QuarantineFileHandler(policy, fs, store, policy.CheckPluginTarget, PluginRemoval.QuarantineSource, time);
        _runningDaws = runningDaws;
        _protection = protection;
    }

    public ActionKind Kind => ActionKind.QuarantinePlugin;

    public ActionOutcome Execute(PlannedAction action, OperationPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(plan);
        if (_runningDaws().Count > 0)
        {
            return ActionOutcome.Fail(action.Id, PluginRemoval.DawRunning);
        }

        var name = action.Param("name") ?? string.Empty;
        var vendor = action.Param("vendor");
        var pluginPath = action.Param("plugin") ?? action.Target;
        if (_protection().ProtectedBy(name, string.IsNullOrEmpty(vendor) ? null : vendor, pluginPath) is not null
            || _protection().ProtectedBy(WindowsPath.GetFileName(action.Target), null, action.Target) is not null)
        {
            return ActionOutcome.Fail(action.Id, PluginRemoval.Protected);
        }

        var r = _inner.Execute(action, plan, cancellationToken);
        return r.Status == ActionStatus.Skipped ? ActionOutcome.Fail(action.Id, r.ReasonCode, r.Detail) : r;
    }

    public bool Verify(PlannedAction action, ActionOutcome outcome) => _inner.Verify(action, outcome);

    /// <summary>
    /// No plugin file goes back into a plugin folder while a music program is open, not even to roll back: the files
    /// moved so far stay safely in the quarantine (listed, restorable from Quarantine or History once it closes).
    /// </summary>
    public ActionOutcome? Rollback(PlannedAction action, ActionOutcome outcome) =>
        _runningDaws().Count > 0 ? null : _inner.Rollback(action, outcome);
}
