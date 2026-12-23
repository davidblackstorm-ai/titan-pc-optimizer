using VoltMachyne.Titan.Core.SystemInfo;
using Xunit;

namespace VoltMachyne.Titan.Core.Tests;

public sealed class ProblemTimelineTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static EventEntry E(int daysAgo, string log, string src, int id, string msg = "") =>
        new(Now.AddDays(-daysAgo), log, EventLevel.Error, src, id, msg);

    [Fact]
    public void Problems_are_grouped_by_kind_and_program_within_30_days()
    {
        var ev = new[]
        {
            E(1, "Application", "Application Error", 1000, "Faulting application name: Live.exe, version: 12.1"),
            E(3, "Application", "Application Error", 1000, "Faulting application name: live.exe, version: 12.1"),
            E(2, "Application", "Application Error", 1000, "Faulting application name: chat.exe, version 1"),
            E(5, "System", "Microsoft-Windows-WER-SystemErrorReporting", 1001, "The computer has rebooted from a bugcheck."),
            E(6, "System", "Microsoft-Windows-Kernel-Power", 41),
            E(6, "System", "EventLog", 6008),
            E(4, "System", "disk", 7, "The device has a bad block."),
            E(40, "System", "disk", 7), // older than 30 days
            E(1, "System", "Service Control Manager", 7036), // not a problem
        };

        var g = ProblemTimeline.Build(ev, Now);

        Assert.Equal(ProblemKind.BlueScreen, g[0].Kind);
        Assert.Equal(ProblemKind.DiskError, g[1].Kind);
        Assert.Equal(1, g[1].Count);
        var live = g.Single(x => x.Kind == ProblemKind.AppCrash && x.App!.Equals("Live.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, live.Count);
        Assert.Single(g, x => x.App == "chat.exe");
        Assert.Equal(2, g.Count(x => x.Kind == ProblemKind.UnexpectedShutdown));
        Assert.DoesNotContain(g, x => x.Source == "Service Control Manager");
    }

    [Fact]
    public void No_events_means_no_problems_not_a_guess() => Assert.Empty(ProblemTimeline.Build([], Now));
}
