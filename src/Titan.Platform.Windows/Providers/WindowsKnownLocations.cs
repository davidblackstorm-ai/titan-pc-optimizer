using System.Runtime.Versioning;
using Microsoft.Win32;
using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Platform.Windows.Providers;

/// <summary>Detects the real system locations Safeguard X protects. If the profile cannot be canonicalized, modifications are disabled.</summary>
[SupportedOSPlatform("windows")]
public static class WindowsKnownLocations
{
    public const string AppFolderName = @"VoltMachyne\TitanEdition";

    public static (KnownLocations? Locations, string Problem) Detect(string? appInstallDir = null)
    {
        string? C(string? p)
        {
            if (string.IsNullOrWhiteSpace(p))
            {
                return null;
            }

            var r = WindowsPath.Canonicalize(Native.Win32Path.ToLongPath(p).TrimEnd('\\', '/'));
            return r.Allowed ? r.CanonicalPath : null;
        }

        var profile = C(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var local = C(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var roaming = C(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        var windows = C(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        var temp = C(Path.GetTempPath());
        if (profile is null || local is null || roaming is null || windows is null || temp is null)
        {
            return (null, "locations.not-canonical");
        }

        var usersRoot = C(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList", "ProfilesDirectory", null) as string is { } pd
            ? Environment.ExpandEnvironmentVariables(pd)
            : null) ?? WindowsPath.GetParent(profile)!;

        var cloud = new List<string?>
        {
            C(Environment.GetEnvironmentVariable("OneDrive")),
            C(Environment.GetEnvironmentVariable("OneDriveConsumer")),
            C(Environment.GetEnvironmentVariable("OneDriveCommercial")),
            profile + @"\OneDrive",
            profile + @"\Dropbox",
            profile + @"\Google Drive",
            profile + @"\iCloudDrive",
            profile + @"\iCloud Drive",
            profile + @"\Box",
            profile + @"\MEGA",
            profile + @"\pCloud Drive",
            profile + @"\Nextcloud",
        };
        cloud.AddRange(SyncRoots().Select(C));

        var browsers = new[]
        {
            local + @"\Google\Chrome\User Data", local + @"\Microsoft\Edge\User Data", local + @"\BraveSoftware\Brave-Browser\User Data",
            local + @"\Vivaldi\User Data", local + @"\Chromium\User Data", roaming + @"\Mozilla\Firefox", local + @"\Mozilla\Firefox",
            roaming + @"\Opera Software", local + @"\Opera Software", local + @"\Microsoft\Windows\INetCache", local + @"\Microsoft\Windows\WebCache",
            roaming + @"\Thunderbird", local + @"\Thunderbird",
        };

        var pf = C(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        var pf86 = C(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        var common = C(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles));
        var docs = C(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)) ?? profile + @"\Documents";
        var studio = new[]
        {
            common + @"\VST3", common + @"\VST2", common + @"\Steinberg", common + @"\Avid", pf + @"\VSTPlugins", pf + @"\Steinberg",
            pf + @"\Image-Line", pf + @"\Ableton", pf + @"\Native Instruments", pf + @"\Cockos", pf + @"\PreSonus", pf + @"\Bitwig Studio",
            docs + @"\Ableton", docs + @"\Image-Line", docs + @"\REAPER Media", docs + @"\Steinberg", docs + @"\Studio One", docs + @"\Bitwig Studio",
            docs + @"\Native Instruments", roaming + @"\REAPER", roaming + @"\Ableton", local + @"\Ableton",
        };

        return (new KnownLocations
        {
            WindowsDirectory = windows,
            UsersRoot = usersRoot,
            CurrentUserProfile = profile,
            LocalAppData = local,
            RoamingAppData = roaming,
            UserTemp = temp,
            AppDataRoot = local + "\\" + AppFolderName,
            ProgramFiles = new[] { pf, pf86 }.Where(x => x is not null).Select(x => x!).ToList(),
            ProgramData = C(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)),
            AppInstallDirectory = C(appInstallDir ?? AppContext.BaseDirectory),
            CloudFolders = cloud.Where(x => x is not null).Select(x => x!).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            BrowserProfileFolders = browsers.Select(C).Where(x => x is not null).Select(x => x!).ToList(),
            StudioFolders = studio.Select(C).Where(x => x is not null).Select(x => x!).ToList(),
        }, string.Empty);
    }

    private static IEnumerable<string> SyncRoots()
    {
        var list = new List<string>();
        try
        {
            using var accounts = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts");
            foreach (var name in accounts?.GetSubKeyNames() ?? [])
            {
                using var k = accounts!.OpenSubKey(name);
                if (k?.GetValue("UserFolder") is string uf)
                {
                    list.Add(uf);
                }
            }

            using var roots = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager");
            foreach (var name in roots?.GetSubKeyNames() ?? [])
            {
                using var u = roots!.OpenSubKey(name + @"\UserSyncRoots");
                foreach (var v in u?.GetValueNames() ?? [])
                {
                    if (u!.GetValue(v) is string p)
                    {
                        list.Add(p);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // Unreadable keys: keep the defaults.
        }

        return list;
    }
}
