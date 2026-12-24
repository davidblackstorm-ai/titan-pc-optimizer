using System.Runtime.Versioning;
using Microsoft.Win32;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.SystemInfo;

namespace VoltMachyne.Titan.Platform.Windows.Providers;

/// <summary>
/// Startup entries from the Run keys and Startup folders. Toggling uses the same StartupApproved values
/// as Task Manager (fully reversible, the original entry is never deleted). Only current-user entries can
/// be toggled; machine-wide entries need admin rights and stay read-only. Security software is never toggled.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsStartupProvider : IStartupProvider
{
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string ApprovedRun = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    internal const string ApprovedRun32 = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
    internal const string ApprovedFolder = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    /// <summary>TITAN's own key: the StartupApproved bytes an entry had before TITAN switched it off, to put back exactly.</summary>
    internal const string BeforeKey = @"Software\VoltMachyne\Titan\StartupBefore";
    private const string WasAbsent = "absent";

    private static readonly string[] CriticalMarkers =
    [
        "SecurityHealth", "Windows Defender", "MsMpEng", "WindowsDefender", "Antivirus", "Malwarebytes", "Avast", "AVG", "Kaspersky", "ESET", "Bitdefender",
        "Norton", "McAfee", "Sophos", "Trend Micro", "F-Secure", "egui", "ctfmon", "RtkAudUService", "Realtek", "Waves MaxxAudio", "igfx", "AMD", "NVIDIA", "OneDrive",
    ];

    private readonly RegistryKey _hkcu;
    private readonly string? _userStartupFolder;
    private readonly string? _taskFolder;

    public WindowsStartupProvider()
        : this(Registry.CurrentUser, Environment.GetFolderPath(Environment.SpecialFolder.Startup), "\\")
    {
    }

    /// <summary>Test seam: a private HKCU-like root and startup folder; <paramref name="taskFolder"/> null reads no scheduled task.</summary>
    internal WindowsStartupProvider(RegistryKey hkcuRoot, string? userStartupFolder, string? taskFolder = null)
    {
        _hkcu = hkcuRoot;
        _userStartupFolder = userStartupFolder;
        _taskFolder = taskFolder;
    }

    public IReadOnlyList<StartupItem> List()
    {
        var list = new List<StartupItem>();
        ReadRun(_hkcu, RunKey, ApprovedRun, StartupScope.CurrentUser, "HKCU\\Run", list);
        if (ReferenceEquals(_hkcu, Registry.CurrentUser))
        {
            ReadRun(Registry.LocalMachine, RunKey, ApprovedRun, StartupScope.AllUsers, "HKLM\\Run", list);

            // 32-bit entries: Task Manager records their state under StartupApproved\Run32, not \Run.
            ReadRun(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", ApprovedRun32, StartupScope.AllUsers, "HKLM\\Run (32-bit)", list);
            ReadFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), StartupScope.AllUsers, list);
        }

        ReadFolder(_userStartupFolder, StartupScope.CurrentUser, list);
        if (_taskFolder is not null)
        {
            LogonTasks.Read(_taskFolder, list);
        }

        return list;
    }

    public FsResult SetEnabled(string itemId, bool enabled)
    {
        var item = List().FirstOrDefault(i => i.Id == itemId);
        if (item is null)
        {
            return FsResult.Fail(ReasonCodes.NotFound);
        }

        if (!item.CanToggle)
        {
            return FsResult.Fail(item.NotToggleableReasonCode ?? "startup.not-toggleable");
        }

        if (item.Kind == "task")
        {
            // The task's own «Attivata» switch, as in Task Scheduler: the task and its schedule are never deleted or changed.
            return LogonTasks.SetEnabled(item.Id[LogonTasks.IdPrefix.Length..], enabled);
        }

        var keyPath = item.Kind == "folder" ? ApprovedFolder : ApprovedRun;
        using var k = _hkcu.CreateSubKey(keyPath, writable: true);
        using var before = _hkcu.CreateSubKey(BeforeKey + "\\" + (item.Kind == "folder" ? "StartupFolder" : "Run"), writable: true);
        if (!enabled)
        {
            // What the entry had before (often nothing at all) is kept, so switching it on again puts back exactly that.
            if (before.GetValue(item.Name) is null)
            {
                if (k.GetValue(item.Name) is byte[] old)
                {
                    before.SetValue(item.Name, old, RegistryValueKind.Binary);
                }
                else
                {
                    before.SetValue(item.Name, WasAbsent, RegistryValueKind.String);
                }
            }

            var off = new byte[12];
            off[0] = 0x03; // the value Task Manager writes for «Disattivato», with the time it was switched off
            BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(off, 4);
            k.SetValue(item.Name, off, RegistryValueKind.Binary);
            return FsResult.Ok;
        }

        switch (before.GetValue(item.Name))
        {
            case byte[] old when old.Length > 0 && (old[0] & 0x01) == 0:
                k.SetValue(item.Name, old, RegistryValueKind.Binary);
                break;
            case WasAbsent:
                k.DeleteValue(item.Name, throwOnMissingValue: false);
                break;
            default:
                k.SetValue(item.Name, new byte[12] { 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary); // as Task Manager
                break;
        }

        before.DeleteValue(item.Name, throwOnMissingValue: false);
        return FsResult.Ok;
    }

    internal static bool IsCritical(string name, string command) =>
        CriticalMarkers.Any(m => name.Contains(m, StringComparison.OrdinalIgnoreCase) || command.Contains(m, StringComparison.OrdinalIgnoreCase))
        || VoltMachyne.Titan.Core.Safeguard.ProtectionPolicy.IsAudioStartupEntry(name, command);

    private static void ReadRun(RegistryKey hive, string path, string approvedPath, StartupScope scope, string location, List<StartupItem> list)
    {
        try
        {
            using var k = hive.OpenSubKey(path);
            using var approved = hive.OpenSubKey(approvedPath);
            foreach (var name in k?.GetValueNames() ?? [])
            {
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                var cmd = k!.GetValue(name)?.ToString() ?? string.Empty;
                var enabled = IsApproved(approved, name);
                var (can, why) = Toggleable(scope, name, cmd);
                list.Add(new StartupItem($"{location}|{name}", name, cmd, location, scope, enabled, can, why, "run"));
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // Unreadable hive: skipped.
        }
    }

    private void ReadFolder(string? folder, StartupScope scope, List<StartupItem> list)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return;
        }

        using var approved = (scope == StartupScope.CurrentUser ? _hkcu : Registry.LocalMachine).OpenSubKey(ApprovedFolder);
        foreach (var f in Directory.EnumerateFiles(folder))
        {
            var name = Path.GetFileName(f);
            if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var (can, why) = Toggleable(scope, name, f);
            list.Add(new StartupItem($"folder|{scope}|{name}", name, f, scope == StartupScope.CurrentUser ? "shell:startup" : "shell:common startup", scope, IsApproved(approved, name), can, why, "folder"));
        }
    }

    private static (bool, string?) Toggleable(StartupScope scope, string name, string cmd)
    {
        if (scope == StartupScope.AllUsers)
        {
            return (false, "startup.requires-admin");
        }

        return IsCritical(name, cmd) ? (false, "startup.critical") : (true, null);
    }

    private static bool IsApproved(RegistryKey? approved, string name) =>
        approved?.GetValue(name) is not byte[] b || b.Length == 0 || (b[0] & 0x01) == 0;
}

