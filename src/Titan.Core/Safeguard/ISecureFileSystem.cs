namespace VoltMachyne.Titan.Core.Safeguard;

[Flags]
public enum EntryFlags
{
    None = 0,
    Directory = 1,
    ReparsePoint = 2,
    Hidden = 4,
    System = 8,
    ReadOnly = 16,

    /// <summary>Cloud placeholder: reading it would trigger a download (Offline / Recall-on-open / Recall-on-data-access).</summary>
    CloudPlaceholder = 32,
}

public sealed record FileEntry(string Path, long Size, DateTime LastWriteUtc, EntryFlags Flags, FileIdentity? Identity, int LinkCount)
{
    public bool IsDirectory => Flags.HasFlag(EntryFlags.Directory);

    public bool IsReparsePoint => Flags.HasFlag(EntryFlags.ReparsePoint);

    public bool IsCloudPlaceholder => Flags.HasFlag(EntryFlags.CloudPlaceholder);
}

public sealed record FsResult(bool Success, string ReasonCode, string? Detail = null)
{
    public static readonly FsResult Ok = new(true, ReasonCodes.Ok);

    public static FsResult Fail(string code, string? detail = null) => new(false, code, detail);
}

/// <summary>
/// File-system primitives used by Safeguard X. Implementations MUST:
/// never follow reparse points, verify the identity of the object on an open handle before acting,
/// refuse objects with more than one hard link, and verify the handle's final path is still inside the scope.
/// </summary>
public interface ISecureFileSystem
{
    /// <summary>Returns entry information without following reparse points, or null if missing.</summary>
    FileEntry? Probe(string canonicalPath);

    /// <summary>True when the path or any ancestor (below the drive root) is a reparse point (symlink, junction, mount point...).</summary>
    bool HasReparsePointInPath(string canonicalPath);

    /// <summary>
    /// Enumerates entries below a directory. Reparse points are reported but never descended into.
    /// With <paramref name="withIdentity"/> false, entries carry no identity and LinkCount 0 (unknown): cheaper, for size-only analysis.
    /// </summary>
    IEnumerable<FileEntry> Enumerate(string canonicalDirectory, bool recursive, CancellationToken cancellationToken, bool withIdentity = true);

    /// <summary>Moves a file after verifying its identity on the handle. Destination must not exist.</summary>
    FsResult MoveVerified(string source, FileIdentity expected, string destination, OperationScope sourceScope, OperationScope destinationScope);

    /// <summary>Permanently deletes a file after verifying identity on the handle.</summary>
    FsResult DeleteVerified(string path, FileIdentity expected, OperationScope scope);

    /// <summary>Sends a file to the Recycle Bin after verifying identity (path-based shell API; identity re-checked just before).</summary>
    FsResult RecycleVerified(string path, FileIdentity expected, OperationScope scope);

    /// <summary>Opens a file for reading without following reparse points (used for hashing). Cloud placeholders are refused.</summary>
    Stream OpenReadNoFollow(string canonicalPath);

    /// <summary>Creates a directory (and parents) inside the given scope; reparse points along the way are refused.</summary>
    FsResult EnsureDirectory(string canonicalPath, OperationScope scope);

    /// <summary>Removes an empty directory inside the scope (never recursive).</summary>
    FsResult DeleteEmptyDirectory(string canonicalPath, OperationScope scope);

    /// <summary>Free bytes on the volume holding the path, or null if unknown.</summary>
    long? GetFreeBytes(string canonicalPath);

    /// <summary>Volume identifier used to decide whether a handle-based rename is possible.</summary>
    string? GetVolumeId(string canonicalPath);
}
