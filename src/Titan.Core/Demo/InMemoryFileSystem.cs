using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.Demo;

/// <summary>
/// Deterministic Windows-like file system used by policy tests on any host. Mirrors the contract of the real
/// Windows implementation and records every mutation so tests can assert nothing escaped the sandbox.
/// </summary>
public sealed class InMemoryFileSystem : ISecureFileSystem
{
    private readonly Dictionary<string, Node> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private long _nextId = 1000;

    public InMemoryFileSystem()
    {
        foreach (var d in new[] { "C:\\", "D:\\" })
        {
            _nodes[d] = new Node { IsDir = true, Id = _nextId++ };
        }
    }

    public List<string> Mutations { get; } = [];

    public Dictionary<char, string> VolumeIds { get; } = new() { ['C'] = "VOL-C", ['D'] = "VOL-D" };

    public long FreeBytes { get; set; } = 100L * 1024 * 1024 * 1024;

    public DateTime Now { get; set; } = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    public void AddDirectory(string path, bool reparse = false)
    {
        EnsureParents(path);
        _nodes[path] = new Node { IsDir = true, Reparse = reparse, Id = _nextId++, LastWrite = Now };
    }

    /// <summary>A second name for the same file (NTFS hard link): same identity, link count raised on both names.</summary>
    public void AddHardLink(string existing, string link)
    {
        var n = _nodes[existing];
        n.Links++;
        EnsureParents(link);
        _nodes[link] = n;
    }

    public void AddFile(string path, long size = 100, DateTime? lastWrite = null, bool reparse = false, int links = 1, bool placeholder = false, bool locked = false)
    {
        EnsureParents(path);
        _nodes[path] = new Node { Size = size, LastWrite = lastWrite ?? Now.AddDays(-10), Reparse = reparse, Links = links, Placeholder = placeholder, Locked = locked, Id = _nextId++ };
    }

    public void Touch(string path, long newSize) => _nodes[path].Size = newSize;

    public void ReplaceWithNewObject(string path)
    {
        var n = _nodes[path];
        _nodes[path] = new Node { Size = n.Size, LastWrite = n.LastWrite, Id = _nextId++ };
    }

    public void SetLocked(string path, bool locked) => _nodes[path].Locked = locked;

    public void SetReparse(string path, bool reparse) => _nodes[path].Reparse = reparse;

    public bool Exists(string path) => _nodes.ContainsKey(path);

    /// <summary>A file deleted by someone else (Explorer, another program): no mutation is recorded for TITAN.</summary>
    public void RemoveOutside(string path) => _nodes.Remove(path);

    public IEnumerable<string> AllPaths => _nodes.Keys;

    /// <summary>Called on each <see cref="Probe"/> (tests: on which thread the disk is asked).</summary>
    public Action<string>? OnProbe { get; set; }

    public FileEntry? Probe(string canonicalPath)
    {
        OnProbe?.Invoke(canonicalPath);
        if (!_nodes.TryGetValue(canonicalPath, out var n))
        {
            return null;
        }

        return ToEntry(canonicalPath, n);
    }

    public bool HasReparsePointInPath(string canonicalPath)
    {
        var p = canonicalPath;
        while (p is not null && !WindowsPath.IsDriveRoot(p))
        {
            if (_nodes.TryGetValue(p, out var n) && n.Reparse)
            {
                return true;
            }

            p = WindowsPath.GetParent(p);
        }

        return false;
    }

    /// <summary>Called on each folder listing (simulates a slow drive in tests).</summary>
    public Action<string>? OnEnumerate { get; set; }

