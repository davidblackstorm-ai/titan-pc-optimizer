namespace VoltMachyne.Titan.Platform.Windows.Native;

internal static class Win32Path
{
    /// <summary>Extended-length form for Win32 calls (long paths). Input must be canonical "C:\...".</summary>
    public static string Extended(string canonical) => @"\\?\" + canonical;

    /// <summary>Expands 8.3 short names (e.g. C:\Users\MARIOR~1) to long names. Returns the input if the path does not exist.</summary>
    public static string ToLongPath(string path)
    {
        var buf = new char[33_000];
        var n = NativeMethods.GetLongPathName(path, buf, (uint)buf.Length);
        return n == 0 || n >= buf.Length ? path : new string(buf, 0, (int)n);
    }

    /// <summary>Converts a final path returned by GetFinalPathNameByHandle to canonical DOS form, or null for non-DOS paths.</summary>
    public static string? FromFinal(string final)
    {
        if (final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var p = final.StartsWith(@"\\?\", StringComparison.Ordinal) ? final[4..] : final;
        return p.Length >= 3 && p[1] == ':' ? char.ToUpperInvariant(p[0]) + p[1..] : null;
    }
}
