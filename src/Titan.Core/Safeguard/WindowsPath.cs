using System.Text;
using System.Text.RegularExpressions;

namespace VoltMachyne.Titan.Core.Safeguard;

/// <summary>
/// Strict, host-independent canonicalizer for Windows paths. It does NOT resolve ".." — any traversal
/// segment is rejected outright. Only drive-absolute paths ("C:\...") are accepted: UNC, device
/// (\\.\, \\?\, \??\), drive-relative and rooted-without-drive forms are refused.
/// </summary>
public static partial class WindowsPath
{
    /// <summary>Maximum length accepted (Windows extended path limit).</summary>
    public const int MaxLength = 32_000;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM\u00B9", "COM\u00B2", "COM\u00B3",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT\u00B9", "LPT\u00B2", "LPT\u00B3",
    };

    [GeneratedRegex(@"^[^~\\]{1,6}~[0-9A-Fa-f]+(\.[^.\\]{0,3})?$", RegexOptions.CultureInvariant)]
    private static partial Regex ShortNameRegex();

    public static PathCheckResult Canonicalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return PathCheckResult.Deny(ReasonCodes.Empty);
        }

        if (input.Length > MaxLength)
        {
            return PathCheckResult.Deny(ReasonCodes.TooLong);
        }

        foreach (var ch in input)
        {
            if (ch < 0x20 || ch == '\u007F')
            {
                return PathCheckResult.Deny(ReasonCodes.InvalidCharacters);
            }

            if (IsSpoofingCharacter(ch))
            {
                return PathCheckResult.Deny(ReasonCodes.SpoofingCharacters);
            }
        }

        var path = input.Replace('/', '\\');

        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            return PathCheckResult.Deny(ReasonCodes.UncOrDevicePath);
        }

        if (path.Length < 3 || !IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\')
        {
            return PathCheckResult.Deny(ReasonCodes.NotFullyQualified);
        }

        var drive = char.ToUpperInvariant(path[0]);
        var rest = path[3..];
        var segments = rest.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var sb = new StringBuilder(path.Length);
        sb.Append(drive).Append(":\\");

        for (var i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            if (seg is "." or "..")
            {
                return PathCheckResult.Deny(ReasonCodes.Traversal);
            }

            if (seg.IndexOfAny(['*', '?', '"', '<', '>', '|']) >= 0)
            {
                return PathCheckResult.Deny(ReasonCodes.InvalidCharacters);
            }

            if (seg.Contains(':', StringComparison.Ordinal))
            {
                return PathCheckResult.Deny(ReasonCodes.AlternateDataStream);
            }

            if (seg.EndsWith('.') || seg.EndsWith(' ') || seg.StartsWith(' '))
            {
                return PathCheckResult.Deny(ReasonCodes.TrailingDotOrSpace);
            }

            var baseName = seg.Split('.')[0].TrimEnd();
            if (ReservedNames.Contains(baseName))
            {
                return PathCheckResult.Deny(ReasonCodes.ReservedName);
            }

            if (ShortNameRegex().IsMatch(seg))
            {
                return PathCheckResult.Deny(ReasonCodes.PossibleShortName);
            }

            if (i > 0)
            {
                sb.Append('\\');
            }

            sb.Append(seg);
        }

        return PathCheckResult.Allow(sb.ToString());
    }

    /// <summary>True when <paramref name="path"/> equals <paramref name="root"/> or lies beneath it. Both must be canonical.</summary>
    public static bool IsSameOrUnder(string path, string root)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(root);
        var r = root.TrimEnd('\\');
        if (path.Equals(r, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return path.Length > r.Length
            && path.StartsWith(r, StringComparison.OrdinalIgnoreCase)
            && path[r.Length] == '\\';
    }

    /// <summary>True for a canonical drive root such as "C:\".</summary>
    public static bool IsDriveRoot(string canonical) =>
        canonical.Length == 3 && canonical[1] == ':' && canonical[2] == '\\';

    public static string? GetParent(string canonical)
    {
        if (IsDriveRoot(canonical))
        {
            return null;
        }

        var idx = canonical.LastIndexOf('\\');
        return idx == 2 ? canonical[..3] : canonical[..idx];
    }

    public static string GetFileName(string canonical)
    {
        var idx = canonical.LastIndexOf('\\');
        return idx < 0 ? canonical : canonical[(idx + 1)..];
    }

    public static string GetExtension(string canonical)
    {
        var name = GetFileName(canonical);
        var idx = name.LastIndexOf('.');
        return idx <= 0 ? string.Empty : name[idx..];
    }

    /// <summary>Joins a canonical directory and a single relative segment (no separators allowed).</summary>
    public static PathCheckResult Combine(string canonicalDir, string childName)
    {
        ArgumentNullException.ThrowIfNull(canonicalDir);
        if (string.IsNullOrEmpty(childName) || childName.Contains('\\', StringComparison.Ordinal) || childName.Contains('/', StringComparison.Ordinal))
        {
            return PathCheckResult.Deny(ReasonCodes.Traversal);
        }

        var joined = IsDriveRoot(canonicalDir) ? canonicalDir + childName : canonicalDir + "\\" + childName;
        return Canonicalize(joined);
    }

    private static bool IsAsciiLetter(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    private static bool IsSpoofingCharacter(char c) =>
        c is >= '\u200B' and <= '\u200F'
        or >= '\u202A' and <= '\u202E'
        or >= '\u2066' and <= '\u2069'
        or '\uFEFF' or '\u00AD' or '\u2028' or '\u2029';
}