    public IEnumerable<FileEntry> Enumerate(string canonicalDirectory, bool recursive, CancellationToken cancellationToken, bool withIdentity = true)
    {
        OnEnumerate?.Invoke(canonicalDirectory);
        var prefix = canonicalDirectory.TrimEnd('\\') + "\\";
        foreach (var kv in _nodes.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase).ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var rel = kv.Key[prefix.Length..];
            if (!recursive && rel.Contains('\\', StringComparison.Ordinal))
            {
                continue;
            }

            // Never descend below a reparse point.
            var under = false;
            var parent = WindowsPath.GetParent(kv.Key);
            while (parent is not null && parent.Length > prefix.Length - 1)
            {
                if (_nodes.TryGetValue(parent, out var pn) && pn.Reparse)
                {
                    under = true;
                    break;
                }

                parent = WindowsPath.GetParent(parent);
            }

            if (!under)
            {
                var e = ToEntry(kv.Key, kv.Value);
                yield return withIdentity ? e : e with { Identity = null, LinkCount = 0 };
            }
        }
    }

    public FsResult MoveVerified(string source, FileIdentity expected, string destination, OperationScope sourceScope, OperationScope destinationScope)
    {
        var v = VerifyHandle(source, expected, sourceScope);
        if (!v.Success)
        {
            return v;
        }

        if (!destinationScope.ContainsStrictly(destination) || HasReparsePointInPath(WindowsPath.GetParent(destination)!))
        {
            return FsResult.Fail(ReasonCodes.FinalPathMismatch);
        }

        // Like NTFS: a name that differs only in letter case is the same file, which may be renamed to it.
        var caseOnly = source.Equals(destination, StringComparison.OrdinalIgnoreCase) && !source.Equals(destination, StringComparison.Ordinal);
        if (!caseOnly && _nodes.ContainsKey(destination))
        {
            return FsResult.Fail(ReasonCodes.DestinationExists);
        }

        if (!_nodes.TryGetValue(WindowsPath.GetParent(destination)!, out var dp) || !dp.IsDir)
        {
            return FsResult.Fail(ReasonCodes.NotFound);
        }

        if (char.ToUpperInvariant(source[0]) != char.ToUpperInvariant(destination[0]))
        {
            return FsResult.Fail(ReasonCodes.DifferentVolume);
        }

        var n = _nodes[source];
        _nodes.Remove(source);
        _nodes[destination] = n;
        Mutations.Add(source);
        Mutations.Add(destination);
        if (FailAfterMove)
        {
            FailAfterMove = false;
            return FsResult.Fail(ReasonCodes.FinalPathMismatch, "after rename");
        }

        return FsResult.Ok;
    }

    /// <summary>Test hook: the next move happens, then its final check fails (as Windows can report after a rename).</summary>
    public bool FailAfterMove { get; set; }

    public FsResult DeleteVerified(string path, FileIdentity expected, OperationScope scope)
    {
        var v = VerifyHandle(path, expected, scope);
        if (!v.Success)
        {
            return v;
        }

        _nodes.Remove(path);
        Mutations.Add(path);
        return FsResult.Ok;
    }

    public FsResult RecycleVerified(string path, FileIdentity expected, OperationScope scope) => DeleteVerified(path, expected, scope);

    public Stream OpenReadNoFollow(string canonicalPath)
    {
        if (!_nodes.TryGetValue(canonicalPath, out var n))
        {
            throw new FileNotFoundException(ReasonCodes.NotFound, canonicalPath); // as Windows does
        }

        if (n.Reparse || n.Placeholder)
        {
            throw new IOException(ReasonCodes.ReparsePoint);
        }

        return new MemoryStream(n.Content ?? new byte[n.Size]);
    }

    public void SetContent(string path, byte[] content)
    {
        var n = _nodes[path];
        n.Content = content;
        n.Size = content.Length;
    }

    public FsResult EnsureDirectory(string canonicalPath, OperationScope scope)
    {
        if (!scope.ContainsStrictly(canonicalPath) && !scope.AllowedRoots.Any(r => r.Equals(canonicalPath, StringComparison.OrdinalIgnoreCase)))
        {
            return FsResult.Fail(ReasonCodes.OutsideAllowedScope);
        }

        if (HasReparsePointInPath(canonicalPath))
        {
            return FsResult.Fail(ReasonCodes.ReparsePoint);
        }

        if (!scope.AllowedRoots.Any(r => WindowsPath.IsSameOrUnder(canonicalPath, r) && _nodes.ContainsKey(r)))
        {
            return FsResult.Fail(ReasonCodes.NotFound, "scope root missing");
        }

        for (var p = canonicalPath; p is not null; p = WindowsPath.GetParent(p))
        {
            if (_nodes.TryGetValue(p, out var n) && !n.IsDir)
            {
                return FsResult.Fail(ReasonCodes.NotAFolder); // as Windows: a file now stands where a folder was
            }
        }

        if (!_nodes.ContainsKey(canonicalPath))
        {
            EnsureParents(canonicalPath);
            _nodes[canonicalPath] = new Node { IsDir = true, Id = _nextId++ };
            Mutations.Add(canonicalPath);
        }

        return FsResult.Ok;
    }

    public FsResult DeleteEmptyDirectory(string canonicalPath, OperationScope scope)
    {
        if (!scope.ContainsStrictly(canonicalPath))
        {
            return FsResult.Fail(ReasonCodes.OutsideAllowedScope);
        }

        var prefix = canonicalPath + "\\";
        if (_nodes.Keys.Any(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            return FsResult.Fail("fs.not-empty");
        }

        if (_nodes.Remove(canonicalPath))
        {
            Mutations.Add(canonicalPath);
        }

        return FsResult.Ok;
    }

    public long? GetFreeBytes(string canonicalPath) => FreeBytes;

    public string? GetVolumeId(string canonicalPath) => VolumeIds.TryGetValue(char.ToUpperInvariant(canonicalPath[0]), out var v) ? v : null;

    private FsResult VerifyHandle(string path, FileIdentity expected, OperationScope scope)
    {
        if (!scope.ContainsStrictly(path))
        {
            return FsResult.Fail(ReasonCodes.OutsideAllowedScope);
        }

        if (!_nodes.TryGetValue(path, out var n))
        {
            return FsResult.Fail(ReasonCodes.NotFound);
        }

        if (n.Reparse || HasReparsePointInPath(path))
        {
            return FsResult.Fail(ReasonCodes.ReparsePoint);
        }

        if (n.Links > 1)
        {
            return FsResult.Fail(ReasonCodes.HardLink);
        }

        if (n.Locked)
        {
            return FsResult.Fail(ReasonCodes.InUse);
        }

        if (!Identity(path, n).SameObjectAndContent(expected))
        {
            return FsResult.Fail(ReasonCodes.IdentityChanged);
        }

        return FsResult.Ok;
    }

    private FileEntry ToEntry(string path, Node n)
    {
        var flags = EntryFlags.None;
        if (n.IsDir)
        {
            flags |= EntryFlags.Directory;
        }

        if (n.Reparse)
        {
            flags |= EntryFlags.ReparsePoint;
        }

        if (n.Placeholder)
        {
            flags |= EntryFlags.CloudPlaceholder;
        }

        return new FileEntry(path, n.Size, n.LastWrite, flags, n.IsDir ? null : Identity(path, n), n.Links);
    }

    private FileIdentity Identity(string path, Node n) =>
        new(GetVolumeId(path) ?? "?", n.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), n.Size, n.LastWrite.Ticks);

    private void EnsureParents(string path)
    {
        var p = WindowsPath.GetParent(path);
        var stack = new Stack<string>();
        while (p is not null && !_nodes.ContainsKey(p))
        {
            stack.Push(p);
            p = WindowsPath.GetParent(p);
        }

        while (stack.Count > 0)
        {
            _nodes[stack.Pop()] = new Node { IsDir = true, Id = _nextId++, LastWrite = Now };
        }
    }

    private sealed class Node
    {
        public bool IsDir { get; init; }

        public long Size { get; set; }

        public DateTime LastWrite { get; set; }

        public bool Reparse { get; set; }

        public int Links { get; set; } = 1;

        public bool Placeholder { get; init; }

        public bool Locked { get; set; }

        public long Id { get; init; }

        public byte[]? Content { get; set; }
    }
}
