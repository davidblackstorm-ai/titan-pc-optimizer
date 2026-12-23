using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Presentation.Localization;

public static class Format
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    public static string Bytes(long bytes)
    {
        double v = Math.Max(0, bytes);
        var u = 0;
        while (v >= 1024 && u < Units.Length - 1)
        {
            v /= 1024;
            u++;
        }

        return u == 0 ? string.Format(Loc.Instance.Culture, "{0} {1}", (long)v, Units[u]) : string.Format(Loc.Instance.Culture, "{0:0.#} {1}", v, Units[u]);
    }

    public static string Rate(double? bytesPerSec) => bytesPerSec is null ? "—" : Bytes((long)bytesPerSec.Value) + "/s";

    public static string Percent(double? value) => value is null ? "—" : string.Format(Loc.Instance.Culture, "{0:0}%", value.Value);

    public static string Duration(TimeSpan t) =>
        t.TotalDays >= 1 ? Loc.F("fmt.days-hours", (int)t.TotalDays, t.Hours) : Loc.F("fmt.hours-minutes", (int)t.TotalHours, t.Minutes);

    public static string Signature(Core.SystemInfo.SignatureStatus s) => Loc.T("signature." + s.ToString().ToLowerInvariant());

    public static string Risk(RiskLevel r) => Loc.T("risk." + r.ToString().ToLowerInvariant());

    public static string Date(DateTimeOffset? d) => d is null ? "—" : d.Value.ToLocalTime().ToString("g", Loc.Instance.Culture);

    /// <summary>
    /// The «InstallDate» of a program as Windows stores it (yyyyMMdd, sometimes with dashes or slashes): shown as a date in the
    /// user's language, «—» when missing or not a date (never a guess).
    /// </summary>
    public static string InstallDate(string? raw)
    {
        var t = raw?.Trim() ?? string.Empty;
        string[] forms = ["yyyyMMdd", "yyyy-MM-dd", "yyyy/MM/dd", "M/d/yyyy", "d.M.yyyy"];
        return DateTime.TryParseExact(t, forms, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) && d.Year is > 1990 and < 2200
            ? d.ToString("d", Loc.Instance.Culture)
            : "—";
    }

    /// <summary>The same date as a sortable number (yyyyMMdd), 0 when missing.</summary>
    public static int InstallDateKey(string? raw)
    {
        var t = raw?.Trim() ?? string.Empty;
        string[] forms = ["yyyyMMdd", "yyyy-MM-dd", "yyyy/MM/dd", "M/d/yyyy", "d.M.yyyy"];
        return DateTime.TryParseExact(t, forms, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d.Year * 10000 + d.Month * 100 + d.Day : 0;
    }

    /// <summary>Localized text for a reason/refusal code; unknown codes are shown verbatim (still meaningful in logs).</summary>
    public static string Reason(string code) => Loc.Has(Loc.Instance.Language, "reason." + code) ? Loc.T("reason." + code) : code;
}
