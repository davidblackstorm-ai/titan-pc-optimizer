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

    /// <summary>Localized text for a reason/refusal code; unknown codes are shown verbatim (still meaningful in logs).</summary>
    public static string Reason(string code) => Loc.Has(Loc.Instance.Language, "reason." + code) ? Loc.T("reason." + code) : code;
}
