using System.Globalization;
using System.Text;
using System.Text.Json;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.SystemInfo;

namespace VoltMachyne.Titan.Core.Plugins;

public enum PluginFormat
{
    Vst3,
    Vst2,
    Clap,
}

/// <summary>Which formats a folder is searched for: the standard folders are format-specific, a custom folder takes all.</summary>
public enum PluginRootKind
{
    Vst3,
    Vst2,
    Clap,
    Any,
}

/// <summary>A folder where plugins are installed, and where the information came from (standard folder, registry, user).</summary>
public sealed record PluginRoot(string Path, PluginRootKind Kind, string Origin);

/// <summary>One installed audio plugin, as read from disk. Nothing here comes from running the plugin.</summary>
public sealed record AudioPlugin
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required PluginFormat Format { get; init; }

    public string? Vendor { get; init; }

    public string? Version { get; init; }

    public PeArchitecture Architecture { get; init; }

    public long SizeBytes { get; init; }

    /// <summary>The plugin as the DAW sees it: a .vst3 bundle folder, a single .vst3 / .dll / .clap file.</summary>
    public required string Path { get; init; }

    /// <summary>The PE file inside (for a bundle: Contents\x86_64-win\Name.vst3).</summary>
    public string? BinaryPath { get; init; }

    public bool IsBundle { get; init; }

    public required string RootPath { get; init; }

    public DateTime LastWriteUtc { get; init; }

    public SignatureStatus? Signature { get; init; }

    public string? Signer { get; init; }

    public InstalledProgram? Program { get; init; }

    public bool IsProtected { get; init; }

    /// <summary>Why it is protected: "default" (built-in list) or "user".</summary>
    public string? ProtectedBy { get; init; }

    public bool Bits64 => Architecture is PeArchitecture.X64 or PeArchitecture.Arm64;
}

/// <summary>Progress of a plugin scan: plugins found so far, entries read, the folder being read.</summary>
public sealed record PluginScanProgress(int Found, long ItemsRead, string Folder);

public sealed record PluginScanResult(IReadOnlyList<AudioPlugin> Plugins, IReadOnlyDictionary<string, int> Skipped, IReadOnlyList<PluginRoot> Roots);

/// <summary>Built-in and user protection list. Protected plugins are shown, but they can never be removed.</summary>
public sealed class PluginProtection
{
    /// <summary>IK Multimedia ARC (room correction): removing it breaks the user's monitoring. Its vendor is protected entirely.</summary>
    public static readonly IReadOnlyList<string> DefaultPatterns = ["IK Multimedia", "ARC System", "ARC Studio"];

    private static readonly char[] PathSeparators = ['\\', '/'];

    private static readonly System.Text.RegularExpressions.Regex ArcWord = new(
        @"(?<![A-Za-z0-9])ARC(?![A-Za-z])",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(200));

    private readonly IReadOnlyList<string> _patterns;
    private readonly IReadOnlyList<string> _paths;

    public PluginProtection(IReadOnlyList<string>? userPatterns, IReadOnlyList<string>? userPaths)
    {
        _patterns = (userPatterns ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
        _paths = (userPaths ?? []).Select(p => WindowsPath.Canonicalize(p)).Where(c => c.Allowed).Select(c => c.CanonicalPath!).ToList();
    }

    /// <summary>
    /// Why a plugin is protected ("default" or "user"), or null. It fails closed: when the name, vendor or path cannot
    /// be read or checked, the plugin is treated as protected.
    /// </summary>
    public string? ProtectedBy(string name, string? vendor, string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(path))
            {
                return "default";
            }

            name ??= string.Empty;
            if (DefaultPatterns.Any(p => Matches(p, name, vendor)) || IsArc(name) || IsArc(vendor))
            {
                return "default";
            }

            // Without vendor metadata (old VST2, single-file VST3) the path is all there is: "...\IK Multimedia\..."
            // or a file/folder called "ARC ..." on the way to the plugin.
            var segments = (path ?? string.Empty).Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Any(seg => IsArc(seg) || DefaultPatterns.Any(p => seg.Contains(p, StringComparison.OrdinalIgnoreCase))))
            {
                return "default";
            }

            if (_patterns.Any(p => Matches(p, name, vendor) || segments.Any(seg => seg.Contains(p, StringComparison.OrdinalIgnoreCase))))
            {
                return "user";
            }

            var c = WindowsPath.Canonicalize(path ?? string.Empty);
            if (!c.Allowed)
            {
                return "default";
            }

