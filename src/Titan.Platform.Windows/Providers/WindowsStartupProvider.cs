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

    private static readonly string[] CriticalMarkers =
    [
        "SecurityHealth", "Windows Defender", "MsMpEng", "WindowsDefender", "Antivirus", "Malwarebytes", "Avast", "AVG", "Kaspersky", "ESET", "Bitdefender",
        "Norton", "McAfee", "Sophos", "Trend Micro", "F-Secure", "egui", "ctfmon", "RtkAudUService", "Realtek", "Waves MaxxAudio", "igfx", "AMD", "NVIDIA", "OneDrive",
    ];

    private readonly RegistryKey _hkcu;
    private readonly string? _userStartupFolder;

    public WindowsStartupProvider()
        : this(Registry.CurrentUser, Environment.GetFolderPath(Environment.SpecialFolder.Startup))
    {
    }

    /// <summary>Test seam: a private HKCU-like root and startup folder.</summary>
    internal WindowsStartupProvider(RegistryKey hkcuRoot, string? userStartupFolder)
    {
        _hkcu = hkcuRoot;
        _userStartupFolder = userStartupFolder;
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

        var keyPath = item.Kind == "folder" ? ApprovedFolder : ApprovedRun;
        using var k = _hkcu.CreateSubKey(keyPath, writable: true);
        var value = new byte[12];
        value[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled)
        {
            BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(value, 4);
        }

        k.SetValue(item.Name, value, RegistryValueKind.Binary);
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
