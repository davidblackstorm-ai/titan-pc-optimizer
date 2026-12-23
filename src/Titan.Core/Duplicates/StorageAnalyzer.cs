using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.Duplicates;

public sealed record FolderSize(string Path, long Bytes, int Files);

public sealed record LargeFile(string Path, long Bytes, DateTime LastWriteUtc);

public sealed record CategorySize(string Category, long Bytes, int Files);

/// <remarks>
/// <see cref="CloudBytes"/>/<see cref="CloudFiles"/>: online-only cloud files (OneDrive and the like), which use no space on
/// this disk: counted apart, never in the totals or among the largest files.
/// </remarks>
public sealed record StorageReport(string Root, long TotalBytes, int TotalFiles, IReadOnlyList<FolderSize> Children, IReadOnlyList<LargeFile> LargestFiles, IReadOnlyList<CategorySize> Categories, int SkippedReparsePoints, long CloudBytes = 0, int CloudFiles = 0);

/// <summary>
/// Read-only disk usage analysis (does not follow junctions or symlinks). A file with several names (hard links, e.g.
/// Windows components in WinSxS) is counted once; files of 256 KB or more are checked for this (smaller ones are many and
/// add little, so the scan stays fast).
/// </summary>
public sealed class StorageAnalyzer
{
    private static readonly Dictionary<string, string> Categories = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "images", [".jpeg"] = "images", [".png"] = "images", [".gif"] = "images", [".heic"] = "images", [".webp"] = "images", [".raw"] = "images", [".cr2"] = "images", [".nef"] = "images",
        [".mp4"] = "video", [".mkv"] = "video", [".mov"] = "video", [".avi"] = "video", [".wmv"] = "video",
        [".mp3"] = "audio", [".wav"] = "audio", [".flac"] = "audio", [".aif"] = "audio", [".aiff"] = "audio", [".ogg"] = "audio", [".m4a"] = "audio",
        [".pdf"] = "documents", [".docx"] = "documents", [".doc"] = "documents", [".xlsx"] = "documents", [".pptx"] = "documents", [".txt"] = "documents", [".odt"] = "documents",
        [".zip"] = "archives", [".7z"] = "archives", [".rar"] = "archives", [".iso"] = "archives", [".tar"] = "archives", [".gz"] = "archives",
        [".exe"] = "programs", [".msi"] = "programs", [".dll"] = "programs",
    };

    private readonly ISecureFileSystem _fs;
    private readonly ResourceGovernor _governor;

    private readonly string? _ownData;

    /// <param name="ownData">TITAN's data folder: counted in the sizes, never offered among the largest files.</param>
    public StorageAnalyzer(ISecureFileSystem fs, ResourceGovernor governor, string? ownData = null)
    {
        _fs = fs;
        _governor = governor;
        _ownData = ownData;
    }

    public async Task<StorageReport> AnalyzeAsync(string root, int topFiles, IProgress<long>? progress, CancellationToken ct)
    {
        var children = new Dictionary<string, (long Bytes, int Files)>(StringComparer.OrdinalIgnoreCase);
        var cats = new Dictionary<string, (long Bytes, int Files)>(StringComparer.Ordinal);
        var largest = new PriorityQueue<LargeFile, long>();
        long total = 0;
        var files = 0;
        var reparse = 0;
        long i = 0;
        var prefix = root.TrimEnd('\\') + "\\";
        long cloudBytes = 0;
        var cloudFiles = 0;
        var seenLinked = new HashSet<(string, string)>();
        foreach (var e in _fs.Enumerate(root, true, ct, withIdentity: false))
        {
            await _governor.CheckpointAsync(i++, ct).ConfigureAwait(false);
            if (e.IsReparsePoint)
            {
                reparse++;
                continue;
            }

            if (e.IsDirectory)
            {
                continue;
            }

            if (e.IsCloudPlaceholder)
            {
                cloudBytes += e.Size;
                cloudFiles++;
                continue;
            }

            if (e.Size >= LinkCheckBytes && _fs.Probe(e.Path) is { LinkCount: > 1, Identity: { } id } && !seenLinked.Add((id.VolumeSerial, id.FileId)))
            {
                continue; // another name of a file already counted
            }

            total += e.Size;
            files++;
            var rel = e.Path.Length > prefix.Length ? e.Path[prefix.Length..] : e.Path;
            var top = rel.Contains('\\', StringComparison.Ordinal) ? prefix + rel[..rel.IndexOf('\\', StringComparison.Ordinal)] : "(files)";
            var c = children.GetValueOrDefault(top);
            children[top] = (c.Bytes + e.Size, c.Files + 1);
            var cat = Categories.GetValueOrDefault(WindowsPath.GetExtension(e.Path), "other");
            var cc = cats.GetValueOrDefault(cat);
            cats[cat] = (cc.Bytes + e.Size, cc.Files + 1);
            if (_ownData is null || !WindowsPath.IsSameOrUnder(e.Path, _ownData))
            {
                largest.Enqueue(new LargeFile(e.Path, e.Size, e.LastWriteUtc), e.Size);
            }

            if (largest.Count > topFiles)
            {
                largest.Dequeue();
            }

            if (files % 5000 == 0)
            {
                progress?.Report(files);
            }
        }

        var big = new List<LargeFile>();
        while (largest.Count > 0)
        {
            big.Add(largest.Dequeue());
        }

        big.Reverse();
        return new StorageReport(
            root,
            total,
            files,
            children.Select(kv => new FolderSize(kv.Key, kv.Value.Bytes, kv.Value.Files)).OrderByDescending(f => f.Bytes).ToList(),
            big,
            cats.Select(kv => new CategorySize(kv.Key, kv.Value.Bytes, kv.Value.Files)).OrderByDescending(c => c.Bytes).ToList(),
            reparse,
            cloudBytes,
            cloudFiles);
    }

    private const long LinkCheckBytes = 256 * 1024;
}
