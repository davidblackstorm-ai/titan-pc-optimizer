namespace VoltMachyne.Titan.Core.Updates;

public sealed record WingetPackage(string Name, string Id, string Version, string Available, string Source);

/// <summary>
/// Parses the table printed by "winget upgrade". Columns are located from the header line's positions
/// (works for any UI language because ids/versions do not contain spaces).
/// </summary>
public static class WingetParser
{
    public static IReadOnlyList<WingetPackage> ParseUpgradeTable(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var lines = output.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n')
            .Select(l => l.Contains('\b', StringComparison.Ordinal) || l.Contains('\u001b', StringComparison.Ordinal) ? StripControl(l) : l)
            .ToList();
        var sep = lines.FindIndex(l => l.Length > 10 && l.Trim().All(c => c == '-'));
        if (sep < 1)
        {
            return [];
        }

        var header = lines[sep - 1];
        var starts = ColumnStarts(header);
        if (starts.Count < 4)
        {
            return [];
        }

        var result = new List<WingetPackage>();
        for (var i = sep + 1; i < lines.Count; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line) || Cells(line) < starts[^1] - 1)
            {
                // Footer ("N upgrades available", notes) or end of table.
                if (result.Count > 0 && string.IsNullOrWhiteSpace(line))
                {
                    break;
                }

                continue;
            }