            return _paths.Any(p => WindowsPath.IsSameOrUnder(c.CanonicalPath!, p)) ? "user" : null;
        }
        catch (Exception e) when (e is ArgumentException or System.Text.RegularExpressions.RegexMatchTimeoutException or FormatException)
        {
            return "default";
        }
    }

    /// <summary>"ARC" as a word of its own (ARC 3, ARC4, ARC_System, arc-studio) — never inside words like "Arcade" or "Search".</summary>
    public static bool IsArc(string? text) => text is not null && ArcWord.IsMatch(text);

    private static bool Matches(string pattern, string name, string? vendor) =>
        name.Contains(pattern, StringComparison.OrdinalIgnoreCase) || (vendor?.Contains(pattern, StringComparison.OrdinalIgnoreCase) ?? false);
}

/// <summary>Reads Steinberg's Contents\Resources\moduleinfo.json (JSON5-like: comments and trailing commas allowed).</summary>
public static class Vst3ModuleInfo
{
    public static (string? Name, string? Vendor, string? Version)? Parse(Stream s)
    {
        ArgumentNullException.ThrowIfNull(s);
        try
        {
            using var doc = JsonDocument.Parse(s, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 16 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var name = Str(root, "Name");
            var version = Str(root, "Version");
            string? vendor = null;
            if (root.TryGetProperty("Factory Info", out var fi) && fi.ValueKind == JsonValueKind.Object)
            {
                vendor = Str(fi, "Vendor");
            }

            if (root.TryGetProperty("Classes", out var classes) && classes.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in classes.EnumerateArray().Take(64))
                {
                    if (c.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    vendor ??= Str(c, "Vendor");
                    version ??= Str(c, "Version");
                    if (Str(c, "Category") == "Audio Module Class")
                    {
                        name ??= Str(c, "Name");
                    }
                }
            }

            return (name, vendor, version);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 and <= 256 } s ? s.Trim() : null;
}

/// <summary>
/// Finds installed plugins under the given roots. Read-only; reparse points (junctions, symlinks) are never followed, a root
/// that is itself a link is not scanned; DLLs are recognised as VST2 only by their export table (VSTPluginMain or main).
/// </summary>
public sealed class PluginCatalog
{
    public const int MaxPlugins = 20_000;
    public const string RootIsLink = "plugins.root-is-link";
    public const string NotAPlugin = "plugins.not-a-plugin";
    public const string Unreadable = "plugins.unreadable";
    public const string LimitReached = "scan.limit-reached";

    private static readonly string[] Vst2Exports = ["VSTPluginMain", "main", "MAIN", "main_plugin"];

    private readonly ISecureFileSystem _fs;
    private readonly ResourceGovernor _governor;
    private readonly Func<string, SignatureInfo>? _verify;

    public PluginCatalog(ISecureFileSystem fs, ResourceGovernor governor, Func<string, SignatureInfo>? verify = null)
    {
        _fs = fs;
        _governor = governor;
        _verify = verify;
    }

    /// <summary>
    /// Canonical, without duplicates (same folder twice: kinds merged), most specific first: a plugin found in a nested
    /// folder belongs to that folder, and the parent folder's scan skips it.
    /// </summary>
    public static IReadOnlyList<PluginRoot> Normalize(IEnumerable<PluginRoot> roots)
    {
        var list = new List<PluginRoot>();
        foreach (var r in roots)
        {
            var c = WindowsPath.Canonicalize(r.Path);
            if (!c.Allowed || WindowsPath.IsDriveRoot(c.CanonicalPath!))
            {
                continue;
            }

            var p = c.CanonicalPath!;
            var existing = list.FindIndex(x => x.Path.Equals(p, StringComparison.OrdinalIgnoreCase));
            if (existing < 0)
            {
                list.Add(r with { Path = p });
            }
            else if (list[existing].Kind != r.Kind)
            {
                list[existing] = list[existing] with { Kind = PluginRootKind.Any };
            }
        }

        return list.OrderByDescending(r => r.Path.Length).ToList();
    }

    public async Task<PluginScanResult> ScanAsync(IEnumerable<PluginRoot> roots, IReadOnlyList<InstalledProgram> programs, PluginProtection protection, CancellationToken ct, IProgress<PluginScanProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(protection);
        var normalized = Normalize(roots);
        var skipped = new Dictionary<string, int>(StringComparer.Ordinal);
        void Skip(string code) => skipped[code] = skipped.GetValueOrDefault(code) + 1;
        var found = new List<AudioPlugin>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long n = 0;
        var done = new List<string>();
        foreach (var root in normalized)
        {
            var rootEntry = _fs.Probe(root.Path);
            if (rootEntry is null || !rootEntry.IsDirectory)
            {
                continue;
            }

            if (rootEntry.IsReparsePoint || _fs.HasReparsePointInPath(root.Path))
            {
                Skip(RootIsLink);
                continue;
            }

            // Bundles: path of the ".vst3" folder -> accumulated size, binary, moduleinfo.
            var bundles = new Dictionary<string, BundleParts>(StringComparer.OrdinalIgnoreCase);
            var singles = new List<(FileEntry Entry, PluginFormat Format)>();
            progress?.Report(new PluginScanProgress(found.Count, n, root.Path));
            foreach (var e in _fs.Enumerate(root.Path, true, ct, withIdentity: false))
            {
                await _governor.CheckpointAsync(n++, ct).ConfigureAwait(false);
                if (n % 500 == 0)
                {
                    progress?.Report(new PluginScanProgress(found.Count + bundles.Count + singles.Count, n, root.Path));
                }

                if (done.Count > 0 && done.Any(d => WindowsPath.IsSameOrUnder(e.Path, d)))
                {
                    continue; // already scanned as its own (more specific) folder
                }

                if (e.IsReparsePoint)
                {
                    Skip(ReasonCodes.ReparsePoint);
                    continue;
                }

                var rel = e.Path.Length > root.Path.Length ? e.Path[(root.Path.Length + 1)..] : string.Empty;
                var parts = rel.Split('\\');
                var bundleAt = Array.FindIndex(parts, seg => seg.EndsWith(".vst3", StringComparison.OrdinalIgnoreCase));
                if (bundleAt >= 0 && Accepts(root.Kind, PluginFormat.Vst3) && (bundleAt < parts.Length - 1 || e.IsDirectory))
                {
                    var bundlePath = root.Path + "\\" + string.Join('\\', parts.Take(bundleAt + 1));
                    if (!bundles.TryGetValue(bundlePath, out var b))
                    {
                        bundles[bundlePath] = b = new BundleParts();
                    }

                    if (e.IsDirectory)
                    {
                        if (bundleAt == parts.Length - 1)
                        {
                            b.LastWriteUtc = e.LastWriteUtc;
                        }

                        continue;
                    }

                    b.Size += e.Size;
                    var inner = parts.Skip(bundleAt + 1).ToArray();
                    if (inner.Length == 3 && inner[0].Equals("Contents", StringComparison.OrdinalIgnoreCase) && inner[1].EndsWith("-win", StringComparison.OrdinalIgnoreCase)
                        && inner[2].EndsWith(".vst3", StringComparison.OrdinalIgnoreCase))
                    {
                        // Prefer the 64-bit binary when a bundle carries several.
                        if (b.Binary is null || inner[1].StartsWith("x86_64", StringComparison.OrdinalIgnoreCase))
                        {
                            b.Binary = e.Path;
                            b.ArchFolder = inner[1];
                        }
                    }
                    else if (inner.Length >= 2 && inner[^1].Equals("moduleinfo.json", StringComparison.OrdinalIgnoreCase))
                    {
                        b.ModuleInfo = e.Path;
                    }

                    continue;
                }

                if (e.IsDirectory)
                {
                    continue;
                }

                var ext = WindowsPath.GetExtension(e.Path);
                if (ext.Equals(".vst3", StringComparison.OrdinalIgnoreCase) && Accepts(root.Kind, PluginFormat.Vst3))
                {
                    singles.Add((e, PluginFormat.Vst3));
                }
                else if (ext.Equals(".clap", StringComparison.OrdinalIgnoreCase) && Accepts(root.Kind, PluginFormat.Clap))
                {
                    singles.Add((e, PluginFormat.Clap));
                }
                else if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) && Accepts(root.Kind, PluginFormat.Vst2))
                {
                    singles.Add((e, PluginFormat.Vst2));
                }
            }

            foreach (var (path, b) in bundles)
            {
                ct.ThrowIfCancellationRequested();
                if (found.Count >= MaxPlugins)
                {
                    Skip(LimitReached);
                    break;
                }

                if (!seen.Add(path))
                {
                    continue;
                }

                var pe = b.Binary is null ? null : ReadPe(b.Binary);
                var info = b.ModuleInfo is null ? null : ReadModuleInfo(b.ModuleInfo);
                var stem = WindowsPath.GetFileName(path)[..^5];
                var arch = pe?.Architecture ?? ArchFromFolder(b.ArchFolder);
                found.Add(Make(path, root, PluginFormat.Vst3, info?.Name ?? pe?.ProductName ?? stem, info?.Vendor ?? pe?.CompanyName, info?.Version ?? pe?.FileVersion ?? pe?.ProductVersion,
                    arch, b.Size, b.Binary, true, b.LastWriteUtc, programs, protection));
            }

            foreach (var (e, format) in singles)
            {
                ct.ThrowIfCancellationRequested();
                await _governor.CheckpointAsync(n++, ct).ConfigureAwait(false);
                if (found.Count >= MaxPlugins)
                {
                    Skip(LimitReached);
                    break;
                }

                if (!seen.Add(e.Path))
                {
                    continue;
                }

                if (e.IsCloudPlaceholder)
                {
                    Skip(ReasonCodes.CloudPlaceholder);
                    continue;
                }

                var pe = ReadPe(e.Path);
                if (pe is null && format == PluginFormat.Vst2)
                {
                    Skip(NotAPlugin);
                    continue;
                }

                // A DLL is a VST2 plugin only if it exports the VST2 entry point; everything else in the folder is a helper library.
                if (format == PluginFormat.Vst2 && !Vst2Exports.Any(x => pe!.HasExport(x)))
                {
                    Skip(NotAPlugin);
                    continue;
                }

                var name = WindowsPath.GetFileName(e.Path);
                name = name[..^WindowsPath.GetExtension(e.Path).Length];
                found.Add(Make(e.Path, root, format, pe?.ProductName is { Length: > 0 } pn && format != PluginFormat.Vst2 ? pn : name, pe?.CompanyName, pe?.FileVersion ?? pe?.ProductVersion,
                    pe?.Architecture ?? PeArchitecture.Unknown, e.Size, e.Path, false, e.LastWriteUtc, programs, protection));
            }

            done.Add(root.Path);
        }

        return new PluginScanResult(found.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList(), skipped, normalized);
    }

