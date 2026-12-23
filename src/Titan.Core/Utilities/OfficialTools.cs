using System.Text.RegularExpressions;
using VoltMachyne.Titan.Core.SystemInfo;

namespace VoltMachyne.Titan.Core.Utilities;

public enum ToolKind
{
    DiskCleanup,
    SystemFileChecker,
    DismScanHealth,
    DismRestoreHealth,
    WindowsSecurity,
    SettingsPage,
    Uninstaller,
    WingetUpgrade,
    EventViewer,
    TaskManager,
    ReliabilityMonitor,
    ServicesConsole,
    ShowInFolder,
    ReportIssue,
}

/// <summary>A command the app is allowed to start. Only created by the <see cref="OfficialTools"/> whitelist.</summary>
public sealed record ToolCommand
{
    internal ToolCommand(ToolKind kind, string fileName, string arguments, bool elevated, bool shellExecute)
    {
        Kind = kind;
        FileName = fileName;
        Arguments = arguments;
        Elevated = elevated;
        ShellExecute = shellExecute;
    }

    public ToolKind Kind { get; }

    public string FileName { get; }

    public string Arguments { get; }

    /// <summary>Requests UAC for this single command only.</summary>
    public bool Elevated { get; }

    public bool ShellExecute { get; }

    public string Display => string.IsNullOrEmpty(Arguments) ? FileName : FileName + " " + Arguments;
}

public interface IToolLauncher
{
    /// <summary>Starts the command in a visible window; returns false if the user cancelled UAC or it failed to start.</summary>
    bool Launch(ToolCommand command);
}

/// <summary>Whitelist of official Windows tools. No silent switches are ever added.</summary>
public static partial class OfficialTools
{
    private static readonly HashSet<string> AllowedSettingsPages = new(StringComparer.OrdinalIgnoreCase)
    {
        "ms-settings:privacy", "ms-settings:privacy-general", "ms-settings:privacy-location", "ms-settings:privacy-webcam", "ms-settings:privacy-microphone",
        "ms-settings:privacy-feedback", "ms-settings:privacy-activityhistory", "ms-settings:appsfeatures", "ms-settings:startupapps", "ms-settings:storagesense",
        "ms-settings:windowsupdate", "ms-settings:network-status", "ms-settings:powersleep", "ms-settings:privacy-speechtyping", "ms-settings:privacy-diagnosticdata",
        "ms-settings:windowsdefender", "windowsdefender://threat", "windowsdefender://network", "windowsdefender://appbrowser",
    };

