namespace VoltMachyne.Titan.Core.Utilities;

/// <summary>Reads the program file out of a startup command line, for «Mostra dove si trova». Never runs anything.</summary>
public static class CommandLine
{
    /// <summary>
    /// The executable of <paramref name="command"/>: the quoted part when it starts with a quote, otherwise the text up to
    /// and including the first ".exe" (paths with spaces written without quotes), otherwise the first word.
    /// Environment variables (%ProgramFiles%…) are expanded. Null when nothing usable is there.
    /// </summary>
    public static string? ExecutableOf(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        var s = command.Trim();
        string exe;
        if (s[0] == '"')
        {
            var end = s.IndexOf('"', 1);
            exe = end < 0 ? s[1..] : s[1..end];
        }
        else
        {
            var at = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (at > 0 && (at + 4 == s.Length || s[at + 4] is ' ' or '\t' or ','))
            {
                exe = s[..(at + 4)];
            }
            else
            {
                var sp = s.IndexOfAny([' ', '\t', ',']);
                exe = sp < 0 ? s : s[..sp];
            }
        }

        exe = Environment.ExpandEnvironmentVariables(exe.Trim());
        return exe.Length == 0 || exe.IndexOfAny(['"', '\r', '\n', '\0']) >= 0 ? null : exe;
    }
}
