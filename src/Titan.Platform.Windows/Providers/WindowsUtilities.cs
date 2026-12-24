using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Core.Updates;
using VoltMachyne.Titan.Core.Utilities;
using VoltMachyne.Titan.Platform.Windows.Native;

namespace VoltMachyne.Titan.Platform.Windows.Providers;

/// <summary>File Lock Inspector via the documented Restart Manager API (read-only: it never closes anything).</summary>
[SupportedOSPlatform("windows")]
public sealed class RestartManagerLockInspector : IFileLockInspector
{
    public IReadOnlyList<LockingProcess>? WhoLocks(string path)
    {
        var key = Guid.NewGuid().ToString("N");
        if (RmStartSession(out var handle, 0, key) != 0)
        {
            return null; // the check could not be done: never reported as "not in use"
        }

        try
        {
            if (RmRegisterResources(handle, 1, [path], 0, IntPtr.Zero, 0, null) != 0)
            {
                return null;
            }

            RM_PROCESS_INFO[]? info = null;
            for (var attempt = 0; attempt < 4; attempt++) // ERROR_MORE_DATA again: a program started using it meanwhile
            {
                uint count = info is null ? 0u : (uint)info.Length, reasons = 0;
                var rc = RmGetList(handle, out var needed, ref count, info, ref reasons);
                if (rc == 0)
                {
                    return info is null ? [] : info.Take((int)count).Select(i => new LockingProcess(i.Process.dwProcessId, i.strAppName, i.ApplicationType.ToString())).ToList();
                }

                if (rc != 234)
                {
                    return null;
                }

                info = new RM_PROCESS_INFO[needed + 2];
            }

            return null;
        }
        finally
        {
            RmEndSession(handle);
        }
    }

#pragma warning disable CA1707, IDE1006, CA1051, CA1815, SYSLIB1054, CA2101, CA1008, CA1028
    private enum RM_APP_TYPE
    {
        Unknown = 0,
        MainWindow = 1,
        OtherWindow = 2,
        Service = 3,
        Explorer = 4,
        Console = 5,
        Critical = 1000,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string strServiceShortName;
        public RM_APP_TYPE ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint handle, int flags, string key);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint handle);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint handle, uint nFiles, string[] files, uint nApps, IntPtr apps, uint nServices, string[]? services);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint handle, out uint needed, ref uint count, [In, Out] RM_PROCESS_INFO[]? info, ref uint rebootReasons);
#pragma warning restore CA1707, IDE1006, CA1051, CA1815, SYSLIB1054, CA2101, CA1008, CA1028
}

