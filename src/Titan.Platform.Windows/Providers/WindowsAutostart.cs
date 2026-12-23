using Microsoft.Win32;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.SystemInfo;

namespace VoltMachyne.Titan.Platform.Windows.Providers;

/// <summary>
/// "Start with Windows" for TITAN only: one value in HKCU\Software\Microsoft\Windows\CurrentVersion\Run that starts
/// the app hidden in the notification area. Never HKLM, never a service or a scheduled task. The installer never
/// adds it; the uninstaller removes it.
/// </summary>
public sealed class WindowsAutostart : IAutostart
{
    public const string ValueName = "PC OPTIMIZER PRO TITAN";
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private readonly RegistryKey _root;
    private readonly string _key;
    private readonly string _exe;

    public WindowsAutostart(string exePath, RegistryKey? root = null, string key = RunKey)
    {
        _exe = exePath ?? throw new ArgumentNullException(nameof(exePath));
        _root = root ?? Registry.CurrentUser;
        _key = key;
    }

    public string Command => $"\"{_exe}\" --tray";

    public bool IsEnabled
    {
        get
        {
            using var k = _root.OpenSubKey(_key);
            return k?.GetValue(ValueName) is string v && v.Contains(_exe, StringComparison.OrdinalIgnoreCase);
        }
    }

    public FsResult SetEnabled(bool enabled)
    {
        try
        {
            using var k = _root.CreateSubKey(_key, writable: true);
            if (enabled)
            {
                k.SetValue(ValueName, Command, RegistryValueKind.String);
            }
            else
            {
                k.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            return enabled == IsEnabled ? FsResult.Ok : FsResult.Fail(ReasonCodes.IoError, "verify");
        }
        catch (UnauthorizedAccessException)
        {
            return FsResult.Fail(ReasonCodes.AccessDenied);
        }
        catch (System.Security.SecurityException)
        {
            return FsResult.Fail(ReasonCodes.AccessDenied);
        }
        catch (IOException)
        {
            return FsResult.Fail(ReasonCodes.IoError);
        }
    }
}
