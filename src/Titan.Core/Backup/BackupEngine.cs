using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VoltMachyne.Titan.Core.Storage;

namespace VoltMachyne.Titan.Core.Backup;

public sealed record BackupFileRecord(string RelativePath, long Size, string Sha256, DateTime LastWriteUtc);

public sealed record BackupManifest(int SchemaVersion, string App, DateTimeOffset CreatedUtc, string SourceFolder, IReadOnlyList<BackupFileRecord> Files, IReadOnlyList<string> Skipped)
{
    public const string FileName = "titan-backup-manifest.json";

    public long TotalBytes => Files.Sum(f => f.Size);

    public string ContentHash()
    {
        var sb = new StringBuilder();
        foreach (var f in Files.OrderBy(f => f.RelativePath, StringComparer.Ordinal))
        {
            sb.Append(f.RelativePath).Append('|').Append(f.Size).Append('|').Append(f.Sha256).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }
}

public sealed record BackupResult(bool Success, string Code, BackupManifest? Manifest, int FilesCopied, long BytesCopied);

public sealed record VerifyResult(bool Success, int Checked, IReadOnlyList<string> Missing, IReadOnlyList<string> Corrupted);

/// <summary>Host file-system access used by the backup engine (System.IO in production, fault injection in tests).</summary>
public interface IBackupIo
{
    IEnumerable<(string Relative, long Size, DateTime LastWriteUtc, bool IsLink)> EnumerateFiles(string root, CancellationToken cancellationToken);

    Stream OpenRead(string path);

    Stream CreateNew(string path);

    bool FileExists(string path);

    bool DirectoryExistsAndNotEmpty(string path);

    void CreateDirectory(string path);

    void DeleteOwnPartialFile(string path);

    /// <summary>Removes a folder only if it is empty (one this backup made and emptied again). Never anything inside it.</summary>
    void DeleteOwnEmptyDirectory(string path)
    {
    }

    long? FreeBytes(string path);

    /// <summary>True when the path (file or folder) is a symlink, junction or other reparse point.</summary>
    bool IsReparsePoint(string path) => false;
}

public sealed class LocalBackupIo : IBackupIo
{
    public bool IsReparsePoint(string path)
    {
        try
        {
            return (File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true; // unknown: treat as unsafe
        }
    }

    public IEnumerable<(string Relative, long Size, DateTime LastWriteUtc, bool IsLink)> EnumerateFiles(string root, CancellationToken cancellationToken)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        var opts = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0, RecurseSubdirectories = false };
        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            List<FileSystemInfo>? entries = null;
            try
            {
                entries = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", opts).ToList();
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) && !string.Equals(dir, root, StringComparison.OrdinalIgnoreCase))
            {
                // A folder that cannot be read is never silently left out: it is listed among the skipped items (below).
            }

            if (entries is null)
            {
                yield return (Path.GetRelativePath(root, dir), 0, DateTime.MinValue, true);
                continue;
            }