    private static bool Accepts(PluginRootKind kind, PluginFormat f) => kind == PluginRootKind.Any || (int)kind == (int)f;

    private static PeArchitecture ArchFromFolder(string? folder) => folder?.ToLowerInvariant() switch
    {
        "x86_64-win" => PeArchitecture.X64,
        "x86-win" => PeArchitecture.X86,
        "arm64-win" or "arm64x-win" or "arm64ec-win" => PeArchitecture.Arm64,
        _ => PeArchitecture.Unknown,
    };

    private AudioPlugin Make(string path, PluginRoot root, PluginFormat format, string name, string? vendor, string? version, PeArchitecture arch, long size, string? binary, bool bundle,
        DateTime lastWrite, IReadOnlyList<InstalledProgram> programs, PluginProtection protection)
    {
        SignatureInfo? sig = null;
        if (_verify is not null && binary is not null)
        {
            sig = _verify(binary);
        }

        var by = protection.ProtectedBy(name, vendor, path);
        return new AudioPlugin
        {
            Id = format + "|" + path,
            Name = name,
            Format = format,
            Vendor = vendor,
            Version = version,
            Architecture = arch,
            SizeBytes = size,
            Path = path,
            BinaryPath = binary,
            IsBundle = bundle,
            RootPath = root.Path,
            LastWriteUtc = lastWrite,
            Signature = sig?.Status,
            Signer = sig?.Signer,
            Program = MatchProgram(path, name, vendor, programs),
            IsProtected = by is not null,
            ProtectedBy = by,
        };
    }

