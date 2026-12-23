using VoltMachyne.Titan.Core.Exclusions;

namespace VoltMachyne.Titan.Core.Safeguard;

/// <summary>
/// Safeguard X path policy. Deny always wins over allow. This class is pure (no I/O); file-system level
/// checks (reparse points, hard links, identity) are performed by <see cref="ISecureFileOperations"/>.
/// </summary>
public sealed class ProtectionPolicy
{
    /// <summary>File types that are never modified: databases, mail stores, password vaults, DAW projects, plugins, system binaries.</summary>
    public static readonly IReadOnlySet<string> ProtectedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".db", ".db-wal", ".db-shm", ".sqlite", ".sqlite3", ".mdb", ".accdb", ".mdf", ".ldf", ".ndf", ".edb", ".jfm",
        ".pst", ".ost", ".kdbx", ".kdb", ".wallet", ".pfx", ".p12", ".key", ".pem",
        ".als", ".alc", ".adg", ".flp", ".rpp", ".rpp-bak", ".ptx", ".ptf", ".cpr", ".npr", ".song", ".bwproject", ".aup3", ".logicx", ".cwp", ".sesx",
        ".vst3", ".clap", ".aaxplugin", ".vst", ".component", ".dll", ".sys", ".drv", ".efi", ".mui", ".cat", ".msi", ".msp",
        ".vhd", ".vhdx", ".vmdk", ".iso",
    };

    /// <summary>Music project files: the folder holding one (and everything under it, e.g. Samples) belongs to the project.</summary>
    public static readonly IReadOnlySet<string> StudioProjectExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".als", ".alc", ".flp", ".rpp", ".rpp-bak", ".ptx", ".ptf", ".cpr", ".npr", ".song", ".bwproject", ".aup3", ".logicx", ".cwp", ".sesx",
    };

    /// <summary>
    /// True when a folder on the path is named like a music project folder: Ableton keeps samples in
    /// "&lt;name&gt; Project\Samples", Logic in "&lt;name&gt;.logicx", Bitwig in "&lt;name&gt;.bwproject".
    /// </summary>
    public static bool IsInStudioProjectTree(string canonicalPath)
    {
        ArgumentNullException.ThrowIfNull(canonicalPath);
        var parts = canonicalPath.Split('\\');
        for (var i = 1; i < parts.Length - 1; i++)
        {
            var seg = parts[i];
            if (seg.EndsWith(" Project", StringComparison.OrdinalIgnoreCase) || StudioProjectExtensions.Contains(WindowsPath.GetExtension(seg)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Vendors whose plugins are part of the audio chain itself (room correction, drivers' control panels): removing one can
    /// break the sound of every project, so TITAN never offers it, even from the plugin page. Matched as a whole folder name
    /// or as the start of the plugin's file name.
    /// </summary>
    public static readonly IReadOnlyList<string> AudioCriticalNames =
    [
        "IK Multimedia", "ARC System", "ARC 2", "ARC 3", "ARC 4", "Sonarworks", "SoundID Reference", "Realtek", "Focusrite Control",
        "Universal Audio", "UAD", "RME", "TotalMix", "Steinberg Generic Lower Latency", "ASIO4ALL", "FlexASIO", "Dante",
    ];

    /// <summary>Audio interface and room-correction helpers that start with Windows (control panels, drivers' tray tools).</summary>
    private static readonly string[] AudioStartupNames =
    [
        "Universal Control", "MOTU", "Antelope", "Audient", "Apollo", "SSL 360", "Steinberg", "Yamaha Steinberg", "Native Access",
        "Komplete Audio", "Arturia", "M-Audio", "Behringer", "TC Electronic", "Roland", "Boss", "Avid", "Waves", "Dirac", "ARC",
    ];

    /// <summary>
    /// A start-up entry of the audio chain (interface control panel, ASIO helper, room correction such as IK ARC): never
    /// switched off by TITAN, it would silence or detune the studio. Errs on the side of «protected».
    /// </summary>
    public static bool IsAudioStartupEntry(string name, string command)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(command);
        bool Has(string text, string word) => VoltMachyne.Titan.Core.Updates.WingetSafety.ContainsWord(text, word);
        return AudioCriticalNames.Concat(AudioStartupNames).Any(w => Has(name, w) || Has(command, w));
    }

    private static readonly string[] PluginBundleSuffixes = [".vst3", ".clap", ".aaxplugin", ".vst", ".component"];

    private static readonly string[] PluginFolderNames = ["VST3", "VST2", "VST", "VSTPlugins", "VstPlugins", "CLAP", "AAX", "Steinberg\\VstPlugins"];

    /// <summary>
    /// True for anything that is (or is inside) an audio plugin: a bundle segment (*.vst3, *.clap…) or a standard plugin folder
    /// (…\VST3, …\CLAP, …\VstPlugins…), including the per-user ones. Only the plugin manager, with its own rule and its
    /// music-program check, may move these; ordinary file actions never do.
    /// </summary>
    public static bool IsPluginPath(string canonicalPath)
    {
        ArgumentNullException.ThrowIfNull(canonicalPath);
        var parts = canonicalPath.Split('\\');
        return parts.Any(s => PluginBundleSuffixes.Any(x => s.EndsWith(x, StringComparison.OrdinalIgnoreCase)))
            || parts.Skip(1).Any(s => PluginFolderNames.Contains(s, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>True for a path inside (or a plugin named after) one of <see cref="AudioCriticalNames"/>.</summary>
    public static bool IsAudioCritical(string canonicalPath)
    {
        ArgumentNullException.ThrowIfNull(canonicalPath);
        var parts = canonicalPath.Split('\\');
        var file = parts[^1];
        foreach (var n in AudioCriticalNames)
        {
            if (parts.Any(s => s.Equals(n, StringComparison.OrdinalIgnoreCase))
                || file.StartsWith(n + " ", StringComparison.OrdinalIgnoreCase) || file.StartsWith(n + ".", StringComparison.OrdinalIgnoreCase)
                || file.StartsWith(n + "_", StringComparison.OrdinalIgnoreCase) || file.Equals(n, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static readonly string[] DriveRootProtectedNames =
    [
        "Windows", "Boot", "EFI", "Recovery", "System Volume Information", "$Recycle.Bin", "$WinREAgent",
        "$Windows.~BT", "$Windows.~WS", "$SysReset", "Config.Msi", "bootmgr", "BOOTNXT", "pagefile.sys",
        "hiberfil.sys", "swapfile.sys", "DumpStack.log", "DumpStack.log.tmp", "Program Files", "Program Files (x86)", "ProgramData", "Users",
    ];

    private readonly KnownLocations _loc;
    private readonly List<string> _protectedRoots;

    public ProtectionPolicy(KnownLocations locations, ExclusionService? exclusions = null)
    {
        ArgumentNullException.ThrowIfNull(locations);
        _loc = locations;
        Exclusions = exclusions ?? new ExclusionService();
        _protectedRoots = [];
        Add(locations.WindowsDirectory);
        foreach (var p in locations.ProgramFiles)
        {
            Add(p);
        }

        Add(locations.ProgramData);
        Add(locations.AppInstallDirectory);
        foreach (var p in locations.CloudFolders.Concat(locations.BrowserProfileFolders).Concat(locations.StudioFolders).Concat(locations.UserExclusions))
        {
            Add(p);
        }

        // Windows-managed parts of the profile that hold live state.
        Add(Join(locations.LocalAppData, "Packages"));
        Add(Join(locations.LocalAppData, "Microsoft\\Windows\\Explorer"));
        Add(Join(locations.LocalAppData, "Microsoft\\Credentials"));
        Add(Join(locations.RoamingAppData, "Microsoft\\Credentials"));
        Add(Join(locations.RoamingAppData, "Microsoft\\Protect"));
        Add(Join(locations.RoamingAppData, "Microsoft\\SystemCertificates"));
    }

    public IReadOnlyList<string> ProtectedRoots => _protectedRoots;

    /// <summary>The user's «Non toccare mai più» list: every scanner and every action is refused there.</summary>
    public ExclusionService Exclusions { get; }

    /// <summary>
    /// Checks whether an action may target <paramref name="path"/> inside <paramref name="scope"/>.
    /// The application's own data root is never protected from itself (quarantine lives there) but
    /// still has to be inside the scope.
    /// </summary>
    /// <param name="restoring">
    /// Putting a quarantined ordinary file back where it was: the audio/plugin rule (which only stops files from being moved
    /// OUT of those places) does not apply; every other rule does.
    /// </param>
    public PathCheckResult CheckTarget(string? path, OperationScope scope, bool restoring = false)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var c = WindowsPath.Canonicalize(path);
        if (!c.Allowed || c.CanonicalPath is null)
        {
            return c;
        }

        var p = c.CanonicalPath;
        // Putting the user's own file back where it was is not "touching" a folder they protected afterwards (as the
        // Windows Recycle Bin restores there too): only their exclusions give way, every system protection still holds.
        var protection = CheckProtected(p, userExclusions: !restoring);
        if (!protection.Allowed)
        {
            return protection;
        }

        // Room correction, audio interface software and plugins: never through an ordinary file action (Files, Duplicates,
        // rename, cleaner). Plugins have their own page, rule and music-program check.
        if (!restoring && (IsAudioCritical(p) || IsPluginPath(p)))
        {
            return PathCheckResult.Deny(ReasonCodes.ProtectedLocation, p);
        }

        if (!scope.ContainsStrictly(p))
        {
            return PathCheckResult.Deny(ReasonCodes.OutsideAllowedScope, p);
        }

        if (ProtectedExtensions.Contains(WindowsPath.GetExtension(p)))
        {
            return PathCheckResult.Deny(ReasonCodes.ProtectedExtension, p);
        }

        if (IsInStudioProjectTree(p) || (!restoring && InFolderOfAProject(p)))
        {
            return PathCheckResult.Deny(ReasonCodes.StudioProject, p);
        }

        return PathCheckResult.Allow(p);
    }

    /// <summary>
    /// Reads folders to find music project files (Reaper, Cubase, FL Studio keep audio in any folder next to the project).
    /// Set by the composition; without it only folder names are checked.
    /// </summary>
    public ISecureFileSystem? ProjectProbe { get; set; }

    internal Func<long> Ticks { get; set; } = () => Environment.TickCount64;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (bool Holds, long Ticks)> _projectFolders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// True when a folder above the file (up to, not including, the user's profile or the drive) holds a music project
    /// file: the whole tree belongs to the project, as the duplicate finder already treats it.
    /// </summary>
    public bool InFolderOfAProject(string p)
    {
        if (ProjectProbe is not { } fs)
        {
            return false;
        }

        var listed = new List<(string Dir, bool Holds, long Ticks)>();
        try
        {
            return WalkUp(fs, p, listed);
        }
        finally
        {
            // Every folder listed in this walk gets the walk's end time: on a slow drive a deep path is not re-listed
            // on the next file just because its first folders were read more than 5 s before the walk ended.
            var end = Ticks();
            foreach (var (dir, holds, t) in listed)
            {
                // Only if nobody read the folder again meanwhile: a newer reading (a project saved since) always wins.
                _projectFolders.TryUpdate(dir, (holds, end), (holds, t));
            }
        }
    }

    private bool WalkUp(ISecureFileSystem fs, string p, List<(string Dir, bool Holds, long Ticks)> listed)
    {
        var depth = 0;
        for (var d = WindowsPath.GetParent(p); d is not null && depth < 12; d = WindowsPath.GetParent(d), depth++)
        {
            if (d.Equals(_loc.CurrentUserProfile, StringComparison.OrdinalIgnoreCase) || d.Length <= 3 || d.Equals(_loc.UsersRoot, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            if (!_projectFolders.TryGetValue(d, out var known) || Ticks() - known.Ticks > 5000)
            {
                bool holds;
                try
                {
                    holds = fs.Enumerate(d, recursive: false, CancellationToken.None, withIdentity: false)
                        .Any(e => !e.IsDirectory && StudioProjectExtensions.Contains(WindowsPath.GetExtension(e.Path)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    holds = false; // the folder cannot be read: the action on the file itself will fail the same way
                }

                known = (holds, Ticks());
                if (_projectFolders.Count > 4096)
                {
                    _projectFolders.Clear();
                }

                _projectFolders[d] = known;
                listed.Add((d, holds, known.Ticks));
            }

            if (known.Holds)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Path rule for audio plugins only. Plugins live in folders the normal policy protects (Program Files\Common Files\VST3)
    /// and have protected extensions (.vst3, .dll), so they get their own narrow rule: the target must be strictly inside one
    /// of the plan's plugin folders, that folder must be a real plugin folder (not a drive root, not Windows, not a whole
    /// Program Files / Common Files / ProgramData / profile folder), and Windows, other users' profiles, cloud folders,
    /// browser profiles and Titan's own folders stay refused as always.
    /// </summary>
    public PathCheckResult CheckPluginTarget(string? path, OperationScope scope) => CheckPluginTarget(path, scope, restoring: false);

    /// <param name="restoring">
    /// Putting a removed plugin back where it was: the user's own exclusions give way (as for ordinary files), every system
    /// protection still holds.
    /// </param>
    public PathCheckResult CheckPluginTarget(string? path, OperationScope scope, bool restoring)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var c = WindowsPath.Canonicalize(path);
        if (!c.Allowed || c.CanonicalPath is null)
        {
            return c;
        }

        var p = c.CanonicalPath;
        var root = scope.AllowedRoots.FirstOrDefault(r => WindowsPath.IsSameOrUnder(p, r) && !p.Equals(r, StringComparison.OrdinalIgnoreCase));
        if (root is null)
        {
            return PathCheckResult.Deny(ReasonCodes.OutsideAllowedScope, p);
        }

        if (!IsAcceptablePluginRoot(root))
        {
            return PathCheckResult.Deny(ReasonCodes.ProtectedLocation, p);
        }

        if (!restoring && Exclusions.IsExcluded(p))
        {
            return PathCheckResult.Deny(ReasonCodes.UserExcluded, p);
        }

        if (IsAudioCritical(p))
        {
            return PathCheckResult.Deny(ReasonCodes.ProtectedLocation, p);
        }

        if (WindowsPath.IsSameOrUnder(p, _loc.WindowsDirectory) || IsUnderAny(p, _loc.CloudFolders) || IsUnderAny(p, _loc.BrowserProfileFolders)
            || (!restoring && IsUnderAny(p, _loc.UserExclusions)) || WindowsPath.IsSameOrUnder(p, _loc.AppDataRoot)
            || (_loc.AppInstallDirectory is { } app && WindowsPath.IsSameOrUnder(p, app)))
        {
            return PathCheckResult.Deny(ReasonCodes.ProtectedLocation, p);
        }

        if (WindowsPath.IsSameOrUnder(p, _loc.UsersRoot) && !WindowsPath.IsSameOrUnder(p, _loc.CurrentUserProfile))
        {
            return PathCheckResult.Deny(ReasonCodes.ProtectedLocation, p);
        }

        var drive = p[..3];
        foreach (var name in DriveRootProtectedNames.Where(n => n is not ("Program Files" or "Program Files (x86)" or "Users")))
        {
            if (WindowsPath.IsSameOrUnder(p, drive + name))
            {
                return PathCheckResult.Deny(ReasonCodes.ProtectedLocation, p);
            }
        }

        return PathCheckResult.Allow(p);
    }

    /// <summary>A folder that may hold plugins to remove: specific enough that it can only contain plugins.</summary>
    public bool IsAcceptablePluginRoot(string root)
    {
        var c = WindowsPath.Canonicalize(root);
        if (!c.Allowed || c.CanonicalPath is null || WindowsPath.IsDriveRoot(c.CanonicalPath))
        {
            return false;
        }

        var r = c.CanonicalPath;
        if (WindowsPath.IsSameOrUnder(r, _loc.WindowsDirectory) || r.Equals(_loc.UsersRoot, StringComparison.OrdinalIgnoreCase)
            || r.Equals(_loc.CurrentUserProfile, StringComparison.OrdinalIgnoreCase) || WindowsPath.IsSameOrUnder(r, _loc.AppDataRoot)
            || (_loc.ProgramData is { } pd && WindowsPath.IsSameOrUnder(r, pd)))
        {
            return false;
        }

        var tooBroad = _loc.ProgramFiles.SelectMany(pf => new[] { pf, pf + "\\Common Files" })
            .Append(_loc.LocalAppData).Append(_loc.RoamingAppData).Append(_loc.LocalAppData + "\\Programs").Append(_loc.LocalAppData + "\\Programs\\Common")
            .Append(_loc.CurrentUserProfile + "\\Documents").Append(_loc.CurrentUserProfile + "\\Desktop").Append(_loc.CurrentUserProfile + "\\Downloads");
        if (tooBroad.Any(t => r.Equals(t, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // Inside a Program Files folder (on any drive, not only the known ones): only a folder named for plugins counts, so a
        // program's own install folder (Ableton\Live 12 Suite, Steinberg\Cubase) can never be a plugin root.
        var parts = r.Split('\\');
        if (parts.Length > 1 && parts[1].StartsWith("Program Files", StringComparison.OrdinalIgnoreCase))
        {
            if (parts.Length <= 2 || (parts.Length == 3 && parts[2].Equals("Common Files", StringComparison.OrdinalIgnoreCase))
                || !parts.Skip(2).Any(IsPluginFolderName))
            {
                return false;
            }

            // The plugins a music program ships inside its own install folder (Cubase\VST3, FL Studio\Plugins) belong to
            // that program: removing them breaks it. Shared vendor folders (Steinberg\VstPlugins) stay acceptable.
            var firstPlugin = Array.FindIndex(parts, 2, IsPluginFolderName);
            if (parts.Skip(2).Take(firstPlugin < 0 ? parts.Length : firstPlugin - 2).Any(IsDawProductFolder))
            {
                return false;
            }
        }

        // WindowsApps and other Windows-managed folders inside Program Files.
        return !_loc.ProgramFiles.Any(pf => WindowsPath.IsSameOrUnder(r, pf + "\\WindowsApps") || WindowsPath.IsSameOrUnder(r, pf + "\\Windows Defender")
            || WindowsPath.IsSameOrUnder(r, pf + "\\Common Files\\microsoft shared"));
    }

    private static readonly string[] DawProducts =
    [
        "Cubase", "Nuendo", "Dorico", "WaveLab", "FL Studio", "Live ", "Ableton Live", "Studio One", "Pro Tools", "Bitwig Studio",
        "Cakewalk", "SONAR", "REAPER", "Reason", "Mixcraft", "Waveform", "Tracktion", "Ardour", "Samplitude", "Sequoia", "Acid",
        "Vegas", "Audition", "Maschine", "Komplete Kontrol", "MPC", "Serato", "Traktor", "Renoise", "Cantabile", "Gig Performer",
    ];

    /// <summary>The install folder of a music program (not of a plugin vendor): «Cubase 13», «FL Studio 21», «Live 12 Suite».</summary>
    public static bool IsDawProductFolder(string segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        return DawProducts.Any(d => segment.StartsWith(d, StringComparison.OrdinalIgnoreCase)
            && (segment.Length == d.Length || d.EndsWith(' ') || !char.IsLetter(segment[d.Length])));
    }

    /// <summary>Folder names that hold plugins by convention: VST, VST2, VST3, VSTPlugins, Vst64, CLAP, Plugins, «Audio Plugins».</summary>
    public static bool IsPluginFolderName(string segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        return segment.StartsWith("VST", StringComparison.OrdinalIgnoreCase) || segment.Equals("CLAP", StringComparison.OrdinalIgnoreCase)
            || segment.Equals("Plugins", StringComparison.OrdinalIgnoreCase) || segment.Equals("Plug-Ins", StringComparison.OrdinalIgnoreCase)
            || segment.EndsWith(" Plugins", StringComparison.OrdinalIgnoreCase) || segment.EndsWith(" Plug-Ins", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUnderAny(string p, IEnumerable<string> roots) => roots.Any(r => WindowsPath.IsSameOrUnder(p, r));

    /// <summary>Checks only the deny side of the policy (used e.g. to validate a backup destination).</summary>
    public PathCheckResult CheckProtected(string canonical) => CheckProtected(canonical, userExclusions: true);

    private PathCheckResult CheckProtected(string canonical, bool userExclusions)
    {
        ArgumentNullException.ThrowIfNull(canonical);
        if (WindowsPath.IsDriveRoot(canonical))
        {
            return PathCheckResult.Deny(ReasonCodes.DriveRoot, canonical);
        }

        if (userExclusions && Exclusions.IsExcluded(canonical))
        {
            return PathCheckResult.Deny(ReasonCodes.UserExcluded, canonical);
        }

        // Top-level system folders/files on any drive.
        var drive = canonical[..3];
        foreach (var name in DriveRootProtectedNames)
        {
            var top = drive + name;
            if (WindowsPath.IsSameOrUnder(canonical, top) && !IsUnderCurrentProfile(canonical, top))
            {
                return PathCheckResult.Deny(ReasonCodes.ProtectedLocation, canonical);
            }
        }

        foreach (var root in _protectedRoots)
        {
            if (WindowsPath.IsSameOrUnder(canonical, root))
            {
                return PathCheckResult.Deny(ReasonCodes.ProtectedLocation, canonical);
            }
        }

        // Profiles: only the current user's profile (never its root folder) is reachable.
        if (WindowsPath.IsSameOrUnder(canonical, _loc.UsersRoot))
        {
            if (!WindowsPath.IsSameOrUnder(canonical, _loc.CurrentUserProfile) || canonical.Equals(_loc.CurrentUserProfile, StringComparison.OrdinalIgnoreCase))
            {
                return PathCheckResult.Deny(ReasonCodes.ProtectedLocation, canonical);
            }
        }

        // TITAN's own data (quarantine and its index, audit log, settings, journals) is never the target of an
        // ordinary action: the quarantine is purged only through its store. The one exception is the archive of old
        // logs, which its versioned cleaner rule may clean.
        if (WindowsPath.IsSameOrUnder(canonical, _loc.AppDataRoot) && !IsUnderAny(canonical, [OwnLogArchive]))
        {
            return PathCheckResult.Deny(ReasonCodes.ProtectedLocation, canonical);
        }

        return PathCheckResult.Allow(canonical);
    }

    private bool IsUnderCurrentProfile(string canonical, string top) =>
        top.EndsWith("\\Users", StringComparison.OrdinalIgnoreCase)
        && WindowsPath.IsSameOrUnder(_loc.CurrentUserProfile, top)
        && WindowsPath.IsSameOrUnder(canonical, _loc.CurrentUserProfile)
        && !canonical.Equals(_loc.CurrentUserProfile, StringComparison.OrdinalIgnoreCase);

    private static string? Join(string root, string rel) => root + "\\" + rel;

    /// <summary>The only part of TITAN's data folder a rule may clean (rotated logs; never the quarantine).</summary>
    private string OwnLogArchive => _loc.AppDataRoot + "\\logs\\archive";

    private void Add(string? p)
    {
        if (string.IsNullOrWhiteSpace(p))
        {
            return;
        }

        var c = WindowsPath.Canonicalize(p);
        if (c.Allowed && c.CanonicalPath is not null)
        {
            _protectedRoots.Add(c.CanonicalPath);
        }
    }
}
