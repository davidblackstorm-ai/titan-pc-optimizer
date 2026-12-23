using System.Text;
using System.Text.RegularExpressions;
using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.Exclusions;

public enum ExclusionKind
{
    /// <summary>A folder or a file: it and everything under it.</summary>
    Path,

    /// <summary>A wildcard on the full path: <c>*</c> inside one folder name, <c>**</c> across folders, <c>?</c> one character.</summary>
    Glob,

    /// <summary>A file type, e.g. <c>.wav</c>.</summary>
    Extension,
}

/// <summary>One «Non toccare mai più» rule. Stored as text: <c>path:…</c>, <c>glob:…</c> or <c>ext:…</c>.</summary>
public sealed record ExclusionRule(ExclusionKind Kind, string Pattern)
{
    public string Serialize() => Kind switch
    {
        ExclusionKind.Path => "path:" + Pattern,
        ExclusionKind.Glob => "glob:" + Pattern,
        _ => "ext:" + Pattern,
    };

    /// <summary>Parses a stored rule; null for anything malformed (a bad rule is ignored, never widened).</summary>
    public static ExclusionRule? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        // Forms typed by hand: spaces or quotes around it, %USERPROFILE% and the like, «*.wav», «D:\Musica\*».
        text = text.Trim().Trim('"').Trim();
        if (text.Contains('%', StringComparison.Ordinal))
        {
            text = Environment.ExpandEnvironmentVariables(text);
        }

        var i = text.IndexOf(':', StringComparison.Ordinal);
        if (i == 1 && text.Length > 2 && text[2] is '\\' or '/' && char.IsAsciiLetter(text[0]))
        {
            // «C:\Musica» without «path:»: a folder, as meant; with * or ? a wildcard rule.
            return text.IndexOfAny(['*', '?']) >= 0 ? Parse("glob:" + text) : PathRule(text);
        }

        if (i < 0 && (text.StartsWith("*.", StringComparison.Ordinal) || text.StartsWith('.')))
        {
            return ExtensionRule(text.TrimStart('*')); // «*.wav» or «.wav»: a file type
        }

        if (i <= 0)
        {
            return null;
        }

        var kind = text[..i].ToLowerInvariant();
        var value = text[(i + 1)..].Trim();
        return kind switch
        {
            "path" => PathRule(value),
            "glob" => value.Length is > 0 and <= 1024 && value.Any(c => c is not ('*' or '?' or '\\' or '/')) && GlobCanMatch(value.Replace('/', '\\'))
                ? new ExclusionRule(ExclusionKind.Glob, value.Replace('/', '\\')) : null,
            "ext" => ExtensionRule(value),
            _ => null,
        };
    }

    /// <summary>
    /// A wildcard rule written with a drive («D:\Musica\*») must be one a real path can match: with each wildcard taken as a
    /// letter it has to be a valid full path (no trailing «\», no «..», no short 8.3 names, no trailing spaces), or it
    /// would look like a protection while protecting nothing. Rules without a drive («**\Masters\*») are kept as they are.
    /// </summary>
    private static bool GlobCanMatch(string pattern)
    {
        if (!(pattern.Length > 2 && pattern[1] == ':' && char.IsAsciiLetter(pattern[0])))
        {
            return true;
        }

        // The decision is the matcher's own: a real path built from the pattern must be valid and must match it
        // («D:\Musica\**\» covers the tree; «D:\Musica\*\» can never match a file).
        var probe = pattern.Replace("**\\", "x\\", StringComparison.Ordinal).Replace("**", "x", StringComparison.Ordinal).Replace('*', 'x').Replace('?', 'x');
        if (probe.EndsWith('\\'))
        {
            probe += "x";
        }

        var c = WindowsPath.Canonicalize(probe);
        return c.Allowed && c.CanonicalPath is not null && c.CanonicalPath.Equals(probe, StringComparison.OrdinalIgnoreCase)
            && ExclusionService.ToRegex(pattern).IsMatch(probe);
    }

    public static ExclusionRule? PathRule(string? path)
    {
        var c = WindowsPath.Canonicalize(path);
        return c.Allowed && c.CanonicalPath is not null ? new ExclusionRule(ExclusionKind.Path, c.CanonicalPath) : null;
    }

    public static ExclusionRule? ExtensionRule(string? ext)
    {
        if (string.IsNullOrWhiteSpace(ext))
        {
            return null;
        }

        var e = ext.Trim();
        e = e.StartsWith('.') ? e : "." + e;
        return e.Length is > 1 and <= 32 && e[1..].All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-') ? new ExclusionRule(ExclusionKind.Extension, e.ToLowerInvariant()) : null;
    }
}