    /// <summary>
    /// The installed program a plugin belongs to: its install folder contains the plugin, or the same vendor and a name
    /// that contains the plugin's name (or the other way round). Vendor alone is never enough.
    /// </summary>
    public static InstalledProgram? MatchProgram(string path, string name, string? vendor, IReadOnlyList<InstalledProgram> programs)
    {
        ArgumentNullException.ThrowIfNull(programs);
        foreach (var p in programs)
        {
            if (p.IsSystemComponent || string.IsNullOrWhiteSpace(p.InstallLocation))
            {
                continue;
            }

            var loc = WindowsPath.Canonicalize(p.InstallLocation);
            if (loc.Allowed && !WindowsPath.IsDriveRoot(loc.CanonicalPath!) && WindowsPath.IsSameOrUnder(path, loc.CanonicalPath!))
            {
                return p;
            }
        }

        var v = Normalize(vendor);
        var n = Normalize(name);
        if (v.Length < 2 || n.Length < 3)
        {
            return null;
        }

        return programs.FirstOrDefault(p => !p.IsSystemComponent && Normalize(p.Publisher) == v
            && (Normalize(p.Name).Contains(n, StringComparison.Ordinal) || (Normalize(p.Name).Length >= 3 && n.Contains(Normalize(p.Name), StringComparison.Ordinal))));
    }