/// <summary>Read-only privacy indicators from the registry; changes are made by the user in Windows Settings.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPrivacyInspector : IPrivacyInspector
{
    /// <summary>Device switch off → off; otherwise the user's own value; neither known → unknown.</summary>
    internal static bool? CombineConsent(string? device, string? user)
    {
        if (device is not null && device.Equals("Deny", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var v = user ?? device;
        return v is null ? null : v.Equals("Allow", StringComparison.OrdinalIgnoreCase);
    }

    public IReadOnlyList<PrivacySetting> Read()
    {
        static object? Get(string key, string name) => Registry.GetValue(key, name, null);

        static bool? Consent(string cap)
        {
            // The device-wide switch (HKLM) wins: when it is off, nothing on this PC can use it, whatever the user value says.
            var device = Get(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\" + cap, "Value") as string;
            var user = Get(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\" + cap, "Value") as string;
            return CombineConsent(device, user);
        }

        var ad = Get(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled");
        var tailored = Get(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled");
        var telemetry = Get(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry")
            ?? Get(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection", "AllowTelemetry");
        var activity = Get(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities");
        return
        [
            new PrivacySetting("privacy.advertising-id", ad is int a ? a == 1 : null, "ms-settings:privacy-general"),
            new PrivacySetting("privacy.tailored-experiences", tailored is int t ? t == 1 : null, "ms-settings:privacy-feedback"),
            new PrivacySetting("privacy.optional-diagnostic-data", telemetry is int d ? d >= 3 : null, "ms-settings:privacy-diagnosticdata"),
            new PrivacySetting("privacy.activity-history", activity is int h ? h == 1 : null, "ms-settings:privacy-activityhistory"),
            new PrivacySetting("privacy.location", Consent("location"), "ms-settings:privacy-location"),
            new PrivacySetting("privacy.camera", Consent("webcam"), "ms-settings:privacy-webcam"),
            new PrivacySetting("privacy.microphone", Consent("microphone"), "ms-settings:privacy-microphone"),
        ];
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsRecycleBin : IRecycleBin
{
    public (long Bytes, long Items)? Query()
    {
        var info = new NativeMethods.SHQUERYRBINFO { Size = Marshal.SizeOf<NativeMethods.SHQUERYRBINFO>() };
        return NativeMethods.SHQueryRecycleBin(null, ref info) == 0 ? (info.SizeBytes, info.NumItems) : null;
    }

    /// <summary>Official shell API; Windows shows its own confirmation dialog.</summary>
    public FsResult Empty()
    {
        var rc = NativeMethods.SHEmptyRecycleBin(IntPtr.Zero, null, 0);
        return rc == 0 || rc == unchecked((int)0x8000FFFF) ? FsResult.Ok : FsResult.Fail(ReasonCodes.IoError, rc.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}

/// <summary>Starts only whitelisted <see cref="ToolCommand"/>s, visibly. UAC is requested for that single command when needed.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsToolLauncher : IToolLauncher
{
    public bool Launch(ToolCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var psi = new ProcessStartInfo(command.FileName, command.Arguments)
        {
            UseShellExecute = command.ShellExecute || command.Elevated,
            Verb = command.Elevated ? "runas" : string.Empty,
        };
        try
        {
            using var p = Process.Start(psi);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return false; // user cancelled UAC
        }
        catch (Win32Exception)
        {
            return false;
        }
    }
}

/// <summary>
/// «Apri» with the file's usual app (documents, pictures, music; never programs or scripts, refused again here) and
/// «Mostra nella cartella» with File Explorer (the file is selected, nothing is opened or run).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsShellLauncher : VoltMachyne.Titan.Core.Items.IShellLauncher
{
    public bool Open(string canonicalPath)
    {
        var c = WindowsPath.Canonicalize(canonicalPath);
        if (!c.Allowed || c.CanonicalPath is null || !VoltMachyne.Titan.Core.Items.ItemActions.IsOpenable(c.CanonicalPath) || !File.Exists(c.CanonicalPath))
        {
            return false;
        }

        return Start(new ProcessStartInfo(c.CanonicalPath) { UseShellExecute = true });
    }

    public bool Reveal(string canonicalPath)
    {
        var c = WindowsPath.Canonicalize(canonicalPath);
        if (!c.Allowed || c.CanonicalPath is null)
        {
            return false;
        }

        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var args = File.Exists(c.CanonicalPath) || Directory.Exists(c.CanonicalPath) ? "/select,\"" + c.CanonicalPath + "\"" : "\"" + Path.GetDirectoryName(c.CanonicalPath) + "\"";
        return Start(new ProcessStartInfo(explorer, args) { UseShellExecute = false });
    }

    public bool Properties(string canonicalPath)
    {
        var c = WindowsPath.Canonicalize(canonicalPath);
        if (!c.Allowed || c.CanonicalPath is null || !(File.Exists(c.CanonicalPath) || Directory.Exists(c.CanonicalPath)))
        {
            return false;
        }

        // SHOP_FILEPATH: the shell's own property sheet; it opens without blocking and TITAN changes nothing.
        return VoltMachyne.Titan.Platform.Windows.Native.NativeMethods.SHObjectProperties(IntPtr.Zero, 0x2, c.CanonicalPath, null);
    }

    private static bool Start(ProcessStartInfo psi)
    {
        try
        {
            using var p = Process.Start(psi);
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsWingetClient : IWingetClient
{
    public async Task<IReadOnlyList<WingetPackage>?> ListUpgradesAsync(CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo("winget.exe", "upgrade --include-unknown --accept-source-agreements --disable-interactivity")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        try
        {
            using var p = Process.Start(psi);
            if (p is null)
            {
                return null;
            }

            var outTask = p.StandardOutput.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                await p.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                p.Kill(entireProcessTree: true);
                throw;
            }

            return WingetParser.ParseUpgradeTable(await outTask.ConfigureAwait(false));
        }
        catch (Win32Exception)
        {
            return null; // winget not installed
        }
    }

    public async Task<int?> UpgradeAsync(string packageId, CancellationToken cancellationToken)
    {
        // Only the whitelisted command (exact id, «--interactive»: the installer shows its own window). Not elevated by TITAN.
        var cmd = OfficialTools.WingetUpgrade(packageId);
        if (cmd is null)
        {
            return null;
        }

        var psi = new ProcessStartInfo(cmd.FileName, cmd.Arguments + " --disable-interactivity") { UseShellExecute = false, CreateNoWindow = true };
        try
        {
            using var p = Process.Start(psi);
            if (p is null)
            {
                return null;
            }

            try
            {
                // An installer is never stopped half-way: waiting ends (after 2 hours at most), the installer goes on by itself.
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                limit.CancelAfter(TimeSpan.FromHours(2));
                await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }

            return p.ExitCode;
        }
        catch (Win32Exception)
        {
            return null; // winget not installed
        }
    }
}
