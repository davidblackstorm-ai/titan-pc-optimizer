namespace VoltMachyne.Titan.Core.SystemInfo;

public enum ProblemKind
{
    AppCrash,
    BlueScreen,
    UnexpectedShutdown,
    DiskError,
}

/// <summary>One kind of problem from one source in the last 30 days: how many times, first and last time.</summary>
public sealed record ProblemGroup(ProblemKind Kind, string Source, string? App, int Count, DateTimeOffset First, DateTimeOffset Last, string SampleMessage);

/// <summary>
/// Reads the Windows event logs Titan already collected (read only) and keeps four kinds of problem that matter to a user,
/// using the documented event IDs. Nothing is diagnosed beyond what the event says; the advice text is general.
/// </summary>
public static class ProblemTimeline
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(30);

    public static ProblemKind? Classify(EventEntry e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var src = e.Source ?? string.Empty;
        return (e.Log, src, e.EventId) switch
        {
            ("Application", "Application Error", 1000) => ProblemKind.AppCrash,
            ("Application", "Application Hang", 1002) => ProblemKind.AppCrash,
            ("System", "Microsoft-Windows-WER-SystemErrorReporting", 1001) => ProblemKind.BlueScreen,
            ("System", "BugCheck", 1001) => ProblemKind.BlueScreen,
            ("System", "Microsoft-Windows-Kernel-Power", 41) => ProblemKind.UnexpectedShutdown,
            ("System", "EventLog", 6008) => ProblemKind.UnexpectedShutdown,
            ("System", "disk", 7 or 11 or 51 or 153) => ProblemKind.DiskError,
            ("System", "Ntfs", 55 or 98 or 137) => ProblemKind.DiskError,
            ("System", "volmgr", 161) => ProblemKind.DiskError,
            _ => null,
        };
    }

    /// <summary>The program named in an «Application Error» message («Faulting application name: x.exe, …»), if any.</summary>
    public static string? AppOf(EventEntry e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var m = e.Message ?? string.Empty;
        var i = m.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (i < 0)
        {
            return null;
        }

        var start = m.LastIndexOfAny([' ', ':', '\\', '\t', '\n'], i) + 1;
        return m[start..(i + 4)];
    }

    public static IReadOnlyList<ProblemGroup> Build(IEnumerable<EventEntry> events, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(events);
        return events
            .Where(e => now - e.TimeUtc <= Window && e.TimeUtc <= now + TimeSpan.FromMinutes(5))
            .Select(e => (E: e, K: Classify(e)))
            .Where(x => x.K is not null)
            .GroupBy(x => (Kind: x.K!.Value, x.E.Source, App: x.K == ProblemKind.AppCrash ? AppOf(x.E)?.ToLowerInvariant() : null))
            .Select(g =>
            {
                var ordered = g.OrderBy(x => x.E.TimeUtc).ToList();
                var app = g.Key.Kind == ProblemKind.AppCrash ? AppOf(ordered[^1].E) : null;
                return new ProblemGroup(g.Key.Kind, g.Key.Source, app, ordered.Count, ordered[0].E.TimeUtc, ordered[^1].E.TimeUtc, ordered[^1].E.Message);
            })
            .OrderBy(g => g.Kind switch { ProblemKind.BlueScreen => 0, ProblemKind.DiskError => 1, ProblemKind.UnexpectedShutdown => 2, _ => 3 })
            .ThenByDescending(g => g.Last)
            .ToList();
    }
}