    [GeneratedRegex(@"^\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}$", RegexOptions.CultureInvariant)]
    private static partial Regex GuidRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.\-_+]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex WingetIdRegex();

    public static ToolCommand DiskCleanup() => new(ToolKind.DiskCleanup, "cleanmgr.exe", string.Empty, false, true);

    public static ToolCommand SystemFileChecker() => new(ToolKind.SystemFileChecker, "cmd.exe", "/k sfc /scannow", true, true);

    public static ToolCommand DismScanHealth() => new(ToolKind.DismScanHealth, "cmd.exe", "/k DISM /Online /Cleanup-Image /ScanHealth", true, true);

    /// <summary>Repairs the Windows image from Windows Update. Visible window, UAC for this one command.</summary>
    public static ToolCommand DismRestoreHealth() => new(ToolKind.DismRestoreHealth, "cmd.exe", "/k DISM /Online /Cleanup-Image /RestoreHealth", true, true);

    public static ToolCommand WindowsSecurity() => new(ToolKind.WindowsSecurity, "windowsdefender:", string.Empty, false, true);

    public static ToolCommand EventViewer() => new(ToolKind.EventViewer, "eventvwr.msc", string.Empty, false, true);

    public static ToolCommand TaskManager() => new(ToolKind.TaskManager, "taskmgr.exe", string.Empty, false, true);

    public static ToolCommand ReliabilityMonitor() => new(ToolKind.ReliabilityMonitor, "perfmon.exe", "/rel", false, true);

    /// <summary>Explorer with the item selected (read-only). Only a canonical local path without quotes is accepted.</summary>
    public static ToolCommand? ShowInFolder(string? path)
    {
        var c = Safeguard.WindowsPath.Canonicalize(path);
        if (!c.Allowed || c.CanonicalPath is null || c.CanonicalPath.IndexOfAny(['"', '\r', '\n']) >= 0)
        {
            return null;
        }

        return new ToolCommand(ToolKind.ShowInFolder, "explorer.exe", "/select,\"" + c.CanonicalPath + "\"", false, false);
    }

    /// <summary>The project's public issue page, opened in the user's browser. Nothing is sent by Titan itself.</summary>
    public const string IssuesUrl = "https://github.com/davidblackstorm-ai/titan-pc-optimizer/issues";

    public static ToolCommand ReportIssue() => new(ToolKind.ReportIssue, IssuesUrl, string.Empty, false, true);

    public static ToolCommand ServicesConsole() => new(ToolKind.ServicesConsole, "services.msc", string.Empty, false, true);

    public static ToolCommand? SettingsPage(string uri) =>
        AllowedSettingsPages.Contains(uri) ? new ToolCommand(ToolKind.SettingsPage, uri, string.Empty, false, true) : null;

    /// <summary>winget upgrade for ONE package, interactive and visible; the id is validated strictly.</summary>
    public static ToolCommand? WingetUpgrade(string packageId) =>
        WingetIdRegex().IsMatch(packageId)
            ? new ToolCommand(ToolKind.WingetUpgrade, "winget.exe", $"upgrade --id \"{packageId}\" --exact --interactive --accept-source-agreements", false, false)
            : null;

    /// <summary>
    /// The program's own uninstaller as registered in Windows. MSI products always go through msiexec /x
    /// with the product code (interactive). Quiet/silent switches are never added.
    /// </summary>
    /// <summary>
    /// Programs a forged «UninstallString» could use to run anything: never started as an uninstaller, wherever they are.
    /// </summary>
    private static readonly HashSet<string> NeverUninstallers = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe", "powershell.exe", "pwsh.exe", "powershell_ise.exe", "rundll32.exe", "mshta.exe", "reg.exe", "regedit.exe", "regsvr32.exe",
        "wscript.exe", "cscript.exe", "certutil.exe", "bitsadmin.exe", "schtasks.exe", "msbuild.exe", "installutil.exe", "wmic.exe",
        "forfiles.exe", "conhost.exe", "explorer.exe", "msiexec.exe", "bash.exe", "wsl.exe", "curl.exe", "taskkill.exe", "net.exe",
        "sc.exe", "takeown.exe", "icacls.exe", "cipher.exe", "format.com", "diskpart.exe", "bcdedit.exe", "vssadmin.exe", "wbadmin.exe",
        "msdt.exe", "control.exe", "hh.exe", "cmstp.exe", "odbcconf.exe", "regasm.exe", "regsvcs.exe", "pcalua.exe", "scriptrunner.exe",
    };

    /// <summary>Characters a shell would treat as extra commands; the argument text is cut before the first one.</summary>
    private static readonly char[] ShellMetacharacters = ['&', '|', '<', '>', '^', '%', '`', '\n', '\r', '\0'];

    /// <summary>
    /// The registered uninstaller of a program, checked strictly: MSI products go through msiexec /x {GUID} only; any other
    /// entry must name an .exe outside the Windows folder that is not a shell or script host; shell metacharacters end the
    /// arguments; it is never started with administrator rights by Titan (the uninstaller asks Windows itself if it needs them).
    /// The file's existence, folder and signature are checked by <see cref="CheckUninstaller"/> before the confirmation.
    /// </summary>
    public static ToolCommand? Uninstaller(string? uninstallString, string? productCode)
    {
        if (productCode is not null && GuidRegex().IsMatch(productCode))
        {
            return new ToolCommand(ToolKind.Uninstaller, "msiexec.exe", "/x " + productCode, false, false);
        }

        if (string.IsNullOrWhiteSpace(uninstallString))
        {
            return null;
        }

        var (exe, args) = SplitCommandLine(uninstallString.Trim());
        if (exe is null)
        {
            return null;
        }

        var name = Path.GetFileName(exe.Replace('/', '\\'));
        if (name.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            var m = Regex.Match(args, @"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            return m.Success ? new ToolCommand(ToolKind.Uninstaller, "msiexec.exe", "/x " + m.Value, false, false) : null;
        }

        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || NeverUninstallers.Contains(name) || exe.IndexOfAny(ShellMetacharacters) >= 0)
        {
            return null;
        }

        var canonical = Safeguard.WindowsPath.Canonicalize(exe);
        if (!canonical.Allowed || canonical.CanonicalPath is null || IsUnderWindowsFolder(canonical.CanonicalPath))
        {
            return null;
        }

        var cut = args.IndexOfAny(ShellMetacharacters);
        if (cut >= 0)
        {
            args = args[..cut].TrimEnd();
        }

        // Started through the Windows shell (no «runas»): an uninstaller that needs administrator rights gets Windows'
        // own UAC prompt for itself only; TITAN never asks for elevation. Shell tricks are already refused above.
        return new ToolCommand(ToolKind.Uninstaller, canonical.CanonicalPath, args, false, true);
    }

    private static bool IsUnderWindowsFolder(string path)
    {
        var win = Environment.GetEnvironmentVariable("SystemRoot");
        win = string.IsNullOrEmpty(win) ? @"C:\Windows" : win.TrimEnd('\\');
        return path.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(@"C:\Windows\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Second check, with the real file: the uninstaller must exist and either be inside a Program Files folder, the user's
    /// own programs folder (%LOCALAPPDATA%\Programs) or carry a valid Authenticode signature. Returns the reason code when refused.
    /// </summary>
    public static string? CheckUninstaller(ToolCommand command, Safeguard.KnownLocations locations, Func<string, bool> fileExists, Func<string, SignatureInfo> verify, out string? publisher)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(locations);
        ArgumentNullException.ThrowIfNull(fileExists);
        ArgumentNullException.ThrowIfNull(verify);
        publisher = null;
        if (command.Kind != ToolKind.Uninstaller)
        {
            return "uninstall.not-an-uninstaller";
        }

        if (command.FileName.Equals("msiexec.exe", StringComparison.Ordinal))
        {
            publisher = "Microsoft Windows Installer";
            return null;
        }

        if (!fileExists(command.FileName))
        {
            return "uninstall.missing-file";
        }

        var sig = verify(command.FileName);
        if (sig.Status == SignatureStatus.Valid)
        {
            publisher = sig.Signer;
            return null;
        }

        var roots = locations.ProgramFiles.Append(Path.Combine(locations.LocalAppData, "Programs"));
        return roots.Any(r => command.FileName.StartsWith(r.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) ? null : "uninstall.untrusted-location";
    }

    /// <summary>Splits "\"C:\x y\u.exe\" /a" or "C:\x y\u.exe /a" into executable and arguments.</summary>
    public static (string? Exe, string Args) SplitCommandLine(string cmd)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        if (cmd.StartsWith('"'))
        {
            var end = cmd.IndexOf('"', 1);
            return end < 0 ? (null, string.Empty) : (cmd[1..end], cmd[(end + 1)..].Trim());
        }

        // ".exe" only counts at the end of a word: "C:\Tools\viewer.exe.d\uninstall.exe /x" is uninstall.exe, not viewer.exe.
        var m = Regex.Match(cmd, @"\.exe(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if (m.Success)
        {
            var exeEnd = m.Index + 4;
            return (cmd[..exeEnd], cmd[exeEnd..].Trim());
        }

        var sp = cmd.IndexOf(' ', StringComparison.Ordinal);
        return sp < 0 ? (cmd, string.Empty) : (cmd[..sp], cmd[(sp + 1)..].Trim());
    }
}
