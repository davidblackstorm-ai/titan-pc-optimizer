using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using VoltMachyne.Titan.Core.Safeguard;
using static VoltMachyne.Titan.Platform.Windows.Native.NativeMethods;
using VoltMachyne.Titan.Platform.Windows.Native;

namespace VoltMachyne.Titan.Platform.Windows.FileSystem;

/// <summary>
/// Real Safeguard X file primitives. Every mutating call opens the object with FILE_FLAG_OPEN_REPARSE_POINT,
/// verifies identity, link count and final path on that same handle, and then acts through the handle
/// (rename / delete disposition), so the object checked is the object changed.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSecureFileSystem : ISecureFileSystem
{
    private const uint CloudMask = FILE_ATTRIBUTE_OFFLINE | FILE_ATTRIBUTE_RECALL_ON_OPEN | FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS;

    private readonly string? _safetyLedger;

    public WindowsSecureFileSystem()
    {
    }

    /// <param name="safetyLedger">
    /// TITAN's folder where each Recycle Bin safety link is noted before it is made, so that one left by a crash, power cut
    /// or logoff is found and tidied at the next start (<see cref="RecoverSafetyLinks"/>). Without it, nothing is recycled.
    /// </param>
    public WindowsSecureFileSystem(string safetyLedger)
    {
        _safetyLedger = safetyLedger;
    }

    /// <summary>For tests: runs right after the safety link exists (an exception here stands for a crash at that point).</summary>
    internal Action<string>? AfterSafetyLink { get; set; }

    internal sealed record SafetyLink(string Keep, string Original, string VolumeSerial, string FileId);

    /// <summary>What start-up recovery did for one interrupted Recycle: the extra name removed, or the file put back.</summary>
    public sealed record SafetyLinkRecovery(string Original, bool PutBack, string? KeptAs = null);

    /// <summary>
    /// Held by a Recycle for as long as its safety link exists, and by <see cref="RecoverSafetyLinks"/>: a link that a
    /// Recycle in another TITAN process (a test run, a second start) is still using is never tidied away under it.
    /// </summary>
    private const string SafetyLinkMutexName = @"Local\VoltMachyneTitanSafetyLinks";

    private static Mutex HoldSafetyLinks(int timeoutMs, out bool held)
    {
        var m = new Mutex(false, SafetyLinkMutexName);
        try
        {
            held = m.WaitOne(timeoutMs);
        }
        catch (AbandonedMutexException)
        {
            held = true; // the other process ended mid-Recycle: its note is what recovery is for
        }

        return m;
    }

    /// <summary>A note is acted on only if it can only be one TITAN wrote: its own name, the link next to the original.</summary>
    internal static bool IsOwnNote(string notePath, SafetyLink link) =>
        Path.GetFileName(link.Keep).StartsWith("~titan-keep-", StringComparison.OrdinalIgnoreCase)
        && string.Equals(Path.GetFileNameWithoutExtension(notePath), Path.GetFileNameWithoutExtension(link.Keep), StringComparison.OrdinalIgnoreCase)
        && WindowsPath.GetParent(link.Keep) is { } keepDir && WindowsPath.GetParent(link.Original) is { } origDir
        && string.Equals(keepDir, origDir, StringComparison.OrdinalIgnoreCase)
        && !string.Equals(link.Keep, link.Original, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Tidies the safety links that an interrupted Recycle left behind. For each one noted: original still there (the same
    /// file) → the extra name goes; original gone and another name still exists (the Recycle Bin) → the extra name goes;
    /// original gone and this is the only name left → it is put back under its original name, never over another file.
    /// Anything that does not match exactly is left as it is. Returns what was done, for the log and the user.
    /// </summary>
    public IReadOnlyList<SafetyLinkRecovery> RecoverSafetyLinks()
    {
        if (_safetyLedger is null || !Directory.Exists(_safetyLedger))
        {
            return [];
        }

        using var guard = HoldSafetyLinks(0, out var held);
        if (!held)
        {
            return []; // a Recycle is running (here or in another TITAN): tried again at the next start
        }

        try
        {
            return RecoverHeld();
        }
        finally
        {
            guard.ReleaseMutex();
        }
    }

    private List<SafetyLinkRecovery> RecoverHeld()
    {
        var done = new List<SafetyLinkRecovery>();
        foreach (var note in Directory.EnumerateFiles(_safetyLedger!, "*.json"))
        {
            try
            {
                var link = System.Text.Json.JsonSerializer.Deserialize<SafetyLink>(File.ReadAllText(note), VoltMachyne.Titan.Core.Storage.AtomicFile.JsonOptions);
                if (link is null || string.IsNullOrEmpty(link.Keep) || string.IsNullOrEmpty(link.Original) || !IsOwnNote(note, link))
                {
                    continue; // not one of ours as written: never acted on (and kept, for a person to look at)
                }

                var expected = new FileIdentity(link.VolumeSerial, link.FileId, 0, 0);
                if (GetFileAttributes(Win32Path.Extended(link.Keep)) != INVALID_FILE_ATTRIBUTES && SameObject(link.Keep, expected, out var links))
                {
                    var originalIsIt = SameObject(link.Original, expected, out _);
                    var originalGone = GetFileAttributes(Win32Path.Extended(link.Original)) == INVALID_FILE_ATTRIBUTES
                        && Marshal.GetLastWin32Error() == ERROR_FILE_NOT_FOUND;
                    if ((originalIsIt || links >= 2) && RemoveSafetyLink(link.Keep, expected, minLinks: 2))
                    {
                        // Another name of the same data still exists (the original, or the one in the Recycle Bin).
                        done.Add(new SafetyLinkRecovery(link.Original, PutBack: false));
                    }
                    else if (links == 1 && originalGone && MoveFileEx(Win32Path.Extended(link.Keep), Win32Path.Extended(link.Original), 0))
                    {
                        done.Add(new SafetyLinkRecovery(link.Original, PutBack: true));
                    }
                    else if (links == 1 && !originalGone && !originalIsIt && GetFileAttributes(Win32Path.Extended(link.Original)) != INVALID_FILE_ATTRIBUTES
                             && FreeSiblingName(link.Original) is { } kept && MoveFileEx(Win32Path.Extended(link.Keep), Win32Path.Extended(kept), 0))
                    {
                        // Its name is taken by a newer file: the only copy of the old data gets a readable name next to it.
                        done.Add(new SafetyLinkRecovery(link.Original, PutBack: true, KeptAs: kept));
                    }
                }

                if (KnownGone(link.Keep))
                {
                    File.Delete(note); // nothing left to look after
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or NotSupportedException)
            {
                // kept: tried again at the next start
            }
        }

        return done;
    }

    /// <summary>«name (TITAN).ext», «name (TITAN 2).ext»…: the first that does not exist, in the same folder.</summary>
    private static string? FreeSiblingName(string original)
    {
        var dir = WindowsPath.GetParent(original);
        if (dir is null)
        {
            return null;
        }

        var name = Path.GetFileNameWithoutExtension(original);
        var ext = Path.GetExtension(original);
        for (var i = 1; i < 100; i++)
        {
            var candidate = dir + "\\" + name + (i == 1 ? " (TITAN)" : " (TITAN " + i.ToString(CultureInfo.InvariantCulture) + ")") + ext;
            if (KnownGone(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// True only when the file is certainly not there: its own folder is reachable and Windows says «file not found».
    /// A drive that is not plugged in, a folder that cannot be read now, or any other error is not «gone».
    /// </summary>
    private static bool KnownGone(string path)
    {
        if (GetFileAttributes(Win32Path.Extended(path)) != INVALID_FILE_ATTRIBUTES || Marshal.GetLastWin32Error() != ERROR_FILE_NOT_FOUND)
        {
            return false;
        }

        return WindowsPath.GetParent(path) is { } dir && GetFileAttributes(Win32Path.Extended(dir)) is var a && a != INVALID_FILE_ATTRIBUTES
            && (a & FILE_ATTRIBUTE_DIRECTORY) != 0;
    }

    public FileEntry? Probe(string canonicalPath)
    {
        using var h = Open(canonicalPath, FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, out var err);
        if (h is null)
        {
            return err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND ? null : ProbeByAttributes(canonicalPath);
        }

        return Describe(canonicalPath, h);
    }

    public bool HasReparsePointInPath(string canonicalPath)
    {
        var p = canonicalPath;
        while (p is not null && !WindowsPath.IsDriveRoot(p))
        {
            var a = GetFileAttributes(Win32Path.Extended(p));
            if (a != INVALID_FILE_ATTRIBUTES && (a & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            {
                return true;
            }

            p = WindowsPath.GetParent(p);
        }

        return false;
    }

    public IEnumerable<FileEntry> Enumerate(string canonicalDirectory, bool recursive, CancellationToken cancellationToken, bool withIdentity = true)
    {
        var stack = new Stack<string>();
        stack.Push(canonicalDirectory);
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = 0, ReturnSpecialDirectories = false };
        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            IEnumerable<FileSystemInfo> children;
            try
            {
                children = new DirectoryInfo(Win32Path.Extended(dir)).EnumerateFileSystemInfos("*", options).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var info in children)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var c = WindowsPath.Combine(dir, info.Name);
                if (!c.Allowed || c.CanonicalPath is null)
                {
                    // Names Safeguard cannot represent canonically (e.g. trailing dots) are reported as reparse-like and never touched.
                    continue;
                }

                var isReparse = (info.Attributes & FileAttributes.ReparsePoint) != 0;
                var isDir = (info.Attributes & FileAttributes.Directory) != 0;
                if (isDir && !isReparse)
                {
                    yield return new FileEntry(c.CanonicalPath, 0, info.LastWriteTimeUtc, EntryFlags.Directory, null, 1);
                    if (recursive)
                    {
                        stack.Push(c.CanonicalPath);
                    }

                    continue;
                }

                if (isReparse)
                {
                    yield return new FileEntry(c.CanonicalPath, 0, info.LastWriteTimeUtc, (isDir ? EntryFlags.Directory : EntryFlags.None) | EntryFlags.ReparsePoint, null, 1);
                    continue;
                }

                if (!withIdentity)
                {
                    var fi = (FileInfo)info;
                    yield return new FileEntry(c.CanonicalPath, fi.Length, fi.LastWriteTimeUtc, Flags((uint)fi.Attributes), null, 0);
                    continue;
                }

                var e = Probe(c.CanonicalPath);
                if (e is not null)
                {
                    yield return e;
                }
            }
        }
    }

    public FsResult MoveVerified(string source, FileIdentity expected, string destination, OperationScope sourceScope, OperationScope destinationScope)
    {
        ArgumentNullException.ThrowIfNull(sourceScope);
        ArgumentNullException.ThrowIfNull(destinationScope);
        if (!destinationScope.ContainsStrictly(destination))
        {
            return FsResult.Fail(ReasonCodes.OutsideAllowedScope);
        }

        var parent = WindowsPath.GetParent(destination)!;
        if (HasReparsePointInPath(parent))
        {
            return FsResult.Fail(ReasonCodes.ReparsePoint);
        }

        using var h = OpenVerified(source, expected, sourceScope, DELETE | FILE_READ_ATTRIBUTES | SYNCHRONIZE, FILE_SHARE_READ, out var fail);
        if (h is null)
        {
            return fail!;
        }

        using var dirHandle = Open(parent, FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, out var derr, directory: true);
        if (dirHandle is null)
        {
            return FsResult.Fail(Map(derr), "destination folder");
        }

        if (!GetFileInformationByHandle(dirHandle, out var dinfo) || (dinfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0 || !FinalPathEquals(dirHandle, parent))
        {
            return FsResult.Fail(ReasonCodes.FinalPathMismatch, "destination folder");
        }

        if (!Rename(h, dirHandle, WindowsPath.GetFileName(destination), destination, out var rerr))
        {
            return FsResult.Fail(Map(rerr), "rename " + rerr.ToString(CultureInfo.InvariantCulture));
        }

        return FinalPathEquals(h, destination) ? FsResult.Ok : FsResult.Fail(ReasonCodes.FinalPathMismatch, "after rename");
    }

    public FsResult DeleteVerified(string path, FileIdentity expected, OperationScope scope)
    {
        using var h = OpenVerified(path, expected, scope, DELETE | FILE_READ_ATTRIBUTES | SYNCHRONIZE, FILE_SHARE_READ, out var fail);
        if (h is null)
        {
            return fail!;
        }

        var disp = new FILE_DISPOSITION_INFO { DeleteFile = true };
        if (!SetFileInformationByHandle(h, FileDispositionInfo, ref disp, (uint)Marshal.SizeOf<FILE_DISPOSITION_INFO>()))
        {
            return FsResult.Fail(Map(Marshal.GetLastWin32Error()), "delete");
        }

        return FsResult.Ok;
    }

    /// <summary>
    /// Moves a file to the Windows Recycle Bin, or leaves it exactly where it is. Never a permanent deletion:
    /// 1) the Recycle Bin must really be usable for this file (fixed drive, not disabled by policy or per volume, file not
    ///    larger than the bin); 2) a hidden safety hard link keeps the data alive while the shell works; 3) afterwards the
    ///    link count tells what really happened: 2 links = the bin holds the other name; 1 link = Windows deleted it
    ///    permanently, so the file is put back from the safety link and the call reports that the bin was not available.
    /// </summary>
    public FsResult RecycleVerified(string path, FileIdentity expected, OperationScope scope)
    {
        var unavailable = RecycleBinUnavailable(path, expected.Size);
        if (unavailable is not null)
        {
            return FsResult.Fail(ReasonCodes.RecycleUnavailable, unavailable);
        }

        if (_safetyLedger is null)
        {
            return FsResult.Fail(ReasonCodes.RecycleUnavailable, "no safety ledger");
        }

        var keep = WindowsPath.GetParent(path)! + "\\~titan-keep-" + Guid.NewGuid().ToString("N") + ".tmp";
        var note = Path.Combine(_safetyLedger, Path.GetFileNameWithoutExtension(keep) + ".json");
        // Held from before the note until the link is gone: recovery (in any TITAN process) never acts on a link in use.
        using var guard = HoldSafetyLinks(30_000, out var held);
        if (!held)
        {
            return FsResult.Fail(ReasonCodes.RecycleUnavailable, "safety links busy");
        }

        try
        {
            try
            {
                // Noted before the link exists: a crash at any later point leaves a note for RecoverSafetyLinks.
                Directory.CreateDirectory(_safetyLedger);
                VoltMachyne.Titan.Core.Storage.AtomicFile.WriteJson(note, new SafetyLink(keep, path, expected.VolumeSerial, expected.FileId));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return FsResult.Fail(ReasonCodes.RecycleUnavailable, "safety ledger not writable");
            }

            return RecycleNoted(path, expected, scope, keep, note);
        }
        finally
        {
            guard.ReleaseMutex();
        }
    }

    private FsResult RecycleNoted(string path, FileIdentity expected, OperationScope scope, string keep, string note)
    {
        try
        {
            return RecycleWithSafetyLink(path, expected, scope, keep);
        }
        finally
        {
            if (KnownGone(keep))
            {
                try
                {
                    File.Delete(note);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // a note for a link that no longer exists is simply dropped at the next start
                }
            }
        }
    }

    private FsResult RecycleWithSafetyLink(string path, FileIdentity expected, OperationScope scope, string keep)
    {
        int rc;
        bool aborted;
        using (var h = OpenVerified(path, expected, scope, FILE_READ_ATTRIBUTES | SYNCHRONIZE, FILE_SHARE_READ | FILE_SHARE_DELETE, out var fail))
        {
            if (h is null)
            {
                return fail!;
            }

            if (!CreateHardLink(Win32Path.Extended(keep), Win32Path.Extended(path), IntPtr.Zero))
            {
                // No safety net (e.g. not NTFS): refuse rather than risk a permanent deletion.
                return FsResult.Fail(ReasonCodes.RecycleUnavailable, "safety link " + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture));
            }

            if (!SameObject(keep, expected, out _))
            {
                return FsResult.Fail(ReasonCodes.IdentityChanged, "safety link");
            }

            AfterSafetyLink?.Invoke(keep);

            var op = new SHFILEOPSTRUCT
            {
                Func = FO_DELETE,
                From = path + "\0\0",
                Flags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_NOCONFIRMMKDIR),
            };
            rc = SHFileOperation(ref op);
            aborted = op.AnyOperationsAborted;
        }

        // The verified handle is closed now, so a legacy delete-on-close has completed and the link count is final.
        var originalStillThere = GetFileAttributes(Win32Path.Extended(path)) != INVALID_FILE_ATTRIBUTES;
        if (!SameObject(keep, expected, out var links))
        {
            return FsResult.Fail(ReasonCodes.IoError, "safety link lost");
        }

        if (originalStillThere)
        {
            RemoveSafetyLink(keep, expected, minLinks: 2);
            return FsResult.Fail(ReasonCodes.IoError, "shell " + rc.ToString(CultureInfo.InvariantCulture) + (aborted ? " aborted" : string.Empty));
        }

        if (links >= 2)
        {
            // The other name is in the Recycle Bin: drop only our extra name, the bin keeps the data.
            return RemoveSafetyLink(keep, expected, minLinks: 2) ? FsResult.Ok : FsResult.Fail(ReasonCodes.IoError, "safety link left: " + keep);
        }

        // Windows deleted the file permanently: put it back where it was.
        return MoveFileEx(Win32Path.Extended(keep), Win32Path.Extended(path), 0)
            ? FsResult.Fail(ReasonCodes.RecycleUnavailable, "restored after permanent deletion by Windows")
            : FsResult.Fail(ReasonCodes.RecycleUnavailable, "kept as " + keep);
    }

    /// <summary>Why the Recycle Bin cannot take this file, or null when it can.</summary>
    internal static string? RecycleBinUnavailable(string path, long size)
    {
        var buf = new char[1024];
        if (!GetVolumePathName(path, buf, (uint)buf.Length))
        {
            return "volume";
        }

        var root = new string(buf).TrimEnd('\0');
        if (GetDriveType(root) != DRIVE_FIXED)
        {
            return "not a fixed drive";
        }

        const string policies = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
        foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
        {
            using var k = hive.OpenSubKey(policies);
            if (k?.GetValue("NoRecycleFiles") is int v && v != 0)
            {
                return "disabled by policy";
            }
        }

        var vol = new char[1024];
        if (GetVolumeNameForVolumeMountPoint(root, vol, (uint)vol.Length))
        {
            var name = new string(vol).TrimEnd('\0');
            var open = name.IndexOf('{', StringComparison.Ordinal);
            var close = name.IndexOf('}', StringComparison.Ordinal);
            if (open >= 0 && close > open)
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + name[open..(close + 1)]);
                if (k?.GetValue("NukeOnDelete") is int nuke && nuke != 0)
                {
                    return "disabled for this drive";
                }

                if (k?.GetValue("MaxCapacity") is int mb && mb > 0 && size > (long)mb * 1024 * 1024)
                {
                    return "file larger than the Recycle Bin";
                }
            }
        }

        return null;
    }

    private static bool SameObject(string path, FileIdentity expected, out int links)
    {
        links = 0;
        using var h = Open(path, FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, out _);
        if (h is null || !GetFileInformationByHandle(h, out var info) || (info.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
        {
            return false;
        }

        var id = IdentityOf(h, info);
        links = (int)info.NumberOfLinks;
        return string.Equals(id.VolumeSerial, expected.VolumeSerial, StringComparison.OrdinalIgnoreCase) && string.Equals(id.FileId, expected.FileId, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Removes the safety name only while another name of the same file still exists.</summary>
    private static bool RemoveSafetyLink(string keep, FileIdentity expected, int minLinks)
    {
        using var h = Open(keep, DELETE | FILE_READ_ATTRIBUTES | SYNCHRONIZE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, out _);
        if (h is null || !GetFileInformationByHandle(h, out var info) || info.NumberOfLinks < minLinks)
        {
            return false;
        }

        var id = IdentityOf(h, info);
        if (!string.Equals(id.FileId, expected.FileId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var disp = new FILE_DISPOSITION_INFO { DeleteFile = true };
        return SetFileInformationByHandle(h, FileDispositionInfo, ref disp, (uint)Marshal.SizeOf<FILE_DISPOSITION_INFO>());
    }

    public Stream OpenReadNoFollow(string canonicalPath)
    {
        var h = Open(canonicalPath, GENERIC_READ, FILE_SHARE_READ, out var err, sequential: true)
            ?? throw new IOException(Map(err), new Win32Exception(err));
        if (!GetFileInformationByHandle(h, out var info) || (info.FileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | CloudMask | FILE_ATTRIBUTE_DIRECTORY)) != 0)
        {
            h.Dispose();
            throw new IOException(ReasonCodes.ReparsePoint);
        }

        // Low I/O priority for scans and hashing: the user's own programs keep the disk first.
        var hint = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.WriteInt32(hint, IoPriorityHintLow);
            _ = SetFileInformationByHandle(h, FileIoPriorityHintInfo, hint, sizeof(int));
        }
        finally
        {
            Marshal.FreeHGlobal(hint);
        }

        return new FileStream(h, FileAccess.Read, 64 * 1024);
    }

    public FsResult EnsureDirectory(string canonicalPath, OperationScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var root = scope.AllowedRoots.FirstOrDefault(r => WindowsPath.IsSameOrUnder(canonicalPath, r));
        if (root is null)
        {
            return FsResult.Fail(ReasonCodes.OutsideAllowedScope);
        }

        if (HasReparsePointInPath(root))
        {
            return FsResult.Fail(ReasonCodes.ReparsePoint);
        }

        var parts = canonicalPath.Length > root.Length ? canonicalPath[(root.Length + 1)..].Split('\\') : [];
        var current = root;
        var rootAttr = GetFileAttributes(Win32Path.Extended(root));
        if (rootAttr == INVALID_FILE_ATTRIBUTES)
        {
            // The scope root is created by the app at start-up (e.g. the quarantine folder), never here.
            return FsResult.Fail(ReasonCodes.NotFound, "scope root missing");
        }

        foreach (var part in parts)
        {
            current = current + "\\" + part;
            var a = GetFileAttributes(Win32Path.Extended(current));
            if (a == INVALID_FILE_ATTRIBUTES)
            {
                if (!CreateDirectory(Win32Path.Extended(current), IntPtr.Zero) && Marshal.GetLastWin32Error() != ERROR_ALREADY_EXISTS)
                {
                    return FsResult.Fail(Map(Marshal.GetLastWin32Error()));
                }

                a = GetFileAttributes(Win32Path.Extended(current));
            }

            if ((a & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            {
                return FsResult.Fail(ReasonCodes.ReparsePoint);
            }

            if ((a & FILE_ATTRIBUTE_DIRECTORY) == 0)
            {
                return FsResult.Fail(ReasonCodes.NotAFolder);
            }
        }

        return FsResult.Ok;
    }

    public FsResult DeleteEmptyDirectory(string canonicalPath, OperationScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (!scope.ContainsStrictly(canonicalPath))
        {
            return FsResult.Fail(ReasonCodes.OutsideAllowedScope);
        }

        var a = GetFileAttributes(Win32Path.Extended(canonicalPath));
        if (a == INVALID_FILE_ATTRIBUTES)
        {
            return FsResult.Ok;
        }

        if ((a & FILE_ATTRIBUTE_REPARSE_POINT) != 0 || HasReparsePointInPath(canonicalPath))
        {
            return FsResult.Fail(ReasonCodes.ReparsePoint);
        }

        return RemoveDirectory(Win32Path.Extended(canonicalPath)) ? FsResult.Ok : FsResult.Fail(Map(Marshal.GetLastWin32Error()));
    }

    public long? GetFreeBytes(string canonicalPath)
    {
        var dir = canonicalPath;
        while (dir is not null && GetFileAttributes(Win32Path.Extended(dir)) == INVALID_FILE_ATTRIBUTES)
        {
            dir = WindowsPath.GetParent(dir);
        }

        return dir is not null && GetDiskFreeSpaceEx(dir.EndsWith('\\') ? dir : dir + "\\", out var free, out _, out _) ? (long)free : null;
    }

    public string? GetVolumeId(string canonicalPath)
    {
        var buf = new char[1024];
        var probe = canonicalPath;
        while (probe is not null && GetFileAttributes(Win32Path.Extended(probe)) == INVALID_FILE_ATTRIBUTES)
        {
            probe = WindowsPath.GetParent(probe);
        }

        if (probe is null || !GetVolumePathName(probe, buf, (uint)buf.Length))
        {
            return null;
        }

        var mount = new string(buf).TrimEnd('\0');
        var vol = new char[1024];
        return GetVolumeNameForVolumeMountPoint(mount, vol, (uint)vol.Length) ? new string(vol).TrimEnd('\0') : mount;
    }

    internal static FileIdentity IdentityOf(SafeFileHandle h, in BY_HANDLE_FILE_INFORMATION info)
    {
        string fileId;
        string volume;
        unsafe
        {
            if (GetFileInformationByHandleEx(h, FileIdInfoClass, out var idInfo, (uint)sizeof(FILE_ID_INFO)))
            {
                var bytes = new byte[16];
                for (var i = 0; i < 16; i++)
                {
                    bytes[i] = idInfo.FileId[i];
                }

                fileId = Convert.ToHexString(bytes);
                volume = idInfo.VolumeSerialNumber.ToString("X16", CultureInfo.InvariantCulture);
            }
            else
            {
                fileId = (((ulong)info.FileIndexHigh << 32) | info.FileIndexLow).ToString("X16", CultureInfo.InvariantCulture);
                volume = info.VolumeSerialNumber.ToString("X8", CultureInfo.InvariantCulture);
            }
        }

        var size = ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
        return new FileIdentity(volume, fileId, size, DateTime.FromFileTimeUtc(info.LastWriteTime.ToLong()).Ticks);
    }

    private static FileEntry? ProbeByAttributes(string canonicalPath)
    {
        // Could not open (e.g. access denied): report what attributes say, without identity, so it is never acted on.
        var a = GetFileAttributes(Win32Path.Extended(canonicalPath));
        if (a == INVALID_FILE_ATTRIBUTES)
        {
            return null;
        }

        return new FileEntry(canonicalPath, 0, DateTime.MinValue, Flags(a), null, 1);
    }

    private static EntryFlags Flags(uint a)
    {
        var f = EntryFlags.None;
        if ((a & FILE_ATTRIBUTE_DIRECTORY) != 0)
        {
            f |= EntryFlags.Directory;
        }

        if ((a & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
        {
            f |= EntryFlags.ReparsePoint;
        }

        if ((a & FILE_ATTRIBUTE_HIDDEN) != 0)
        {
            f |= EntryFlags.Hidden;
        }

        if ((a & FILE_ATTRIBUTE_SYSTEM) != 0)
        {
            f |= EntryFlags.System;
        }

        if ((a & FILE_ATTRIBUTE_READONLY) != 0)
        {
            f |= EntryFlags.ReadOnly;
        }

        if ((a & CloudMask) != 0)
        {
            f |= EntryFlags.CloudPlaceholder;
        }

        return f;
    }

    private static FileEntry? Describe(string canonicalPath, SafeFileHandle h)
    {
        if (!GetFileInformationByHandle(h, out var info))
        {
            return null;
        }

        var flags = Flags(info.FileAttributes);
        var isDir = flags.HasFlag(EntryFlags.Directory);
        var id = isDir ? (FileIdentity?)null : IdentityOf(h, info);
        var size = isDir ? 0 : ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
        return new FileEntry(canonicalPath, size, DateTime.FromFileTimeUtc(info.LastWriteTime.ToLong()), flags, id, (int)info.NumberOfLinks);
    }

    private SafeFileHandle? OpenVerified(string path, FileIdentity expected, OperationScope scope, uint access, uint share, out FsResult? fail)
    {
        fail = null;
        if (!scope.ContainsStrictly(path))
        {
            fail = FsResult.Fail(ReasonCodes.OutsideAllowedScope);
            return null;
        }

        if (HasReparsePointInPath(WindowsPath.GetParent(path)!))
        {
            fail = FsResult.Fail(ReasonCodes.ReparsePoint);
            return null;
        }

        var h = Open(path, access, share, out var err);
        if (h is null)
        {
            fail = FsResult.Fail(Map(err));
            return null;
        }

        if (!GetFileInformationByHandle(h, out var info))
        {
            h.Dispose();
            fail = FsResult.Fail(ReasonCodes.IoError);
            return null;
        }

        string? code = null;
        if ((info.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
        {
            code = ReasonCodes.ReparsePoint;
        }
        else if ((info.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
        {
            code = ReasonCodes.ProtectedLocation;
        }
        else if ((info.FileAttributes & CloudMask) != 0)
        {
            code = ReasonCodes.CloudPlaceholder;
        }
        else if (info.NumberOfLinks > 1)
        {
            code = ReasonCodes.HardLink;
        }
        else if (!IdentityOf(h, info).SameObjectAndContent(expected))
        {
            code = ReasonCodes.IdentityChanged;
        }
        else if (!FinalPathEquals(h, path))
        {
            code = ReasonCodes.FinalPathMismatch;
        }

        if (code is not null)
        {
            h.Dispose();
            fail = FsResult.Fail(code);
            return null;
        }

        return h;
    }

    private static SafeFileHandle? Open(string canonical, uint access, uint share, out int error, bool directory = false, bool sequential = false)
    {
        var flags = FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS;
        if (sequential)
        {
            flags |= FILE_FLAG_SEQUENTIAL_SCAN;
        }

        _ = directory;
        var h = CreateFile(Win32Path.Extended(canonical), access, share, IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);
        if (h.IsInvalid)
        {
            error = Marshal.GetLastWin32Error();
            h.Dispose();
            return null;
        }

        error = 0;
        return h;
    }

    private static string? FinalPath(SafeFileHandle h)
    {
        var buf = new char[33_000];
        var n = GetFinalPathNameByHandle(h, buf, (uint)buf.Length, 0);
        return n == 0 || n >= buf.Length ? null : Win32Path.FromFinal(new string(buf, 0, (int)n));
    }

    private static bool FinalPathEquals(SafeFileHandle h, string canonical)
    {
        var f = FinalPath(h);
        return f is not null && f.Equals(canonical, StringComparison.OrdinalIgnoreCase);
    }

    private static bool Rename(SafeFileHandle file, SafeFileHandle dir, string newName, string fullDestination, out int error)
    {
        if (RenameCore(file, dir.DangerousGetHandle(), newName, out error))
        {
            return true;
        }

        if (error == ERROR_INVALID_PARAMETER)
        {
            return RenameCore(file, IntPtr.Zero, Win32Path.Extended(fullDestination), out error);
        }

        return false;
    }

    private static bool RenameCore(SafeFileHandle file, IntPtr root, string name, out int error)
    {
        // FILE_RENAME_INFO (x64): Flags/ReplaceIfExists @0, RootDirectory @8, FileNameLength @16, FileName @20.
        var nameBytes = name.Length * 2;
        var size = 20 + nameBytes + 2;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            for (var i = 0; i < size; i++)
            {
                Marshal.WriteByte(buf, i, 0);
            }

            Marshal.WriteInt32(buf, 0, 0); // ReplaceIfExists = FALSE: never overwrite.
            Marshal.WriteIntPtr(buf, 8, root);
            Marshal.WriteInt32(buf, 16, nameBytes);
            Marshal.Copy(name.ToCharArray(), 0, buf + 20, name.Length);
            if (SetFileInformationByHandle(file, FileRenameInfo, buf, (uint)size))
            {
                error = 0;
                return true;
            }

            error = Marshal.GetLastWin32Error();
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static string Map(int win32) => win32 switch
    {
        ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND => ReasonCodes.NotFound,
        ERROR_ACCESS_DENIED => ReasonCodes.AccessDenied,
        ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION => ReasonCodes.InUse,
        ERROR_DISK_FULL or ERROR_HANDLE_DISK_FULL => ReasonCodes.DiskFull,
        ERROR_FILE_EXISTS or ERROR_ALREADY_EXISTS => ReasonCodes.DestinationExists,
        ERROR_NOT_SAME_DEVICE => ReasonCodes.DifferentVolume,
        _ => ReasonCodes.IoError,
    };
}