            // Name may contain spaces; id, versions and source never do, so split the rest on whitespace.
            // Columns are padded by screen cells: a CJK or full-width character fills two, an emoji pair two.
            var cut = IndexAtCell(line, starts[1]);
            var name = line[..cut].Trim();
            var rest = line[cut..];
            var tokens = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 3)
            {
                continue;
            }

            var id = tokens[0];
            var version = tokens[1];
            var available = tokens[2];
            var source = tokens.Length > 3 ? tokens[3] : string.Empty;
            if (version.Equals("<", StringComparison.Ordinal) && tokens.Length > 3)
            {
                // "< 1.2.3" form for unknown versions.
                version = "< " + tokens[2];
                available = tokens[3];
                source = tokens.Length > 4 ? tokens[4] : string.Empty;
            }

            result.Add(new WingetPackage(name, id, version, available, source));
        }

        return result;
    }

    /// <summary>Unicode 15.1 East Asian Width W and F ranges (start, end pairs): these take two screen cells.</summary>
    private static readonly int[] Wide =
    [
        0x1100, 0x115F, 0x231A, 0x231B, 0x2329, 0x232A, 0x23E9, 0x23EC, 0x23F0, 0x23F0, 0x23F3, 0x23F3,
        0x25FD, 0x25FE, 0x2614, 0x2615, 0x2648, 0x2653, 0x267F, 0x267F, 0x2693, 0x2693, 0x26A1, 0x26A1,
        0x26AA, 0x26AB, 0x26BD, 0x26BE, 0x26C4, 0x26C5, 0x26CE, 0x26CE, 0x26D4, 0x26D4, 0x26EA, 0x26EA,
        0x26F2, 0x26F3, 0x26F5, 0x26F5, 0x26FA, 0x26FA, 0x26FD, 0x26FD, 0x2705, 0x2705, 0x270A, 0x270B,
        0x2728, 0x2728, 0x274C, 0x274C, 0x274E, 0x274E, 0x2753, 0x2755, 0x2757, 0x2757, 0x2795, 0x2797,
        0x27B0, 0x27B0, 0x27BF, 0x27BF, 0x2B1B, 0x2B1C, 0x2B50, 0x2B50, 0x2B55, 0x2B55, 0x2E80, 0x2E99,
        0x2E9B, 0x2EF3, 0x2F00, 0x2FD5, 0x2FF0, 0x303E, 0x3041, 0x3096, 0x3099, 0x30FF, 0x3105, 0x312F,
        0x3131, 0x318E, 0x3190, 0x31E3, 0x31EF, 0x321E, 0x3220, 0x3247, 0x3250, 0x4DBF, 0x4E00, 0xA48C,
        0xA490, 0xA4C6, 0xA960, 0xA97C, 0xAC00, 0xD7A3, 0xF900, 0xFAFF, 0xFE10, 0xFE19, 0xFE30, 0xFE52,
        0xFE54, 0xFE66, 0xFE68, 0xFE6B, 0xFF01, 0xFF60, 0xFFE0, 0xFFE6, 0x16FE0, 0x16FE4, 0x16FF0, 0x16FF1,
        0x17000, 0x187F7, 0x18800, 0x18CD5, 0x18D00, 0x18D08, 0x1AFF0, 0x1AFF3, 0x1AFF5, 0x1AFFB, 0x1AFFD, 0x1AFFE,
        0x1B000, 0x1B122, 0x1B132, 0x1B132, 0x1B150, 0x1B152, 0x1B155, 0x1B155, 0x1B164, 0x1B167, 0x1B170, 0x1B2FB,
        0x1F004, 0x1F004, 0x1F0CF, 0x1F0CF, 0x1F18E, 0x1F18E, 0x1F191, 0x1F19A, 0x1F200, 0x1F202, 0x1F210, 0x1F23B,
        0x1F240, 0x1F248, 0x1F250, 0x1F251, 0x1F260, 0x1F265, 0x1F300, 0x1F320, 0x1F32D, 0x1F335, 0x1F337, 0x1F37C,
        0x1F37E, 0x1F393, 0x1F3A0, 0x1F3CA, 0x1F3CF, 0x1F3D3, 0x1F3E0, 0x1F3F0, 0x1F3F4, 0x1F3F4, 0x1F3F8, 0x1F43E,
        0x1F440, 0x1F440, 0x1F442, 0x1F4FC, 0x1F4FF, 0x1F53D, 0x1F54B, 0x1F54E, 0x1F550, 0x1F567, 0x1F57A, 0x1F57A,
        0x1F595, 0x1F596, 0x1F5A4, 0x1F5A4, 0x1F5FB, 0x1F64F, 0x1F680, 0x1F6C5, 0x1F6CC, 0x1F6CC, 0x1F6D0, 0x1F6D2,
        0x1F6D5, 0x1F6D7, 0x1F6DC, 0x1F6DF, 0x1F6EB, 0x1F6EC, 0x1F6F4, 0x1F6FC, 0x1F7E0, 0x1F7EB, 0x1F7F0, 0x1F7F0,
        0x1F90C, 0x1F93A, 0x1F93C, 0x1F945, 0x1F947, 0x1F9FF, 0x1FA70, 0x1FA7C, 0x1FA80, 0x1FA88, 0x1FA90, 0x1FABD,
        0x1FABF, 0x1FAC5, 0x1FACE, 0x1FADB, 0x1FAE0, 0x1FAE8, 0x1FAF0, 0x1FAF8, 0x20000, 0x2FFFD, 0x30000, 0x3FFFD,
    ];

    private static bool IsWide(int cp)
    {
        int lo = 0, hi = (Wide.Length / 2) - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (cp < Wide[mid * 2])
            {
                hi = mid - 1;
            }
            else if (cp > Wide[(mid * 2) + 1])
            {
                lo = mid + 1;
            }
            else
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Screen cells of the character at <paramref name="i"/> (a whole code point; a low surrogate counts 0).</summary>
    private static int Width(string s, int i)
    {
        if (char.IsLowSurrogate(s[i]) && i > 0 && char.IsHighSurrogate(s[i - 1]))
        {
            return 0;
        }

        var cp = char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? char.ConvertToUtf32(s[i], s[i + 1]) : s[i];
        return IsWide(cp) ? 2 : 1;
    }

    private static int Cells(string s)
    {
        var n = 0;
        for (var i = 0; i < s.Length; i++)
        {
            n += Width(s, i);
        }

        return n;
    }

    /// <summary>The string index where screen cell <paramref name="cell"/> starts (or the end of the line).</summary>
    private static int IndexAtCell(string s, int cell)
    {
        var n = 0;
        for (var i = 0; i < s.Length; i++)
        {
            if (n >= cell && Width(s, i) > 0)
            {
                return i;
            }

            n += Width(s, i);
        }

        return s.Length;
    }

    /// <summary>Where each header column starts, in screen cells.</summary>
    private static List<int> ColumnStarts(string header)
    {
        var starts = new List<int>();
        var cell = 0;
        for (var i = 0; i < header.Length; i++)
        {
            if (header[i] != ' ' && (i == 0 || header[i - 1] == ' '))
            {
                starts.Add(cell);
            }

            cell += Width(header, i);
        }

        return starts;
    }

    private static string StripControl(string s)
    {
        // winget progress spinners use backspaces / ANSI sequences; keep text after the last carriage control.
        var idx = Math.Max(s.LastIndexOf('\b'), s.LastIndexOf('\u001b'));
        var t = s[(idx + 1)..];
        return t.TrimStart('[', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9', ';', 'K', 'm', 'G');
    }
}

public interface IWingetClient
{
    /// <summary>Null when winget is not installed.</summary>
    Task<IReadOnlyList<WingetPackage>?> ListUpgradesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Updates one package with WinGet and waits for it to end (the installer shows its own window, «--interactive»).
    /// Returns WinGet's exit code; null when this client cannot run updates (then nothing was started).
    /// </summary>
    Task<int?> UpgradeAsync(string packageId, CancellationToken cancellationToken) => Task.FromResult<int?>(null);
}

/// <summary>WinGet's exit codes (from its documentation, returnCodes.md), as a text key each: what happened, in words.</summary>
public static class WingetCodes
{
    private static readonly Dictionary<uint, string> Keys = new()
    {
        [0x8A15002B] = "not-applicable",
        [0x8A150014] = "not-found",
        [0x8A150016] = "many-found",
        [0x8A150011] = "hash-mismatch",
        [0x8A150019] = "needs-admin",
        [0x8A150008] = "download-failed",
        [0x8A150041] = "agreements",
        [0x8A150046] = "agreements",
        [0x8A150010] = "no-installer",
        [0x8A150050] = "version-unknown",
        [0x8A150101] = "in-use",
        [0x8A150102] = "busy",
        [0x8A150103] = "in-use",
        [0x8A150104] = "dependency",
        [0x8A150105] = "disk-full",
        [0x8A150106] = "memory",
        [0x8A150107] = "network",
        [0x8A150108] = "installer-error",
        [0x8A150109] = "restart-to-finish",
        [0x8A15010A] = "restart-first",
        [0x8A15010B] = "restarting",
        [0x8A15010C] = "cancelled",
        [0x8A15010D] = "already",
        [0x8A15010E] = "downgrade",
        [0x8A15010F] = "policy",
        [0x8A150110] = "dependency",
        [0x8A150111] = "in-use",
        [0x8A150112] = "installer-error",
        [0x8A150113] = "not-supported",
        [0x8A150114] = "not-supported",
        [0x8A150115] = "installer-error",
    };

    /// <summary>«ok» for 0, the matching key for a known code, «other» for any other one (shown with its number).</summary>
    public static string KeyOf(int exitCode) => exitCode == 0 ? "ok" : Keys.TryGetValue(unchecked((uint)exitCode), out var k) ? k : "other";

    /// <summary>True when the package is up to date afterwards (done, or done after a restart).</summary>
    public static bool Succeeded(int exitCode) => KeyOf(exitCode) is "ok" or "restart-to-finish" or "restarting";
}
