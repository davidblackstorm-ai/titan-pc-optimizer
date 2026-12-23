using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.Items;

/// <summary>What the row menu («⋯» / right click) may offer for one file, and why an entry is greyed out.</summary>
public sealed record ItemCapabilities(string Path, bool CanOpen, string OpenReason, bool CanQuarantine, string QuarantineReason, bool CanExclude, string ExcludeReason)
{
    /// <summary>«Mostra nella cartella» and «Dettagli» only read: always available for a valid path.</summary>
    public bool CanReveal => true;
}

/// <summary>
/// Plans per-item actions for files found by an analysis (largest files, duplicates, search results). Read-only until the
/// executor runs a confirmed plan; every file is probed here and re-checked by the executor (identity, reparse points,
/// hard links, cloud placeholders, Safeguard X policy). Files never leave the analysed folder's scope.
/// </summary>
public static class ItemActions
{
    /// <summary>
    /// Types that are programs or scripts: «Apri» would RUN them, so TITAN never opens them (it can still show them in the folder).
    /// Same idea as the file managers that ask before running a downloaded program; here the answer is simply no.
    /// </summary>
    public static readonly IReadOnlySet<string> RunnableExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".msi", ".msp", ".msix",
        ".appx", ".appxbundle", ".scr", ".pif", ".cpl", ".hta", ".jar", ".lnk", ".url", ".reg", ".inf", ".dll", ".sys", ".application",
        ".appref-ms", ".gadget", ".msc", ".settingcontent-ms", ".library-ms", ".search-ms", ".scf", ".chm", ".iso", ".img", ".vhd", ".vhdx",
    };

    /// <summary>
    /// What «Apri» may hand to Windows: only documents, pictures, sound, video and plain text, whose program shows them. Any
    /// other type (a script language not listed above, a new installer format, an unknown extension) is not opened, because
    /// opening it could run it; it can still be shown in its folder.
    /// </summary>
    public static readonly IReadOnlySet<string> OpenableExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".log", ".md", ".csv", ".tsv", ".json", ".xml", ".ini", ".yaml", ".yml", ".nfo",
        ".pdf", ".rtf", ".doc", ".docx", ".odt", ".xls", ".xlsx", ".ods", ".ppt", ".pptx", ".odp", ".epub",
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".heif", ".ico", ".avif", ".raw", ".cr2", ".nef", ".dng",
        ".mp3", ".wav", ".flac", ".ogg", ".oga", ".opus", ".m4a", ".aac", ".wma", ".aif", ".aiff", ".mid", ".midi",
        ".mp4", ".m4v", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".mpg", ".mpeg", ".3gp",
        ".zip", ".7z", ".rar",
    };

    public static bool IsOpenable(string path) => OpenableExtensions.Contains(WindowsPath.GetExtension(path));

    public static ItemCapabilities Capabilities(ProtectionPolicy policy, ISecureFileSystem fs, string? path, string scopeRoot, string? quarantineRoot = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(fs);
        var c = WindowsPath.Canonicalize(path);
        if (!c.Allowed || c.CanonicalPath is null)
        {
            return new ItemCapabilities(path ?? string.Empty, false, c.ReasonCode, false, c.ReasonCode, false, c.ReasonCode);
        }

        var p = c.CanonicalPath;
        var runnable = !IsOpenable(p); // allow-list: never a program, script or unknown type
        var entry = fs.Probe(p);
        var openReason = runnable ? ReasonCodes.RunnableFile : entry is null ? ReasonCodes.NotFound : entry.IsCloudPlaceholder ? ReasonCodes.CloudPlaceholder : ReasonCodes.Ok;
        var q = QuarantineCheck(policy, fs, p, OperationScope.ForTargets("items", scopeRoot, [p]), entry, quarantineRoot);
        var excluded = policy.Exclusions.IsExcluded(p);
        return new ItemCapabilities(
            p,
            openReason == ReasonCodes.Ok,
            openReason,
            q == ReasonCodes.Ok,
            q,
            !excluded && !WindowsPath.IsDriveRoot(p),
            excluded ? ReasonCodes.UserExcluded : ReasonCodes.Ok);
    }

    /// <summary>
    /// Dry-run for «Sposta in quarantena (recuperabile)». Files that cannot be moved get a Blocked action with the reason, so
    /// the preview shows them and the executor skips them.
    /// </summary>
    public static OperationPlan PlanQuarantine(ProtectionPolicy policy, ISecureFileSystem fs, string scopeRoot, IEnumerable<string> paths, DateTimeOffset now, string? quarantineRoot = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(fs);
        ArgumentNullException.ThrowIfNull(paths);
        var list = paths.ToList();
        paths = list;
        var scope = OperationScope.ForTargets("items", scopeRoot, list.Where(x => x is not null));
        var actions = new List<PlannedAction>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var n = 0;
        foreach (var raw in paths)
        {
            var c = WindowsPath.Canonicalize(raw);
            var p = c.CanonicalPath ?? raw ?? string.Empty;
            if (!seen.Add(p))
            {
                continue;
            }

            var entry = c.Allowed ? fs.Probe(p) : null;
            var code = c.Allowed ? QuarantineCheck(policy, fs, p, scope, entry, quarantineRoot) : c.ReasonCode;
            actions.Add(new PlannedAction(
                $"i{n++}",
                ActionKind.QuarantineFile,
                p,
                entry?.Identity,
                entry?.Size ?? 0,
                code == ReasonCodes.Ok ? RiskLevel.Medium : RiskLevel.Blocked,
                code == ReasonCodes.Ok ? "items.user-choice" : code,
                Reversible: true,
                new Dictionary<string, string> { ["source"] = "items" }));
        }

        return new OperationPlan("items", "Item actions", scope, actions, now);
    }

    private static string QuarantineCheck(ProtectionPolicy policy, ISecureFileSystem fs, string p, OperationScope scope, FileEntry? entry, string? quarantineRoot)
    {
        var check = policy.CheckTarget(p, scope);
        if (!check.Allowed)
        {
            return check.ReasonCode;
        }

        if (entry is null)
        {
            return ReasonCodes.NotFound;
        }

        if (entry.IsDirectory)
        {
            return ReasonCodes.ProtectedLocation;
        }

        if (entry.IsReparsePoint || fs.HasReparsePointInPath(p))
        {
            return ReasonCodes.ReparsePoint;
        }

        if (entry.IsCloudPlaceholder)
        {
            return ReasonCodes.CloudPlaceholder;
        }

        if (entry.LinkCount > 1)
        {
            return ReasonCodes.HardLink;
        }

        // The quarantine only moves files within one drive (never a copy and delete): a file on another drive is told so
        // before any confirmation, not after it.
        if (quarantineRoot is not null
            && (fs.GetVolumeId(p) is not { } src || fs.GetVolumeId(quarantineRoot) is not { } dst || !string.Equals(src, dst, StringComparison.OrdinalIgnoreCase)))
        {
            return ReasonCodes.DifferentVolume;
        }

        return entry.Identity is null ? ReasonCodes.IdentityChanged : ReasonCodes.Ok;
    }
}

/// <summary>Opens a document with its usual app, or shows a file selected in File Explorer. Never runs programs.</summary>
public interface IShellLauncher
{
    bool Open(string canonicalPath);

    bool Reveal(string canonicalPath);

    /// <summary>Windows' own «Proprietà» window of the file or folder (read-only for TITAN: the user decides there).</summary>
    bool Properties(string canonicalPath) => false;
}

/// <summary>Used by the demo and the tests: records the request, starts nothing.</summary>
public sealed class RecordingShellLauncher : IShellLauncher
{
    public List<(string Verb, string Path)> Calls { get; } = [];

    public bool Open(string canonicalPath)
    {
        Calls.Add(("open", canonicalPath));
        return true;
    }

    public bool Reveal(string canonicalPath)
    {
        Calls.Add(("reveal", canonicalPath));
        return true;
    }

    public bool Properties(string canonicalPath)
    {
        Calls.Add(("properties", canonicalPath));
        return true;
    }
}

/// <summary>A list row that stands for one file (so the shared row menu knows its path).</summary>
public interface IItemPath
{
    string ItemPath { get; }
}