/// <summary>
/// Scheduled tasks that start when someone signs in (or when Windows starts), outside Windows' own «\\Microsoft» folder.
/// Read with Task Scheduler's own COM interface; the only change ever made is the task's «Enabled» switch, which Task
/// Scheduler shows and restores exactly. Tasks of other accounts or of the system need admin rights: read-only.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class LogonTasks
{
    internal const string IdPrefix = "task|";
    private const int TriggerBoot = 8;
    private const int TriggerLogon = 9;

    internal static void Read(string folder, List<StartupItem> list)
    {
        object? service = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null)
            {
                return;
            }

            service = Activator.CreateInstance(type);
            dynamic svc = service!;
            svc.Connect();
            var me = Environment.UserDomainName + "\\" + Environment.UserName;
            Walk(svc.GetFolder(folder), me, list, 0);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or FileNotFoundException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            // Task Scheduler not reachable: the other startup entries are still listed.
        }
        finally
        {
            if (service is not null && System.Runtime.InteropServices.Marshal.IsComObject(service))
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(service);
            }
        }
    }

    private static void Walk(dynamic folder, string me, List<StartupItem> list, int depth)
    {
        string path = folder.Path;
        if (depth > 8 || path.StartsWith("\\Microsoft", StringComparison.OrdinalIgnoreCase))
        {
            return; // Windows' own tasks are never listed (nor changed)
        }

        foreach (dynamic t in folder.GetTasks(1 /* TASK_ENUM_HIDDEN */))
        {
            try
            {
                Add(t, me, list);
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                // One unreadable task: skipped.
            }
        }

        foreach (dynamic sub in folder.GetFolders(0))
        {
            try
            {
                Walk(sub, me, list, depth + 1);
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static void Add(dynamic t, string me, List<StartupItem> list)
    {
        dynamic def = t.Definition;
        var atLogon = false;
        foreach (dynamic trig in def.Triggers)
        {
            int kind = trig.Type;
            atLogon |= kind is TriggerLogon or TriggerBoot;
        }

        if (!atLogon)
        {
            return;
        }

        var command = string.Empty;
        foreach (dynamic a in def.Actions)
        {
            if ((int)a.Type == 0 /* TASK_ACTION_EXEC */)
            {
                string p = a.Path ?? string.Empty;
                string args = a.Arguments ?? string.Empty;
                command = (p.Contains(' ', StringComparison.Ordinal) ? "\"" + p + "\"" : p) + (args.Length > 0 ? " " + args : string.Empty);
                break;
            }
        }

        string name = t.Name;
        string taskPath = t.Path;
        string user = def.Principal.UserId ?? string.Empty;
        var mine = user.Length > 0 && (user.Equals(me, StringComparison.OrdinalIgnoreCase) || user.Equals(Environment.UserName, StringComparison.OrdinalIgnoreCase));
        var scope = mine ? StartupScope.CurrentUser : StartupScope.AllUsers;
        var (can, why) = !mine ? (false, "startup.requires-admin")
            : WindowsStartupProvider.IsCritical(name, command) ? (false, "startup.critical")
            : (true, (string?)null);
        list.Add(new StartupItem(IdPrefix + taskPath, name, command, "Task Scheduler " + taskPath, scope, (bool)t.Enabled, can, why, "task"));
    }

    internal static FsResult SetEnabled(string taskPath, bool enabled)
    {
        object? service = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null)
            {
                return FsResult.Fail(ReasonCodes.NotFound);
            }

            service = Activator.CreateInstance(type);
            dynamic svc = service!;
            svc.Connect();
            var cut = taskPath.LastIndexOf('\\');
            dynamic folder = svc.GetFolder(cut <= 0 ? "\\" : taskPath[..cut]);
            dynamic task = folder.GetTask(taskPath[(cut + 1)..]);
            task.Enabled = enabled;
            return (bool)task.Enabled == enabled ? FsResult.Ok : FsResult.Fail("startup.requires-admin");
        }
        catch (UnauthorizedAccessException)
        {
            return FsResult.Fail("startup.requires-admin");
        }
        catch (System.Runtime.InteropServices.COMException ex) when ((uint)ex.HResult == 0x80070005)
        {
            return FsResult.Fail("startup.requires-admin");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return FsResult.Fail(ReasonCodes.NotFound);
        }
        finally
        {
            if (service is not null && System.Runtime.InteropServices.Marshal.IsComObject(service))
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(service);
            }
        }
    }
}
