using System.Diagnostics;
using System.Runtime.Versioning;
using VoltMachyne.Titan.Core.Resources;
using static VoltMachyne.Titan.Platform.Windows.Native.NativeMethods;

namespace VoltMachyne.Titan.Platform.Windows.Providers;

/// <summary>Detects fullscreen apps (shell notification state), running DAWs (process names) and battery power.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsActivityMonitor : IActivityMonitor
{
    /// <summary>Process names (without .exe) of common DAWs and audio hosts.</summary>
    public static readonly IReadOnlyList<string> DawProcessNames =
    [
        "Ableton Live 9 Suite", "Ableton Live 10 Suite", "Ableton Live 11 Suite", "Ableton Live 12 Suite", "Ableton Live 11 Standard", "Ableton Live 12 Standard",
        "Ableton Live 11 Lite", "Ableton Live 12 Lite", "Ableton Live 12 Intro", "Ableton Live 11 Intro", "Ableton Live 12 Trial", "Ableton Live 11 Trial",
        "FL64", "FL", "FL Studio", "reaper", "obs64", "obs32", "Element", "Cubase14", "Cubase13", "Cubase12", "Cubase11", "Nuendo13", "Nuendo12", "Studio One", "Bitwig Studio",
        "ProTools", "Reason", "Cakewalk", "Waveform", "Ardour", "Mixcraft", "Audition", "Studio One 7", "Studio One 6", "GarageBand",
    ];

    /// <summary>
    /// Product families matched by the start of the process name, so a new version (Cubase15, Nuendo14, Studio One 8, …)
    /// is still seen as a running DAW. A false match only pauses scans and keeps plugins in place: the safe side.
    /// </summary>
    public static readonly IReadOnlyList<string> DawFamilies =
    [
        "Ableton Live", "Cubase", "Nuendo", "Studio One", "Bitwig", "WaveLab", "Dorico", "Renoise", "Maschine", "Gig Performer",
        "Cantabile", "Tracktion", "Waveform", "Cakewalk", "Mixcraft", "ProTools", "Pro Tools", "Reason", "Ardour", "Reaper",
        "FL Studio", "Harrison Mixbus", "Mixbus", "Samplitude", "Sequoia", "Acid", "Vegas Pro", "Audition", "MainStage", "Logic",
        // Plugin hosts and editors that load VST/VST3/CLAP too.
        "Komplete Kontrol", "Kontakt", "Vienna Ensemble", "VST Live", "Audacity", "LMMS", "Carla", "Bidule", "MuLab",
        "Zrythm", "Cakewalk Sonar", "SONAR", "Unify", "Blue Cat", "Hosting AU", "Savihost", "VSTHost", "Ozone", "RX", "iZotope", "Melodyne",
        "SpectraLayers", "Serato", "Traktor", "VirtualDJ",
    ];

    /// <summary>
    /// Names that two different programs use: «Element» is both Kushview's plugin host and the Element (Matrix) chat app.
    /// For these the program's file and publisher decide; if they cannot be read it counts as a DAW (the safe side).
    /// </summary>
    private static readonly string[] SharedNames = ["Element"];

    private static readonly string[] NotAudioOrigins = ["element-desktop", "New Vector", "Element Matrix"];

    /// <summary>True for a known DAW or audio host process name (exact name or product family).</summary>
    /// <param name="processName">The process name without .exe.</param>
    /// <param name="origin">For a shared name: the program's path and publisher, or null if unknown.</param>
    public static bool IsDawProcess(string processName, Func<string?>? origin = null)
    {
        ArgumentNullException.ThrowIfNull(processName);
        if (SharedNames.Contains(processName, StringComparer.OrdinalIgnoreCase))
        {
            var where = origin?.Invoke();
            return where is null || !NotAudioOrigins.Any(o => where.Contains(o, StringComparison.OrdinalIgnoreCase));
        }

        // A family matches as a whole word: the name ends there or goes on with a digit, a space or punctuation
        // (Cubase15, Studio One 8, Vienna Ensemble Pro), never inside a longer word (Sonarr, Obsidian, Unifying).
        return DawProcessNames.Contains(processName, StringComparer.OrdinalIgnoreCase)
            || DawFamilies.Any(f => processName.StartsWith(f, StringComparison.OrdinalIgnoreCase)
                && (processName.Length == f.Length || !char.IsLetter(processName[f.Length])));
    }

    private DateTime _cacheTime = DateTime.MinValue;
    private PauseReason _cache;

    public PauseReason CurrentConditions()
    {
        if (DateTime.UtcNow - _cacheTime < TimeSpan.FromSeconds(3))
        {
            return _cache;
        }

        var r = PauseReason.None;
        if (IsFullscreen())
        {
            r |= PauseReason.Fullscreen;
        }

        if (RunningDaws().Count > 0)
        {
            r |= PauseReason.DawRunning;
        }

        if (GetSystemPowerStatus(out var s) && s.ACLineStatus == 0 && s.BatteryFlag != 128)
        {
            r |= PauseReason.OnBattery;
        }

        _cache = r;
        _cacheTime = DateTime.UtcNow;
        return r;
    }

    public static bool IsFullscreen() => SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4;

    private static string? OriginOf(Process p)
    {
        try
        {
            var m = p.MainModule;
            if (m is null)
            {
                return null;
            }

            var v = m.FileVersionInfo;
            return m.FileName + "|" + v.CompanyName + "|" + v.ProductName;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            return null; // another user's or protected process: counts as a DAW
        }
    }

    public static IReadOnlyList<string> RunningDaws()
    {
        var found = new List<string>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (IsDawProcess(p.ProcessName, () => OriginOf(p)))
                {
                    found.Add(p.ProcessName);
                }
            }
        }

        return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
