using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VoltMachyne.Titan.Core.Storage;

namespace VoltMachyne.Titan.Core.Audit;

public sealed record AuditEntry(
    DateTimeOffset TimestampUtc,
    string Module,
    string Event,
    string? OperationId,
    string? Target,
    string Outcome,
    string? Detail,
    string PreviousHash,
    string Hash);

public interface IAuditLog
{
    void Write(string module, string evt, string outcome, string? operationId = null, string? target = null, string? detail = null);

    IReadOnlyList<AuditEntry> ReadRecent(int max);

    /// <summary>False when the entry could not be stored (disk full, no access). Never throws for that.</summary>
    bool TryWrite(string module, string evt, string outcome, string? operationId = null, string? target = null, string? detail = null)
    {
        try
        {
            Write(module, evt, outcome, operationId, target, detail);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }
}

/// <summary>
/// The log the app uses: a write that fails (full disk, file held by an antivirus) never throws into a page or into start-up.
/// The operation engine still asks <see cref="TryWrite"/> and refuses to start an operation whose start cannot be logged.
/// </summary>
public sealed class SafeAuditLog(IAuditLog inner) : IAuditLog
{
    /// <summary>True after a write failed, until one succeeds again.</summary>
    public bool Unavailable { get; private set; }

    public void Write(string module, string evt, string outcome, string? operationId = null, string? target = null, string? detail = null) =>
        TryWrite(module, evt, outcome, operationId, target, detail);

    public bool TryWrite(string module, string evt, string outcome, string? operationId = null, string? target = null, string? detail = null)
    {
        Unavailable = !inner.TryWrite(module, evt, outcome, operationId, target, detail);
        return !Unavailable;
    }