            foreach (var info in entries)
            {
                var rel = Path.GetRelativePath(root, info.FullName);
                var link = (info.Attributes & FileAttributes.ReparsePoint) != 0;
                if (info is DirectoryInfo)
                {
                    if (link)
                    {
                        yield return (rel, 0, info.LastWriteTimeUtc, true);
                    }
                    else
                    {
                        stack.Push(info.FullName);
                    }

                    continue;
                }

                // An online-only cloud file (OneDrive and the like) is never read: reading it would download it onto this disk.
                // Listed as skipped, like a link.
                var skip = link || (info.Attributes & CloudOnly) != 0;
                yield return (rel, skip ? 0 : ((FileInfo)info).Length, info.LastWriteTimeUtc, skip);
            }
        }
    }

    /// <summary>Offline, recall-on-open (0x40000) and recall-on-data-access (0x400000): the content is not on this disk.</summary>
    private const FileAttributes CloudOnly = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    public Stream OpenRead(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.SequentialScan);

    public Stream CreateNew(string path) => new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024);

    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExistsAndNotEmpty(string path)
    {
        try
        {
            return Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true; // cannot look inside: treated as not empty, so nothing is written there
        }
    }

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public void DeleteOwnPartialFile(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public void DeleteOwnEmptyDirectory(string path)
    {
        if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
        {
            Directory.Delete(path, recursive: false);
        }
    }

    public long? FreeBytes(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return root is null ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// Backup with manifest and SHA-256 per file. Writes only into a NEW or EMPTY destination folder, never
/// overwrites, verifies every copied file, and removes only its own partial file if the disk fills up.
/// Links/junctions inside the source are not followed (listed as skipped).
/// </summary>
public sealed class BackupEngine
{
    private readonly IBackupIo _io;
    private readonly TimeProvider _time;

    /// <summary>Optional CPU budget for copying and hashing (the app passes its governor).</summary>
    public Resources.ResourceGovernor? Governor { get; init; }

    public BackupEngine(IBackupIo io, TimeProvider? time = null)
    {
        _io = io;
        _time = time ?? TimeProvider.System;
    }

    public static bool IsDiskFull(IOException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        var code = ex.HResult & 0xFFFF;
        return code is 112 or 39;
    }

    public async Task<BackupResult> CreateAsync(string source, string destination, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (_io.DirectoryExistsAndNotEmpty(destination))
        {
            return new BackupResult(false, "backup.destination-not-empty", null, 0, 0);
        }

        // A folder the user chose (empty) stays even if the backup is stopped; only folders this backup made are removed.
        _destinationExisted = Directory.Exists(destination);

        if (IsSameOrInside(destination, source) || IsSameOrInside(source, destination))
        {
            return new BackupResult(false, "backup.destination-inside-source", null, 0, 0);
        }

        if (!Directory.Exists(source))
        {
            return new BackupResult(false, "backup.source-missing", null, 0, 0);
        }

        List<(string Relative, long Size, DateTime LastWriteUtc, bool IsLink)> files;
        try
        {
            files = _io.EnumerateFiles(source, cancellationToken).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new BackupResult(false, "backup.source-unreadable", null, 0, 0);
        }

        var regular = files.Where(f => !f.IsLink).ToList();
        var skipped = files.Where(f => f.IsLink).Select(f => f.Relative).ToList();
        var total = regular.Sum(f => f.Size);
        var free = _io.FreeBytes(destination);
        if (free is not null && free < total + (16 * 1024 * 1024))
        {
            return new BackupResult(false, "backup.not-enough-space", null, 0, 0);
        }

        try
        {
            _io.CreateDirectory(destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new BackupResult(false, "backup.write-failed", null, 0, 0);
        }

        var records = new List<BackupFileRecord>();
        var written = new List<string>();
        long done = 0;
        foreach (var f in regular)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                RemoveOwnCopies(destination, written); // stopped between two files: same as during one
                cancellationToken.ThrowIfCancellationRequested();
            }

            var src = Path.Combine(source, f.Relative);
            var dst = Path.Combine(destination, "data", f.Relative);
            string hash;
            var created = new System.Runtime.CompilerServices.StrongBox<bool>();
            try
            {
                NoteNewFolders(Path.GetDirectoryName(dst)!, destination);
                _io.CreateDirectory(Path.GetDirectoryName(dst)!);
                hash = await CopyWithHashAsync(src, dst, cancellationToken, created).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopped (TITAN closing): an unfinished backup is no backup (no list of files, nothing verified). What this
                // run wrote is removed, so the destination is empty again and the same folder can be used next time.
                if (created.Value)
                {
                    TryDeletePartial(dst);
                }

                RemoveOwnCopies(destination, written);
                throw;
            }
            catch (IOException ex) when (IsDiskFull(ex))
            {
                if (created.Value)
                {
                    TryDeletePartial(dst);
                }

                RemoveOwnCopies(destination, written); // a half backup cannot be restored: the space is given back
                return new BackupResult(false, "backup.disk-full", null, 0, 0);
            }
            catch (IOException)
            {
                if (created.Value)
                {
                    TryDeletePartial(dst);
                }

                skipped.Add(f.Relative);
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                if (created.Value)
                {
                    TryDeletePartial(dst); // the copy was made but the original could not be read: no empty stand-in
                }

                skipped.Add(f.Relative);
                continue;
            }

            written.Add(dst);
            records.Add(new BackupFileRecord(f.Relative.Replace('\\', '/'), f.Size, hash, f.LastWriteUtc));
            done += f.Size;
            progress?.Report(total == 0 ? 1 : (double)done / total);
        }

        var manifest = new BackupManifest(1, "PC OPTIMIZER PRO - TITAN EDITION", _time.GetUtcNow(), source, records, skipped);
        try
        {
            AtomicFile.WriteJson(Path.Combine(destination, BackupManifest.FileName), manifest);
        }
        catch (IOException ex) when (IsDiskFull(ex))
        {
            TryDeletePartial(Path.Combine(destination, BackupManifest.FileName));
            RemoveOwnCopies(destination, written);
            return new BackupResult(false, "backup.disk-full", null, 0, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeletePartial(Path.Combine(destination, BackupManifest.FileName));
            RemoveOwnCopies(destination, written);
            return new BackupResult(false, "backup.write-failed", null, 0, 0);
        }

        VerifyResult verify;
        try
        {
            verify = await VerifyAsync(destination, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopped during the final check: a backup never verified is not offered as one. The list goes first (so the
            // folder can never pass as a backup), then every copy, as when stopped during the copy.
            TryDeletePartial(Path.Combine(destination, BackupManifest.FileName));
            RemoveOwnCopies(destination, written);
            throw;
        }

        return new BackupResult(verify.Success, verify.Success ? "ok" : "backup.verify-failed", manifest, records.Count, done);
    }

    private bool _destinationExisted;

    /// <summary>Folders this backup created (never one that was there before): removed again, once empty, if it stops.</summary>
    private readonly List<string> _madeFolders = [];

    private void NoteNewFolders(string dir, string destination)
    {
        for (var d = dir; d is not null && d.Length > destination.Length && !Directory.Exists(d); d = Path.GetDirectoryName(d))
        {
            _madeFolders.Add(d);
        }
    }

    /// <summary>Removes the copies this backup made, then the folders it emptied (never a folder with anything else in it).</summary>
    private void RemoveOwnCopies(string destination, List<string> written)
    {
        foreach (var f in written)
        {
            TryDeletePartial(f);
        }

        var dirs = written.Select(Path.GetDirectoryName).OfType<string>().SelectMany(d => Ancestors(d, destination)).Concat(_madeFolders)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(d => d.Length).Append(Path.Combine(destination, "data"));
        if (!_destinationExisted)
        {
            dirs = dirs.Append(destination); // made by this backup: removed once empty; one the user chose stays
        }

        foreach (var d in dirs)
        {
            try
            {
                _io.DeleteOwnEmptyDirectory(d);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        static IEnumerable<string> Ancestors(string dir, string stop)
        {
            for (var d = dir; d is not null && d.Length > stop.Length; d = Path.GetDirectoryName(d))
            {
                yield return d;
            }
        }
    }

    private void TryDeletePartial(string path)
    {
        try
        {
            _io.DeleteOwnPartialFile(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static BackupManifest? ReadManifest(string backupFolder)
    {
        var f = Path.Combine(backupFolder, BackupManifest.FileName);
        if (!File.Exists(f))
        {
            return null;
        }

        try
        {
            // A damaged or hand-edited manifest is "no valid backup here", never a crash.
            var m = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(f), AtomicFile.JsonOptions);
            if (m?.Files is null || m.Files.Any(x => x is null || x.RelativePath is null || x.Sha256 is null))
            {
                return null;
            }

            // Two entries for the same file (any case, either slash) are a tampered manifest: never half-restored.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return m.Files.All(x => seen.Add(x.RelativePath.Replace('\\', '/').TrimEnd('/'))) ? m with { Skipped = m.Skipped ?? [] } : null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null; // damaged, or unreadable right now: «no valid backup here», never a crash
        }
    }

    /// <summary>
    /// A manifest entry is only accepted as a plain relative path that stays inside the folder: no "..", ".", empty parts,
    /// drive letters, colons (alternate streams), rooted or UNC paths, control characters — with "/" and "\" both treated as separators.
    /// </summary>
    public static bool IsSafeRelativePath(string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Length > 4096 || relative.Any(c => c < 32 || c is ':' or '*' or '?' or '"' or '<' or '>' or '|'))
        {
            return false;
        }

        var parts = relative.Split('/', '\\');
        return parts.All(seg => seg.Length > 0 && seg is not (".." or ".") && !seg.EndsWith('.') && !seg.EndsWith(' ') && seg.Trim().Length > 0);
    }

    /// <summary>Joins a checked relative path to a root and proves the result is still under the root after canonicalisation.</summary>
    internal static string? SafeJoin(string root, string relative)
    {
        if (!IsSafeRelativePath(relative))
        {
            return null;
        }

        var full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
        var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(r, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ? full : null;
    }

    public async Task<VerifyResult> VerifyAsync(string backupFolder, CancellationToken cancellationToken)
    {
        var m = ReadManifest(backupFolder);
        if (m is null)
        {
            return new VerifyResult(false, 0, ["manifest"], []);
        }

        var unsafeEntries = m.Files.Where(f => SafeJoin(Path.Combine(backupFolder, "data"), f.RelativePath) is null).Select(f => f.RelativePath).ToList();
        if (unsafeEntries.Count > 0)
        {
            return new VerifyResult(false, m.Files.Count, [], unsafeEntries);
        }

        var missing = new List<string>();
        var bad = new List<string>();
        foreach (var f in m.Files)
        {
            var p = SafeJoin(Path.Combine(backupFolder, "data"), f.RelativePath)!;
            if (!_io.FileExists(p))
            {
                missing.Add(f.RelativePath);
                continue;
            }

            string h;
            try
            {
                await using var s = _io.OpenRead(p);
                h = await Utilities.Checksum.ComputeAsync(s, Utilities.HashAlgorithmKind.Sha256, null, cancellationToken, throttle: Governor is null ? null : Governor.ThrottleAsync).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                missing.Add(f.RelativePath); // cannot be read now: it does not count as verified
                continue;
            }

            if (!h.Equals(f.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                bad.Add(f.RelativePath);
            }
        }

        return new VerifyResult(missing.Count == 0 && bad.Count == 0, m.Files.Count, missing, bad);
    }

    /// <summary>Restores into a NEW or EMPTY folder (never over the original files) and verifies each hash.</summary>
    public async Task<BackupResult> RestoreAsync(string backupFolder, string target, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var m = ReadManifest(backupFolder);
        if (m is null)
        {
            return new BackupResult(false, "backup.manifest-missing", null, 0, 0);
        }

        if (_io.DirectoryExistsAndNotEmpty(target))
        {
            return new BackupResult(false, "backup.restore-target-not-empty", m, 0, 0);
        }

        // Every entry is checked before anything is written, the target folder included: a tampered manifest is
        // refused whole and leaves nothing behind.
        if (m.Files.Any(f => f.Size < 0 || SafeJoin(target, f.RelativePath) is null || SafeJoin(Path.Combine(backupFolder, "data"), f.RelativePath) is null))
        {
            return new BackupResult(false, "backup.manifest-traversal", m, 0, 0);
        }

        // Room checked first, as for a backup: a restore never fills the drive half-way.
        var free = _io.FreeBytes(target);
        if (free is { } room && room < m.Files.Sum(f => f.Size) + (64L * 1024 * 1024))
        {
            return new BackupResult(false, "backup.not-enough-space", m, 0, 0);
        }

        try
        {
            _io.CreateDirectory(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new BackupResult(false, "backup.restore-failed", m, 0, 0);
        }

        var verify = await VerifyAsync(backupFolder, cancellationToken).ConfigureAwait(false);
        if (!verify.Success)
        {
            return new BackupResult(false, "backup.verify-failed", m, 0, 0);
        }

        long done = 0;
        var n = 0;
        foreach (var f in m.Files)
        {
            var dst = SafeJoin(target, f.RelativePath);
            var srcPath = SafeJoin(Path.Combine(backupFolder, "data"), f.RelativePath);
            if (dst is null || srcPath is null)
            {
                return new BackupResult(false, "backup.manifest-traversal", m, n, done);
            }

            try
            {
                _io.CreateDirectory(Path.GetDirectoryName(dst)!);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new BackupResult(false, "backup.restore-failed", m, n, done);
            }

            // A folder on the way that turned into a junction or symlink would lead outside: stop.
            if (AnyReparsePointBetween(target, dst) || _io.IsReparsePoint(srcPath))
            {
                return new BackupResult(false, "backup.manifest-traversal", m, n, done);
            }

            if (_io.FileExists(dst))
            {
                return new BackupResult(false, "backup.restore-failed", m, n, done); // never overwritten
            }

            var created = new System.Runtime.CompilerServices.StrongBox<bool>();
            try
            {
                var h = await CopyWithHashAsync(srcPath, dst, cancellationToken, created).ConfigureAwait(false);
                if (!h.Equals(f.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeletePartial(dst); // never a file with other content under the original name
                    return new BackupResult(false, "backup.restore-hash-mismatch", m, n, done);
                }
            }
            catch (OperationCanceledException)
            {
                if (created.Value)
                {
                    TryDeletePartial(dst); // stopped (TITAN closing): never a cut-off file under the real name
                }

                throw;
            }
            catch (IOException ex) when (IsDiskFull(ex))
            {
                if (created.Value)
                {
                    TryDeletePartial(dst);
                }

                return new BackupResult(false, "backup.restore-disk-full", m, n, done);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (created.Value)
                {
                    TryDeletePartial(dst); // created by this restore: never one another program put there first
                }

                return new BackupResult(false, "backup.restore-failed", m, n, done);
            }

            n++;
            done += f.Size;
            progress?.Report(m.TotalBytes == 0 ? 1 : (double)done / m.TotalBytes);
        }

        return new BackupResult(true, "ok", m, n, done);
    }

    private bool AnyReparsePointBetween(string root, string file)
    {
        if (_io.IsReparsePoint(root))
        {
            return true;
        }

        var dir = Path.GetDirectoryName(file);
        var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        while (dir is not null && dir.Length > r.Length)
        {
            if (_io.IsReparsePoint(dir))
            {
                return true;
            }

            dir = Path.GetDirectoryName(dir);
        }

        return false;
    }

    /// <param name="created">Set as soon as this call has created <paramref name="dst"/>: only then may a failure delete it
    /// (a file another program put there first is never ours to remove).</param>
    private async Task<string> CopyWithHashAsync(string src, string dst, CancellationToken ct, System.Runtime.CompilerServices.StrongBox<bool> created)
    {
        await using var output = _io.CreateNew(dst);
        created.Value = true;
        await using var input = _io.OpenRead(src);
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[128 * 1024];
        int n;
        while ((n = await input.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            h.AppendData(buf, 0, n);
            await output.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
            if (Governor is not null)
            {
                await Governor.ThrottleAsync(ct).ConfigureAwait(false);
            }
        }

        await output.FlushAsync(ct).ConfigureAwait(false);
        return Convert.ToHexString(h.GetHashAndReset());
    }

    private static bool IsSameOrInside(string a, string b)
    {
        var fa = Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fb = Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return fa.StartsWith(fb, StringComparison.OrdinalIgnoreCase);
    }
}