    private static string Normalize(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (var c in s.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(c);
            }
        }

        var r = sb.ToString();
        foreach (var suffix in new[] { "gmbh", "inc", "llc", "ltd", "srl", "spa", "corporation", "corp", "ag", "sa" })
        {
            if (r.EndsWith(suffix, StringComparison.Ordinal) && r.Length > suffix.Length + 2)
            {
                r = r[..^suffix.Length];
            }
        }

        return r;
    }

    private PeInfo? ReadPe(string path)
    {
        try
        {
            using var s = _fs.OpenReadNoFollow(path);
            return PeFile.Read(s);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    private (string? Name, string? Vendor, string? Version)? ReadModuleInfo(string path)
    {
        try
        {
            using var s = _fs.OpenReadNoFollow(path);
            if (s.CanSeek && s.Length > 1024 * 1024)
            {
                return null;
            }

            return Vst3ModuleInfo.Parse(s);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    private sealed class BundleParts
    {
        public long Size { get; set; }

        public string? Binary { get; set; }

        public string? ArchFolder { get; set; }

        public string? ModuleInfo { get; set; }

        public DateTime LastWriteUtc { get; set; }
    }
}

/// <summary>Plain list for the user (CSV for spreadsheets, TXT for reading). Formula-looking cells are neutralised.</summary>
public static class PluginExport
{
    public static string ToCsv(IEnumerable<AudioPlugin> plugins)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        var sb = new StringBuilder();
        sb.Append("Name;Format;Vendor;Version;Bits;SizeBytes;Path;Signature;Signer;LastWriteUtc;Program;Protected\r\n");
        foreach (var p in plugins)
        {
            sb.AppendJoin(';', new[]
            {
                Cell(p.Name), p.Format.ToString(), Cell(p.Vendor), Cell(p.Version), p.Architecture == PeArchitecture.Unknown ? string.Empty : p.Bits64 ? "64" : "32",
                p.SizeBytes.ToString(CultureInfo.InvariantCulture), Cell(p.Path), p.Signature?.ToString() ?? string.Empty, Cell(p.Signer),
                p.LastWriteUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), Cell(p.Program?.Name), p.IsProtected ? "yes" : "no",
            }).Append("\r\n");
        }

        return sb.ToString();
    }

    /// <summary>A self-contained HTML table (every value escaped; no scripts, no links to load).</summary>
    public static string ToHtml(IEnumerable<AudioPlugin> plugins, string title)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        static string H(string? v) => System.Net.WebUtility.HtmlEncode(v ?? string.Empty);
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\r\n<html><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">")
          .Append("<title>").Append(H(title)).Append("</title><style>body{font-family:Segoe UI,sans-serif;margin:16px}table{border-collapse:collapse}")
          .Append("td,th{border:1px solid #999;padding:3px 6px;text-align:left;vertical-align:top}th{background:#eee}td.p{font-family:Consolas,monospace;word-break:break-all}</style></head><body>\r\n")
          .Append("<h1>").Append(H(title)).Append("</h1>\r\n<table>\r\n<tr><th>Name</th><th>Format</th><th>Type</th><th>Vendor</th><th>Version</th><th>Bits</th><th>Size (bytes)</th><th>Date</th><th>Path</th><th>Protected</th></tr>\r\n");
        var count = 0;
        foreach (var p in plugins)
        {
            count++;
            sb.Append("<tr><td>").Append(H(p.Name)).Append("</td><td>").Append(p.Format.ToString().ToUpperInvariant()).Append("</td><td>")
              .Append(p.IsBundle ? "bundle" : "file").Append("</td><td>").Append(H(p.Vendor)).Append("</td><td>").Append(H(p.Version)).Append("</td><td>")
              .Append(p.Architecture == PeArchitecture.Unknown ? string.Empty : p.Bits64 ? "64" : "32").Append("</td><td>")
              .Append(p.SizeBytes.ToString(CultureInfo.InvariantCulture)).Append("</td><td>")
              .Append(p.LastWriteUtc == default ? string.Empty : p.LastWriteUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append("</td><td class=\"p\">")
              .Append(H(p.Path)).Append("</td><td>").Append(p.IsProtected ? "yes" : "no").Append("</td></tr>\r\n");
        }

        sb.Append("</table>\r\n<p>").Append(count.ToString(CultureInfo.InvariantCulture)).Append(" plugins</p></body></html>\r\n");
        return sb.ToString();
    }

    public static string ToText(IEnumerable<AudioPlugin> plugins)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        var sb = new StringBuilder();
        foreach (var p in plugins)
        {
            sb.Append(p.Name).Append(" [").Append(p.Format).Append(']');
            if (p.Vendor is not null)
            {
                sb.Append(" — ").Append(p.Vendor);
            }

            if (p.Version is not null)
            {
                sb.Append(' ').Append(p.Version);
            }

            sb.Append("\r\n    ").Append(p.Path).Append("\r\n");
        }

        return sb.ToString();
    }

    private static string Cell(string? v)
    {
        if (string.IsNullOrEmpty(v))
        {
            return string.Empty;
        }

        if (v[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            v = "'" + v;
        }

        return v.IndexOfAny([';', '"', '\r', '\n']) >= 0 ? "\"" + v.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : v;
    }
}

