using System.Security.Cryptography;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.Duplicates;

public sealed record DuplicateFile(string Path, long Size, DateTime LastWriteUtc, FileIdentity Identity);

public sealed record DuplicateGroup(string Sha256, long Size, IReadOnlyList<DuplicateFile> Files, bool ByteVerified)
{
    public long ReclaimableBytes => Size * (Files.Count - 1);
}

public sealed record DuplicateScanResult(IReadOnlyList<DuplicateGroup> Groups, int FilesScanned, IReadOnlyDictionary<string, int> Skipped)
{
    public long ReclaimableBytes => Groups.Sum(g => g.ReclaimableBytes);
}

/// <summary>
/// Read-only duplicate search: size → first 64 KB hash → full SHA-256 → optional byte-by-byte check.
/// Hard links (same file id), reparse points and cloud placeholders (reading would download them) are excluded.
/// </summary>
public sealed class DuplicateFinder
{
    private const int PartialBytes = 64 * 1024;
    private readonly ISecureFileSystem _fs;
    private readonly ProtectionPolicy _policy;
    private readonly ResourceGovernor _governor;

    public DuplicateFinder(ISecureFileSystem fs, ProtectionPolicy policy, ResourceGovernor governor)
    {
        _fs = fs;
        _policy = policy;
        _governor = governor;
    }

    /// <summary>Most files compared in one search (about 60 MB of memory). Beyond this the search stops and says so.</summary>
    public const int MaxTrackedFiles = 250_000;

    public const string LimitReached = "scan.limit-reached";

    public async Task<DuplicateScanResult> ScanAsync(string root, long minSize, bool verifyBytes, IProgress<string>? progress, CancellationToken ct)
    {
        var skipped = new Dictionary<string, int>(StringComparer.Ordinal);
        void Skip(string code) => skipped[code] = skipped.GetValueOrDefault(code) + 1;

        var bySize = new Dictionary<long, List<FileEntry>>();
        var projectDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scanned = 0;
        long i = 0;
        foreach (var e in _fs.Enumerate(root, true, ct, withIdentity: false))
        {
            await _governor.CheckpointAsync(i++, ct).ConfigureAwait(false);
            if (e.IsDirectory && !e.IsReparsePoint)
            {
                continue;
            }

            if (e.IsReparsePoint)
            {
                Skip(ReasonCodes.ReparsePoint);
                continue;
            }

            if (e.IsCloudPlaceholder)
            {
                Skip(ReasonCodes.CloudPlaceholder);
                continue;
            }

            if (ProtectionPolicy.StudioProjectExtensions.Contains(WindowsPath.GetExtension(e.Path)))
            {
                // A music project lives here: the whole folder tree (samples, audio) belongs to it.
                var cut = e.Path.LastIndexOf('\\');
                if (cut > 2)
                {
                    projectDirs.Add(e.Path[..cut]);
                }

                continue;
            }

            if (e.Size < Math.Max(1, minSize))
            {
                continue;
            }

            if (ProtectionPolicy.IsInStudioProjectTree(e.Path) || _policy.InFolderOfAProject(e.Path))
            {
                Skip(ReasonCodes.StudioProject);
                continue;
            }

            if (!_policy.CheckProtected(e.Path).Allowed)
            {
                Skip(ReasonCodes.ProtectedLocation);
                continue;
            }

            if (scanned >= MaxTrackedFiles)
            {
                // Bounded memory on weak PCs: stop and say so, instead of growing without limit.
                Skip(LimitReached);
                break;
            }

            scanned++;
            if (!bySize.TryGetValue(e.Size, out var l))
            {
                bySize[e.Size] = l = [];
            }

            l.Add(e);
        }

        if (projectDirs.Count > 0)
        {
            foreach (var l in bySize.Values)
            {
                var removed = l.RemoveAll(f => projectDirs.Any(d => WindowsPath.IsSameOrUnder(f.Path, d)));
                for (var k = 0; k < removed; k++)
                {
                    Skip(ReasonCodes.StudioProject);
                }
            }
        }

        var groups = new List<DuplicateGroup>();
        foreach (var (size, candidates) in bySize.Where(kv => kv.Value.Count > 1))
        {
            ct.ThrowIfCancellationRequested();

            // Identity per candidate; drop hard links of one another (same object) and multi-link files.
            var withId = new List<DuplicateFile>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in candidates)
            {
                var p = _fs.Probe(c.Path);
                if (p?.Identity is null || p.IsReparsePoint)
                {
                    Skip(ReasonCodes.AccessDenied);
                    continue;
                }

                if (p.LinkCount > 1 || !seenIds.Add(p.Identity.Value.VolumeSerial + ":" + p.Identity.Value.FileId))
                {
                    Skip(ReasonCodes.HardLink);
                    continue;
                }

                withId.Add(new DuplicateFile(p.Path, p.Size, p.LastWriteUtc, p.Identity.Value));
            }

            if (withId.Count < 2)
            {
                continue;
            }

            progress?.Report(withId[0].Path);
            foreach (var partial in (await HashAllAsync(withId, PartialBytes, ct).ConfigureAwait(false)).Where(g => g.Value.Count > 1))
            {
                var full = size <= PartialBytes
                    ? new Dictionary<string, List<DuplicateFile>> { [partial.Key] = partial.Value }
                    : await HashAllAsync(partial.Value, long.MaxValue, ct).ConfigureAwait(false);
                foreach (var g in full.Where(g => g.Value.Count > 1))
                {
                    var files = g.Value;
                    var verified = false;
                    if (verifyBytes)
                    {
                        files = await ByteEqualSubsetAsync(files, ct).ConfigureAwait(false);
                        verified = true;
                        if (files.Count < 2)
                        {
                            continue;
                        }
                    }

                    groups.Add(new DuplicateGroup(g.Key, size, files, verified));
                }
            }
        }