/// <summary>
/// The single list of «Non toccare mai più» rules (paths, wildcards, file types), used by every scanner and every action
/// through <see cref="ProtectionPolicy"/>. Windows paths: case-insensitive, canonical, «C:\A» also covers «C:\A\b» but never
/// «C:\AB». Thread-safe: scanners read while the user edits the list in Settings.
/// </summary>
public sealed class ExclusionService
{
    private readonly object _gate = new();
    private IReadOnlyList<ExclusionRule> _rules = [];
    private IReadOnlyList<(ExclusionRule Rule, Regex? Glob)> _compiled = [];

    public ExclusionService(IEnumerable<string>? stored = null) => Load(stored ?? []);

    public event EventHandler? Changed;

    public IReadOnlyList<ExclusionRule> Rules
    {
        get
        {
            lock (_gate)
            {
                return _rules;
            }
        }
    }

    public IReadOnlyList<string> Serialize() => Rules.Select(r => r.Serialize()).ToList();

    public void Load(IEnumerable<string> stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        Set(stored.Select(ExclusionRule.Parse).OfType<ExclusionRule>());
    }

    /// <summary>Adds a rule (duplicates ignored). Returns false when it was already there.</summary>
    public bool Add(ExclusionRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        lock (_gate)
        {
            if (_rules.Any(r => r.Kind == rule.Kind && r.Pattern.Equals(rule.Pattern, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        Set(Rules.Append(rule));
        return true;
    }

    public bool Remove(ExclusionRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var before = Rules;
        var after = before.Where(r => !(r.Kind == rule.Kind && r.Pattern.Equals(rule.Pattern, StringComparison.OrdinalIgnoreCase))).ToList();
        if (after.Count == before.Count)
        {
            return false;
        }

        Set(after);
        return true;
    }

    /// <summary>The rule that excludes this path, or null. Paths that cannot be canonicalised are never «excluded» here (the policy refuses them anyway).</summary>
    public ExclusionRule? Match(string? path)
    {
        var c = WindowsPath.Canonicalize(path);
        if (!c.Allowed || c.CanonicalPath is null)
        {
            return null;
        }

        var p = c.CanonicalPath;
        IReadOnlyList<(ExclusionRule Rule, Regex? Glob)> rules;
        lock (_gate)
        {
            rules = _compiled;
        }

        foreach (var (rule, glob) in rules)
        {
            var hit = rule.Kind switch
            {
                ExclusionKind.Path => WindowsPath.IsSameOrUnder(p, rule.Pattern),
                ExclusionKind.Extension => WindowsPath.GetExtension(p).Equals(rule.Pattern, StringComparison.OrdinalIgnoreCase),
                _ => GlobHit(p, glob!),
            };
            if (hit)
            {
                return rule;
            }
        }

        return null;
    }

    public bool IsExcluded(string? path) => Match(path) is not null;

    /// <summary>
    /// A rule that cannot be checked in time counts as a match (fail closed): the item is left alone, never touched
    /// because the check did not finish, and a scan never fails because of a rule.
    /// </summary>
    private static bool GlobHit(string p, Regex glob)
    {
        try
        {
            return glob.IsMatch(p) || IsUnderGlobMatch(p, glob);
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }

    private static bool IsUnderGlobMatch(string p, Regex glob)
    {
        // A wildcard that names a folder also covers what is inside it («**\node_modules» covers «…\node_modules\x.js»).
        for (var i = p.LastIndexOf('\\'); i > 2; i = p.LastIndexOf('\\', i - 1))
        {
            if (glob.IsMatch(p[..i]))
            {
                return true;
            }
        }

        return false;
    }

    private void Set(IEnumerable<ExclusionRule> rules)
    {
        var list = rules.ToList();
        var compiled = list.Select(r => (r, r.Kind == ExclusionKind.Glob ? ToRegex(r.Pattern) : null)).ToList();
        lock (_gate)
        {
            _rules = list;
            _compiled = compiled;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal static Regex ToRegex(string glob)
    {
        var sb = new StringBuilder("^");
        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];
            if (c == '*' && i + 1 < glob.Length && glob[i + 1] == '*')
            {
                sb.Append(".*");
                i++;
                if (i + 1 < glob.Length && glob[i + 1] == '\\')
                {
                    i++;
                    sb.Append(@"\\?");
                }
            }
            else if (c == '*')
            {
                sb.Append(@"[^\\]*");
            }
            else if (c == '?')
            {
                sb.Append(@"[^\\]");
            }
            else
            {
                sb.Append(Regex.Escape(c.ToString()));
            }
        }

        // A pattern without a drive matches anywhere («**\» implied in front).
        var body = sb.Append('$').ToString();
        if (!(glob.Length >= 2 && glob[1] == ':'))
        {
            body = @"^(?:.*\\)?" + body[1..];
        }

        // NonBacktracking: matching time grows only with the path's length, never explodes on a pattern with many
        // wildcards. The timeout stays as a last guard (handled in Match: fail closed).
        return new Regex(body, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(500));
    }
}