/// <summary>
/// The same plugin installed more than once: same format and same name (ignoring case and the usual "x64", "(64-bit)",
/// "_x86" endings), at another path — for example in two folders, or a 32-bit and a 64-bit copy.
/// </summary>
public static class PluginDuplicates
{
    private static readonly System.Text.RegularExpressions.Regex Suffix = new(
        @"[\s_\-\.]*(\(?\s*(x64|x86|x86_64|win64|win32|64[\s\-]?bit|32[\s\-]?bit)\s*\)?)$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(200));

    public static string Key(AudioPlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        var name = plugin.Name.Trim();
        for (var i = 0; i < 2; i++)
        {
            var stripped = Suffix.Replace(name, string.Empty).Trim();
            if (stripped.Length == 0 || stripped == name)
            {
                break;
            }

            name = stripped;
        }

        return plugin.Format + "|" + name.ToUpperInvariant();
    }

    /// <summary>For each plugin, the other copies (empty when it is installed once).</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<AudioPlugin>> Find(IEnumerable<AudioPlugin> plugins)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        var result = new Dictionary<string, IReadOnlyList<AudioPlugin>>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in plugins.GroupBy(Key, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            var list = group.ToList();
            foreach (var p in list)
            {
                result[p.Path] = list.Where(o => !string.Equals(o.Path, p.Path, StringComparison.OrdinalIgnoreCase)).ToList();
            }
        }

        return result;
    }
}

/// <summary>Where plugins are installed on this PC (standard folders and the registry's VST2 path).</summary>
public interface IPluginLocations
{
    IReadOnlyList<PluginRoot> StandardRoots();
}

/// <summary>A fixed list of plugin folders (tests, demo).</summary>
public sealed class FixedPluginLocations(IReadOnlyList<PluginRoot> roots) : IPluginLocations
{
    public IReadOnlyList<PluginRoot> StandardRoots() => roots;
}

/// <summary>
/// Read-only suggestions for the plugin page. Titan never acts on them by itself: the user decides, plugin by plugin.
/// </summary>
public static class PluginInsights
{
    public sealed record MultiFormat(string Name, IReadOnlyList<PluginFormat> Formats);

    public sealed record Overlap(string Inner, string Outer);

    /// <summary>The same plugin (name without «x64»/«32 bit» suffixes, same vendor) installed in more than one format.</summary>
    public static IReadOnlyList<MultiFormat> SeveralFormats(IEnumerable<AudioPlugin> plugins)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        return plugins
            .GroupBy(p => (Name: PluginDuplicates.Key(p)[(PluginDuplicates.Key(p).IndexOf('|', StringComparison.Ordinal) + 1)..], Vendor: (p.Vendor ?? string.Empty).Trim().ToUpperInvariant()))
            .Select(g => new MultiFormat(g.First().Name, g.Select(p => p.Format).Distinct().Order().ToList()))
            .Where(m => m.Formats.Count > 1)
            .OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Scan folders where one lies inside another: the DAW would list the inner plugins twice.</summary>
    public static IReadOnlyList<Overlap> OverlappingFolders(IEnumerable<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var list = folders.Select(f => f.TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return (from inner in list
                from outer in list
                where !inner.Equals(outer, StringComparison.OrdinalIgnoreCase) && inner.StartsWith(outer + "\\", StringComparison.OrdinalIgnoreCase)
                select new Overlap(inner, outer)).ToList();
    }
}