        return new DuplicateScanResult(groups.OrderByDescending(g => g.ReclaimableBytes).ToList(), scanned, skipped);
    }

    /// <summary>
    /// Plan sending the chosen copies to the Recycle Bin. Backend rule: in each group at least one file is
    /// kept, and every action names the kept copy, which must still exist at execution time.
    /// </summary>
    /// <summary>True when the path is inside one of the reference folders (whose files are never removed).</summary>
    public static bool InReference(string path, IEnumerable<string>? referenceFolders) =>
        referenceFolders is not null && referenceFolders.Any(r => path.StartsWith(r.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));

    public static OperationPlan CreatePlan(string root, IEnumerable<(DuplicateGroup Group, string Keep)> choices, DateTimeOffset now, IReadOnlyCollection<string>? referenceFolders = null)
    {
        ArgumentNullException.ThrowIfNull(choices);
        var actions = new List<PlannedAction>();
        var n = 0;
        foreach (var (g, keep) in choices)
        {
            if (!g.Files.Any(f => f.Path.Equals(keep, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("The kept copy must belong to the group.");
            }

            foreach (var f in g.Files.Where(f => !f.Path.Equals(keep, StringComparison.OrdinalIgnoreCase) && !InReference(f.Path, referenceFolders)))
            {
                actions.Add(new PlannedAction($"d{n++}", ActionKind.RecycleFile, f.Path, f.Identity, f.Size, RiskLevel.Medium, "duplicates", true, new Dictionary<string, string> { ["keepPath"] = keep, ["sha256"] = g.Sha256 }));
            }
        }

        return new OperationPlan("duplicates", "Duplicates", OperationScope.ForTargets("duplicates", root, actions.Select(a => a.Target)), actions, now);
    }

    private async Task<Dictionary<string, List<DuplicateFile>>> HashAllAsync(List<DuplicateFile> files, long maxBytes, CancellationToken ct)
    {
        var map = new Dictionary<string, List<DuplicateFile>>(StringComparer.Ordinal);
        var buf = new byte[_governor.Limits.HashBufferBytes];
        foreach (var f in files)
        {
            await _governor.WaitIfPausedAsync(ct).ConfigureAwait(false);
            string h;
            try
            {
                await using var s = _fs.OpenReadNoFollow(f.Path);
                using var inc = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long left = maxBytes;
                int n;
                while (left > 0 && (n = await s.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, left)), ct).ConfigureAwait(false)) > 0)
                {
                    inc.AppendData(buf, 0, n);
                    left -= n;
                    await _governor.ThrottleAsync(ct).ConfigureAwait(false);
                }

                h = Convert.ToHexString(inc.GetHashAndReset());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (!map.TryGetValue(h, out var l))
            {
                map[h] = l = [];
            }

            l.Add(f);
        }

        return map;
    }

    private async Task<List<DuplicateFile>> ByteEqualSubsetAsync(List<DuplicateFile> files, CancellationToken ct)
    {
        var reference = files[0];
        var result = new List<DuplicateFile> { reference };
        foreach (var other in files.Skip(1))
        {
            try
            {
                await using var a = _fs.OpenReadNoFollow(reference.Path);
                await using var b = _fs.OpenReadNoFollow(other.Path);
                if (await StreamsEqualAsync(a, b, ct).ConfigureAwait(false))
                {
                    result.Add(other);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unreadable now: not reported as a duplicate.
            }
        }

        return result;
    }

    private static async Task<bool> StreamsEqualAsync(Stream a, Stream b, CancellationToken ct)
    {
        var ba = new byte[64 * 1024];
        var bb = new byte[64 * 1024];
        while (true)
        {
            var na = await a.ReadAtLeastAsync(ba, ba.Length, false, ct).ConfigureAwait(false);
            var nb = await b.ReadAtLeastAsync(bb, bb.Length, false, ct).ConfigureAwait(false);
            if (na != nb || !ba.AsSpan(0, na).SequenceEqual(bb.AsSpan(0, nb)))
            {
                return false;
            }

            if (na == 0)
            {
                return true;
            }
        }
    }
}