    public IReadOnlyList<AuditEntry> ReadRecent(int max)
    {
        try
        {
            return inner.ReadRecent(max);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

/// <summary>
/// Append-only JSON-lines audit log. Each entry carries the SHA-256 of the previous entry so tampering or
/// truncation in the middle can be detected with <see cref="Verify"/>. Files rotate by month; only the last
/// <see cref="KeepMonths"/> months are kept, so the log never grows without limit.
/// </summary>
public sealed class AuditLog : IAuditLog
{
    private readonly string _dir;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private string _lastHash = "GENESIS";

    public AuditLog(string directory, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        _dir = directory;
        _time = time ?? TimeProvider.System;
        Directory.CreateDirectory(_dir);
        try
        {
            _newestMonth = MonthFiles().Select(m => m.Month).DefaultIfEmpty(DateTime.MinValue).Max();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        try
        {
            PruneOldMonths();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // pruning is retried at the next start
        }

        // Only the last entry is needed: read from the end, never the whole month at start-up.
        var last = ReadLastEntry(CurrentFile);
        if (last is not null)
        {
            _lastHash = last.Hash;
        }
    }

    /// <summary>Months of history kept (the current month included).</summary>
    public const int KeepMonths = 12;

    /// <summary>
    /// Deletes only this log's own monthly files ("audit-yyyy-MM.jsonl", exact name) older than <see cref="KeepMonths"/>
    /// months, inside the log folder; nothing else in the folder is touched.
    /// </summary>
    /// <remarks>
    /// Never by the clock alone: a clock set a year ahead (or back) for one start never deletes the real months.
    /// </remarks>
    private void PruneOldMonths()
    {
        // Two conditions, both needed: beyond the 12 newest files AND older than 12 months by the clock. A start with the
        // clock set ahead leaves a month file «from the future»: once the clock is right again it never pushes a real
        // month out, and a clock set ahead alone never deletes the months that are within the newest 12 files.
        var now = _time.GetUtcNow();
        var oldest = new DateTime(now.Year, now.Month, 1).AddMonths(-(KeepMonths - 1));
        foreach (var (_, f) in MonthFiles().Skip(KeepMonths).Where(m => m.Month < oldest))
        {
            try
            {
                File.Delete(f);
            }
            catch (IOException)
            {
                // In use or locked: try again at the next start.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static bool EndsWithNewline(string file, long length)
    {
        try
        {
            using var r = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            r.Position = length - 1;
            return r.ReadByte() == '\n';
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // unknown: a blank line costs nothing
        }
    }

    // The newest month that has a file: a clock that went back never writes into an older month (which would then look
    // older than it is, be read last and pruned first).
    private DateTime _newestMonth = DateTime.MinValue;

    private DateTime CurrentMonth
    {
        get
        {
            var now = _time.GetUtcNow();
            var m = new DateTime(now.Year, now.Month, 1);
            return m > _newestMonth ? m : _newestMonth;
        }
    }

    public string CurrentFile => Path.Combine(_dir, $"audit-{CurrentMonth:yyyy-MM}.jsonl");

    /// <summary>This log's own monthly files (exact names only), newest first.</summary>
    private IEnumerable<(DateTime Month, string Path)> MonthFiles() =>
        Directory.EnumerateFiles(_dir, "audit-*.jsonl", SearchOption.TopDirectoryOnly)
            .Select(f => (Name: Path.GetFileName(f), Path: f))
            .Where(x => x.Name.Length == "audit-yyyy-MM.jsonl".Length)
            .Select(x => (Ok: DateTime.TryParseExact(x.Name.AsSpan(6, 7), "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var m), Month: m, x.Path))
            .Where(x => x.Ok)
            .Select(x => (x.Month, x.Path))
            .OrderByDescending(x => x.Month)
            .ToList();

    public void Write(string module, string evt, string outcome, string? operationId = null, string? target = null, string? detail = null)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            var body = $"{now:O}|{module}|{evt}|{operationId}|{target}|{outcome}|{detail}|{_lastHash}";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
            var entry = new AuditEntry(now, module, evt, operationId, target, outcome, detail, _lastHash, hash);
            var line = JsonSerializer.Serialize(entry, AtomicFile.JsonOptions).Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal) + "\n";
            _newestMonth = CurrentMonth;
            using (var fs = new FileStream(CurrentFile, FileMode.Append, FileAccess.Write, FileShare.Read))
            {
                // A line torn by a power cut has no newline at its end: start on a fresh line so this entry is never glued to it.
                var start = fs.Length;
                var bytes = Encoding.UTF8.GetBytes(start > 0 && !EndsWithNewline(CurrentFile, start) ? "\n" + line : line);
                try
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(flushToDisk: true);
                }
                catch (IOException)
                {
                    try
                    {
                        fs.SetLength(start); // never leave half a line behind
                    }
                    catch (IOException)
                    {
                    }

                    throw;
                }
            }

            _lastHash = hash;
        }
    }

    /// <summary>
    /// The newest <paramref name="max"/> entries, newest first. Only the end of the file is read (backwards, in blocks), and
    /// without holding the write lock: a large month of logs never slows the page that shows them or the next change.
    /// </summary>
    public IReadOnlyList<AuditEntry> ReadRecent(int max)
    {
        if (max <= 0 || !Directory.Exists(_dir))
        {
            return [];
        }

        // Newest month first, then the months before it until enough are found: the first of a month never empties
        // «Cronologia» (and its «Annulla») of the days before.
        var list = new List<AuditEntry>(Math.Min(max, 1024));
        foreach (var line in MonthFiles().Take(KeepMonths).SelectMany(m => ReadLinesBackwards(m.Path)))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                if (JsonSerializer.Deserialize<AuditEntry>(line, AtomicFile.JsonOptions) is { } e)
                {
                    list.Add(e);
                    if (list.Count >= max)
                    {
                        break;
                    }
                }
            }
            catch (JsonException)
            {
                // A torn last line (crash, or a write in progress) is ignored.
            }
        }

        return list;
    }

    private static AuditEntry? ReadLastEntry(string file)
    {
        try
        {
            if (!File.Exists(file))
            {
                return null;
            }

            foreach (var line in ReadLinesBackwards(file))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    if (JsonSerializer.Deserialize<AuditEntry>(line, AtomicFile.JsonOptions) is { } e)
                    {
                        return e;
                    }
                }
                catch (JsonException)
                {
                    // torn last line
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable now: the next line starts from an unknown link; Verify() will show the break honestly.
        }

        return null;
    }

    internal static IEnumerable<string> ReadLinesBackwards(string file, int blockSize = 64 * 1024)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var pos = fs.Length;
        var pending = new List<byte>();
        var buffer = new byte[blockSize];
        while (pos > 0)
        {
            var n = (int)Math.Min(blockSize, pos);
            pos -= n;
            fs.Position = pos;
            fs.ReadExactly(buffer, 0, n);
            for (var i = n - 1; i >= 0; i--)
            {
                if (buffer[i] == (byte)'\n')
                {
                    if (pending.Count > 0)
                    {
                        pending.Reverse();
                        yield return Encoding.UTF8.GetString(pending.ToArray()).TrimEnd('\r');
                        pending.Clear();
                    }
                }
                else
                {
                    pending.Add(buffer[i]);
                }
            }
        }

        if (pending.Count > 0)
        {
            pending.Reverse();
            yield return Encoding.UTF8.GetString(pending.ToArray()).TrimEnd('\r');
        }
    }

    /// <summary>Verifies the hash chain of a log file. Returns the index of the first broken entry, or -1 when intact.</summary>
    public static int Verify(string file)
    {
        var entries = ReadFile(file);
        string? prev = null;
        for (var i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (prev is not null && e.PreviousHash != prev)
            {
                return i;
            }

            var body = $"{e.TimestampUtc:O}|{e.Module}|{e.Event}|{e.OperationId}|{e.Target}|{e.Outcome}|{e.Detail}|{e.PreviousHash}";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
            if (hash != e.Hash)
            {
                return i;
            }

            prev = e.Hash;
        }

        return -1;
    }

    private static List<AuditEntry> ReadFile(string file)
    {
        var list = new List<AuditEntry>();
        if (!File.Exists(file))
        {
            return list;
        }

        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var e = JsonSerializer.Deserialize<AuditEntry>(line, AtomicFile.JsonOptions);
                if (e is not null)
                {
                    list.Add(e);
                }
            }
            catch (JsonException)
            {
                // A torn last line after a crash is ignored; Verify() reports chain breaks.
            }
        }

        return list;
    }
}
