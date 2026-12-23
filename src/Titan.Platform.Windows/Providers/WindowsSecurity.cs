using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;
using VoltMachyne.Titan.Core.SystemInfo;

namespace VoltMachyne.Titan.Platform.Windows.Providers;

/// <summary>Reads security state as Windows reports it (WMI SecurityCenter2, Defender WMI, firewall). Read-only.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSecurityStatusProvider : ISecurityStatusProvider
{
    public SecurityStatus Read()
    {
        List<AntivirusProduct>? av = null;
        string? avProblem = null;
        try
        {
            using var s = new ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct");
            av = [];
            foreach (var o in s.Get().Cast<ManagementObject>())
            {
                var state = Convert.ToUInt32(o["productState"], System.Globalization.CultureInfo.InvariantCulture);
                av.Add(DecodeProduct(o["displayName"]?.ToString() ?? "?", state));
            }
        }
        catch (ManagementException)
        {
            // SecurityCenter2 does not exist on Windows Server editions.
            av = null;
            avProblem = "security.securitycenter-unavailable";
        }
        catch (COMException)
        {
            av = null;
            avProblem = "security.securitycenter-unavailable";
        }

        // On Windows Server editions SecurityCenter2 is absent or empty: report "not available", never "no antivirus".
        if (av is { Count: 0 } && Metrics.WindowsSystemMetricsProvider.ReadOs().IsServer)
        {
            av = null;
            avProblem = "security.securitycenter-unavailable";
        }

        bool? defRunning = null;
        bool? defEnabled = null;
        DateTimeOffset? sigDate = null;
        try
        {
            using var s = new ManagementObjectSearcher(@"root\Microsoft\Windows\Defender", "SELECT AMServiceEnabled, AntivirusEnabled, AntivirusSignatureLastUpdated FROM MSFT_MpComputerStatus");
            foreach (var o in s.Get().Cast<ManagementObject>())
            {
                defRunning = o["AMServiceEnabled"] as bool?;
                defEnabled = o["AntivirusEnabled"] as bool?;
                if (o["AntivirusSignatureLastUpdated"] is string dt)
                {
                    sigDate = new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(dt).ToUniversalTime(), TimeSpan.Zero);
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
        }

        var fw = new List<FirewallProfile>();
        try
        {
            using var s = new ManagementObjectSearcher(@"root\StandardCimv2", "SELECT Name, Enabled FROM MSFT_NetFirewallProfile");
            foreach (var o in s.Get().Cast<ManagementObject>())
            {
                fw.Add(new FirewallProfile(o["Name"]?.ToString() ?? "?", o["Enabled"] is null ? null : Convert.ToInt32(o["Enabled"], System.Globalization.CultureInfo.InvariantCulture) == 1));
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
        }

        bool? smart = null;
        if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer", "SmartScreenEnabled", null) is string ss)
        {
            smart = !ss.Equals("Off", StringComparison.OrdinalIgnoreCase);
        }

        return new SecurityStatus(av, avProblem, defRunning, defEnabled, sigDate, fw, smart);
    }

    /// <summary>productState bitfield: byte 2 = scanner state (0x10 = on), byte 3 = signatures (0x00 = up to date).</summary>
    internal static AntivirusProduct DecodeProduct(string name, uint state)
    {
        var scanner = (state >> 8) & 0xFF;
        var sigs = state & 0xFF;
        return new AntivirusProduct(name, (scanner & 0x10) != 0, sigs == 0x00);
    }
}

/// <summary>Authenticode verification with WinVerifyTrust (no revocation network check by default, never modifies anything).</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsAuthenticodeVerifier : IAuthenticodeVerifier
{
    private static readonly Guid ActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    public SignatureInfo Verify(string path)
    {
        var rc = WinVerify(path);
        string? signer = null, issuer = null, thumb = null;
        DateTimeOffset? notAfter = null;
        try
        {
#pragma warning disable SYSLIB0057 // Reading the embedded signer certificate.
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            signer = cert.GetNameInfo(X509NameType.SimpleName, false);
            issuer = cert.GetNameInfo(X509NameType.SimpleName, true);
            thumb = cert.Thumbprint;
            notAfter = cert.NotAfter;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
        }

        return new SignatureInfo(Classify(rc, signer is not null), signer, issuer, thumb, notAfter);
    }

    /// <summary>
    /// What WinVerifyTrust's answer means. «Not signed» only when Windows says there is no signature; a check that could
    /// not be done (access denied, file not readable) is «verification failed», never «not signed».
    /// </summary>
    internal static SignatureStatus Classify(int rc, bool hasSigner) => rc switch
    {
        0 => SignatureStatus.Valid,
        unchecked((int)0x800B0100) or unchecked((int)0x800B0003) or unchecked((int)0x800B0001) => SignatureStatus.NotSigned, // TRUST_E_NOSIGNATURE, SUBJECT_FORM_UNKNOWN, PROVIDER_UNKNOWN
        unchecked((int)0x800B0109) or unchecked((int)0x800B010A) => SignatureStatus.Untrusted, // untrusted root / chain
        unchecked((int)0x80096010) or unchecked((int)0x800B0004) => SignatureStatus.Invalid, // bad digest / subject not trusted
        _ => hasSigner ? SignatureStatus.Invalid : SignatureStatus.Error,
    };

    private static int WinVerify(string path)
    {
        var fileInfo = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = path };
        var pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fileInfo, pFile, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2, // WTD_UI_NONE
                fdwRevocationChecks = 0,
                dwUnionChoice = 1, // WTD_CHOICE_FILE
                pFile = pFile,
                dwStateAction = 1, // WTD_STATEACTION_VERIFY
                dwProvFlags = 0x00001000 | 0x00000080, // WTD_CACHE_ONLY_URL_RETRIEVAL | WTD_REVOCATION_CHECK_NONE
            };
            var action = ActionGenericVerifyV2;
            var rc = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            data.dwStateAction = 2; // WTD_STATEACTION_CLOSE
            WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            return rc;
        }
        finally
        {
            Marshal.FreeHGlobal(pFile);
        }
    }

#pragma warning disable CA1707, IDE1006, SA1307, CA1051, CA1815, SYSLIB1054, CA2101
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);
#pragma warning restore CA1707, IDE1006, SA1307, CA1051, CA1815, SYSLIB1054, CA2101
}
