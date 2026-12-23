using VoltMachyne.Titan.Core.Utilities;

namespace VoltMachyne.Titan.Core.SystemInfo;

public enum FindingSeverity
{
    Info,
    Attention,
    Problem,
}

/// <summary>A diagnosis with a stable id (localized by the UI), the measured evidence and an optional official tool.</summary>
public sealed record DoctorFinding(string Id, FindingSeverity Severity, string Evidence, ToolKind? SuggestedTool);

/// <summary>System Doctor: rule-based, read-only reasoning over measured data. No invented health scores.</summary>
public static class SystemDoctor
{
    public static IReadOnlyList<DoctorFinding> Diagnose(SystemSnapshot snapshot, IReadOnlyList<EventEntry> events, SecurityStatus? security)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(events);
        var list = new List<DoctorFinding>();
        var inv = System.Globalization.CultureInfo.InvariantCulture;

        foreach (var d in snapshot.Disks)
        {
            var freePct = d.TotalBytes <= 0 ? 100 : 100.0 * d.FreeBytes / d.TotalBytes;
            if (freePct < 5)
            {
                list.Add(new DoctorFinding("doctor.disk-critical", FindingSeverity.Problem, string.Format(inv, "{0} {1:F1}%", d.Name, freePct), d.IsSystem ? ToolKind.DiskCleanup : null));
            }
            else if (freePct < 15)
            {
                list.Add(new DoctorFinding("doctor.disk-low", FindingSeverity.Attention, string.Format(inv, "{0} {1:F1}%", d.Name, freePct), d.IsSystem ? ToolKind.DiskCleanup : null));
            }
        }

        if (snapshot.RamPercent >= 90)
        {
            list.Add(new DoctorFinding("doctor.ram-high", FindingSeverity.Attention, string.Format(inv, "{0:F0}%", snapshot.RamPercent), ToolKind.TaskManager));
        }

        if (snapshot.Uptime > TimeSpan.FromDays(14))
        {
            list.Add(new DoctorFinding("doctor.uptime-long", FindingSeverity.Info, string.Format(inv, "{0:F0}", snapshot.Uptime.TotalDays), null));
        }

        var unexpected = events.Count(e => e.Source.Contains("Kernel-Power", StringComparison.OrdinalIgnoreCase) && e.EventId == 41);
        if (unexpected > 0)
        {
            list.Add(new DoctorFinding("doctor.unexpected-shutdowns", FindingSeverity.Problem, unexpected.ToString(inv), ToolKind.ReliabilityMonitor));
        }

        var bsod = events.Count(e => e.Source.Contains("BugCheck", StringComparison.OrdinalIgnoreCase) || (e.Source.Contains("WER-SystemErrorReporting", StringComparison.OrdinalIgnoreCase) && e.EventId == 1001));
        if (bsod > 0)
        {
            list.Add(new DoctorFinding("doctor.bluescreens", FindingSeverity.Problem, bsod.ToString(inv), ToolKind.ReliabilityMonitor));
        }

        var disk = events.Count(e => (e.Source.Equals("disk", StringComparison.OrdinalIgnoreCase) && e.EventId is 7 or 51 or 153) || e.Source.Equals("Ntfs", StringComparison.OrdinalIgnoreCase) && e.EventId is 55 or 98);
        if (disk > 0)
        {
            list.Add(new DoctorFinding("doctor.disk-errors", FindingSeverity.Problem, disk.ToString(inv), ToolKind.EventViewer));
        }

        var appCrashes = events.Where(e => e.Source.Equals("Application Error", StringComparison.OrdinalIgnoreCase) && e.EventId == 1000).ToList();
        if (appCrashes.Count >= 5)
        {
            list.Add(new DoctorFinding("doctor.app-crashes", FindingSeverity.Attention, appCrashes.Count.ToString(inv), ToolKind.ReliabilityMonitor));
        }

        var svc = events.Count(e => e.Source.Equals("Service Control Manager", StringComparison.OrdinalIgnoreCase) && e.Level <= EventLevel.Error);
        if (svc >= 10)
        {
            list.Add(new DoctorFinding("doctor.service-errors", FindingSeverity.Info, svc.ToString(inv), ToolKind.EventViewer));
        }

        if (security is not null)
        {
            var avOff = security.Antivirus is { Count: > 0 } av && av.All(a => a.Enabled == false);
            if (avOff || security.DefenderAntivirusEnabled == false && (security.Antivirus is null || security.Antivirus.Count == 0))
            {
                list.Add(new DoctorFinding("doctor.antivirus-off", FindingSeverity.Problem, string.Empty, ToolKind.WindowsSecurity));
            }

            if (security.Firewall.Count > 0 && security.Firewall.Any(f => f.Enabled == false))
            {
                list.Add(new DoctorFinding("doctor.firewall-off", FindingSeverity.Attention, string.Join(", ", security.Firewall.Where(f => f.Enabled == false).Select(f => f.Name)), ToolKind.WindowsSecurity));
            }

            if (security.DefenderSignatureDate is { } sig && snapshot.TimestampUtc - sig > TimeSpan.FromDays(7))
            {
                list.Add(new DoctorFinding("doctor.signatures-old", FindingSeverity.Attention, sig.ToString("yyyy-MM-dd", inv), ToolKind.WindowsSecurity));
            }
        }

        if (list.Count == 0)
        {
            list.Add(new DoctorFinding("doctor.nothing-found", FindingSeverity.Info, string.Empty, null));
        }

        return list.OrderByDescending(f => f.Severity).ToList();
    }
}
