using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Runtime.Versioning;
using System.ServiceProcess;
using Microsoft.Win32;
using VoltMachyne.Titan.Core.SystemInfo;

namespace VoltMachyne.Titan.Platform.Windows.Providers;

[SupportedOSPlatform("windows")]
public sealed class WindowsProcessProvider : IProcessProvider
{
    public IReadOnlyList<ProcessEntry> List()
    {
        var list = new List<ProcessEntry>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                string? path = null;
                string? desc = null;
                long ws = 0;
                try
                {
                    ws = p.WorkingSet64;
                    path = p.MainModule?.FileName;
                    desc = p.MainModule?.FileVersionInfo.FileDescription;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // Protected or exited process: shown without details.
                }

                list.Add(new ProcessEntry(p.Id, p.ProcessName, ws, path, desc));
            }
        }

        return list.OrderByDescending(x => x.WorkingSetBytes).ToList();
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsServiceInventory : IServiceInventory
{
    public IReadOnlyList<ServiceEntry> List()
    {
        var list = new List<ServiceEntry>();
        foreach (var s in ServiceController.GetServices())
        {
            using (s)
            {
                string start;
                try
                {
                    start = s.StartType.ToString();
                }
                catch (InvalidOperationException)
                {
                    start = "?";
                }

                list.Add(new ServiceEntry(s.ServiceName, s.DisplayName, s.Status.ToString(), start));
            }
        }

        return list.OrderBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

/// <summary>Read-only Event Log queries (critical and error levels).</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsEventLogReader : IEventLogReader
{
    public IReadOnlyList<EventEntry> ReadRecent(string log, TimeSpan window, int max)
    {
        var ms = (long)window.TotalMilliseconds;
        var query = new EventLogQuery(log, PathType.LogName, $"*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= {ms.ToString(CultureInfo.InvariantCulture)}]]]")
        {
            ReverseDirection = true,
        };
        var list = new List<EventEntry>();
        try
        {
            using var reader = new EventLogReader(query);
            for (var e = reader.ReadEvent(); e is not null && list.Count < max; e = reader.ReadEvent())
            {
                using (e)
                {
                    string msg;
                    try
                    {
                        msg = e.FormatDescription() ?? string.Empty;
                    }
                    catch (EventLogException)
                    {
                        msg = string.Empty;
                    }

                    if (msg.Length > 600)
                    {
                        msg = msg[..600] + "…";
                    }

                    list.Add(new EventEntry(e.TimeCreated?.ToUniversalTime() ?? DateTime.UtcNow, log, (VoltMachyne.Titan.Core.SystemInfo.EventLevel)(e.Level ?? 2), e.ProviderName ?? string.Empty, e.Id, msg));
                }
            }
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException)
        {
            // Log missing or not readable without admin rights.
        }

        return list;
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsUninstallInventory : IUninstallInventory
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    public IReadOnlyList<InstalledProgram> List()
    {
        var list = new List<InstalledProgram>();
        Read(RegistryHive.LocalMachine, RegistryView.Registry64, StartupScope.AllUsers, list);
        Read(RegistryHive.LocalMachine, RegistryView.Registry32, StartupScope.AllUsers, list);
        Read(RegistryHive.CurrentUser, RegistryView.Default, StartupScope.CurrentUser, list);
        return list
            .Where(p => !p.IsSystemComponent)
            .GroupBy(p => (p.Name, p.Version), new NameVersionComparer())
            .Select(g => g.First())
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static void Read(RegistryHive hive, RegistryView view, StartupScope scope, List<InstalledProgram> list)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var k = root.OpenSubKey(Key);
            foreach (var sub in k?.GetSubKeyNames() ?? [])
            {
                using var p = k!.OpenSubKey(sub);
                var name = p?.GetValue("DisplayName") as string;
                if (p is null || string.IsNullOrWhiteSpace(name) || p.GetValue("ParentKeyName") is not null)
                {
                    continue;
                }

                var isMsi = p.GetValue("WindowsInstaller") is int wi && wi == 1;
                var size = p.GetValue("EstimatedSize") is int kb ? kb * 1024L : (long?)null;
                list.Add(new InstalledProgram(
                    $"{hive}|{view}|{sub}",
                    name.Trim(),
                    p.GetValue("Publisher") as string,
                    p.GetValue("DisplayVersion") as string,
                    p.GetValue("InstallDate") as string,
                    size,
                    p.GetValue("UninstallString") as string,
                    isMsi && sub.StartsWith('{') ? sub : null,
                    scope,
                    p.GetValue("SystemComponent") is int sc && sc == 1,
                    (p.GetValue("InstallLocation") as string)?.Trim().Trim('"')));
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }
    }

    private sealed class NameVersionComparer : IEqualityComparer<(string Name, string? Version)>
    {
        public bool Equals((string Name, string? Version) x, (string Name, string? Version) y) =>
            string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase) && string.Equals(x.Version, y.Version, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Name, string? Version) obj) => StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name);
    }
}
