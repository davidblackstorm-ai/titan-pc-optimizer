using System.Text;
using System.Text.Json;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Storage;

namespace VoltMachyne.Titan.Core.Operations;

public sealed record QuarantineItem(
    string Id,
    string OriginalPath,
    string StoredPath,
    string ScopeRoot,
    long Size,
    FileIdentity Identity,
    DateTimeOffset QuarantinedUtc,
    string? OperationId,
    string? Source);

public interface IQuarantineIndex
{
    IReadOnlyList<QuarantineItem> Load();

    /// <summary>Replaces the whole index (compaction, reconcile).</summary>
    void Save(IReadOnlyList<QuarantineItem> items);

    /// <summary>Records one new item durably before the file is moved. Default: rewrite everything.</summary>
    void Append(QuarantineItem item)
    {
        var l = Load().ToList();
        l.Add(item);
        Save(l);
    }

    /// <summary>Records that one item left the quarantine. Default: rewrite everything.</summary>
    void AppendRemoval(string id) => Save(Load().Where(i => i.Id != id).ToList());

    /// <summary>Entries written since the last full save (lets the store decide when to compact).</summary>
    int PendingEntries => 0;

    /// <summary>True when the saved list was damaged at start-up: what could be read was kept, the damaged file was copied aside.</summary>
    bool Damaged => false;

    /// <summary>True when the saved list could not be read at the last load: what is known is shown, nothing is written over it.</summary>
    bool Unreadable => false;

    /// <summary>True when damage was found but no copy of it could be kept (full disk, folder not writable).</summary>
    bool CopyFailed => false;
}

/// <summary>
/// Quarantine index on disk: a snapshot (JSON, replaced atomically) plus an append-only log with one line per change,
/// flushed to disk before the file is moved. The cost per file is constant; the log is folded into the snapshot from time to time.
/// Replaying is idempotent: an add with a known id replaces it, a removal of an unknown id does nothing, a torn last line is ignored.
/// </summary>
public sealed class JsonQuarantineIndex : IQuarantineIndex
{
    private static readonly JsonSerializerOptions LineOptions = new(AtomicFile.JsonOptions) { WriteIndented = false };
    private readonly string _file;
    private readonly string _log;
    private int _pending;

    /// <summary>Keeps a copy of a damaged list (replaced in tests to play a copy that cannot be made).</summary>
    internal Func<string, byte[], bool> KeepCopy { get; set; } = AtomicFile.KeepCorruptCopy;

    public JsonQuarantineIndex(string hostFilePath)
    {
        _file = hostFilePath;
        _log = hostFilePath + ".log";
    }

    public int PendingEntries => _pending;

    public bool Damaged { get; private set; }

    public bool Unreadable { get; private set; }

    public bool CopyFailed { get; private set; }

    private List<QuarantineItem> ReadSnapshot()
    {
        List<JsonElement> elements;
        string? text = null;
        byte[]? bytes = null;
        try
        {
            bytes = File.Exists(_file) ? File.ReadAllBytes(_file) : null;
            text = bytes is null ? null : AtomicFile.Decode(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Unreadable = true; // unknown, not empty
        }

        try
        {
            elements = text is null ? [] : JsonSerializer.Deserialize<List<JsonElement>>(text, AtomicFile.JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            // Damaged (torn tail, one bad byte, hand edit): keep a copy, and keep every entry before the damage.
            Damaged = true;
            if (!KeepCopy(_file, bytes!))
            {
                CopyFailed = true;
                Unreadable = true; // no copy could be kept: the damaged list is never written over (records stay on disk)
            }

            elements = Salvage(text!);
        }

        var items = new List<QuarantineItem>(elements.Count);
        var unusable = false;
        foreach (var el in elements)
        {
            var item = TryItem(el);
            if (IsComplete(item))
            {
                items.Add(item!);
            }
            else
            {
                unusable = true; // a wrong type, a null, a missing path: left out and never trusted
            }
        }

        if (unusable && bytes is not null)
        {
            // Valid JSON with an entry that cannot be used (a hand edit) is damage too: said, and copied byte for byte
            // before anything writes the list again, so that entry's record is never lost (its file stays in the quarantine folder).
            Damaged = true;
            if (!KeepCopy(_file, bytes))
            {
                CopyFailed = true;
                Unreadable = true;
            }
        }

        return items;
    }

    public IReadOnlyList<QuarantineItem> Load()
    {
        Unreadable = false;
        CopyFailed = false; // said again below only if this read still cannot keep its copy (Damaged stays: it is what start-up reports)
        // A damaged entry (hand-edited or torn file) is left out, never trusted and never a crash: its file stays in the quarantine folder.
        // Each entry is read on its own: one bad entry never hides the others.
        var list = ReadSnapshot();
        if (!File.Exists(_log))
        {
            _pending = 0;
            return list;
        }

        var byId = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < list.Count; i++)
        {
            byId[list[i].Id] = i;
        }

        var removed = new HashSet<string>(StringComparer.Ordinal);
        var n = 0;
        List<string> lines;
        byte[] logBytes = [];
        try
        {
            // ReadWrite sharing: never refuses (or is refused by) the append stream that is open for writing.
            using var fs = new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            logBytes = ms.ToArray();
            lines = AtomicFile.Decode(logBytes).Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Unreadable = true;
            lines = [];
        }

        var last = lines.FindLastIndex(l => !string.IsNullOrWhiteSpace(l));
        var damageCopied = false;
        var tornTail = false;
        for (var li = 0; li < lines.Count; li++)
        {
            var line = lines[li];
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            LogLine? e;
            try
            {
                e = JsonSerializer.Deserialize<LogLine>(line, LineOptions);
            }
            catch (JsonException)
            {
                if (IsTornWrite(line))
                {
                    // A write cut short (power cut, full disk): only the start of a line, which ends early. That change never
                    // happened (the record is written before the file is moved). At the end it is folded away below, so a
                    // later append never makes it look like damage in the middle; one left in the middle by an older
                    // version is the same harmless leftover.
                    tornTail |= li == last;
                    continue;
                }

                // A complete line that does not read (a bad byte, a hand edit, two lines merged), wherever it is: a
                // byte-exact copy first, or the log is never written over; the entry it held is salvaged when it can be.
                Damaged = true;
                if (!damageCopied && !(damageCopied = KeepCopy(_log, logBytes)))
                {
                    CopyFailed = true;
                    Unreadable = true;
                }

                e = Salvage(line).Select(el => TryItem(el)).FirstOrDefault(i => i is not null) is { } salvaged ? new LogLine(salvaged, null) : null;
                if (e is null)
                {
                    continue;
                }
            }

            n++;
            if (e?.Item is { } bad && !IsComplete(bad))
            {
                // A line that reads but holds an unusable entry (a hand edit): damage, copied before anything writes over it.
                Damaged = true;
                if (!damageCopied && !(damageCopied = KeepCopy(_log, logBytes)))
                {
                    CopyFailed = true;
                    Unreadable = true;
                }

                continue;
            }

            if (e?.Item is { } item && IsComplete(item))
            {
                removed.Remove(item.Id);
                if (byId.TryGetValue(item.Id, out var at))
                {
                    list[at] = item;
                }
                else
                {
                    byId[item.Id] = list.Count;
                    list.Add(item);
                }
            }
            else if (e?.RemovedId is { } id)
            {
                removed.Add(id);
            }
        }

        _pending = n;
        var result = removed.Count == 0 ? list : list.Where(i => !removed.Contains(i.Id)).ToList();
        if (tornTail && !Unreadable)
        {
            try
            {
                Save(result); // the torn tail is folded away: the next append starts on a clean log
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // kept as it is; read the same way next time
            }
        }

        return result;
    }

    /// <summary>
    /// True when a line is only the start of a valid JSON value that ends early, as a write cut short leaves it; false for
    /// a complete line with a bad byte in it (that is damage, never a torn write).
    /// </summary>
    internal static bool IsTornWrite(string line)
    {
        // A power cut can leave the end of a write as zero bytes (space reserved, data never written): still a torn write.
        var bytes = Encoding.UTF8.GetBytes(line.TrimEnd('\0').Trim());
        var reader = new Utf8JsonReader(bytes, isFinalBlock: false, state: default);
        try
        {
            while (reader.Read())
            {
                if (reader.CurrentDepth == 0 && reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray)
                {
                    return false; // the value is complete: whatever made it unreadable is damage
                }
            }

            return true; // ran out of data with no error: a prefix
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static QuarantineItem? TryItem(JsonElement el)
    {
        try
        {
            return el.Deserialize<QuarantineItem>(AtomicFile.JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static bool IsComplete(QuarantineItem? i) =>
        i is not null && !string.IsNullOrEmpty(i.Id) && !string.IsNullOrEmpty(i.OriginalPath) && !string.IsNullOrEmpty(i.StoredPath) && !string.IsNullOrEmpty(i.ScopeRoot);

    /// <summary>
    /// Every intact entry, wherever the damage is: each place where an entry starts («{ "id":») is read on its own, so one
    /// bad byte loses at most the entry it is in.
    /// </summary>
    internal static List<JsonElement> Salvage(string text)
    {
        var found = new List<JsonElement>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var bytes = Encoding.UTF8.GetBytes(text);
        var offset = 0;
        var counted = 0;
        foreach (System.Text.RegularExpressions.Match m in EntryStart.Matches(text))
        {
            offset += Encoding.UTF8.GetByteCount(text.AsSpan(counted, m.Index - counted)); // only the part since the last entry
            counted = m.Index;
            var reader = new Utf8JsonReader(bytes.AsSpan(offset), new JsonReaderOptions { AllowTrailingCommas = true });
            try
            {
                if (reader.Read() && JsonDocument.TryParseValue(ref reader, out var doc))
                {
                    using (doc)
                    {
                        if (doc.RootElement.ValueKind == JsonValueKind.Object
                            && doc.RootElement.TryGetProperty("id", out var id) && id.GetString() is { } key && seen.Add(key))
                        {
                            found.Add(doc.RootElement.Clone());
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                // this entry is the damaged one
            }
        }

        return found;
    }

    private static readonly System.Text.RegularExpressions.Regex EntryStart = new(@"\{\s*""id""\s*:", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public void Save(IReadOnlyList<QuarantineItem> items)
    {
        if (Unreadable)
        {
            // A partial view never replaces the real list: callers treat this like any write that did not happen.
            throw new IOException("The quarantine list could not be read: it is not written over.");
        }

        AtomicFile.WriteJson(_file, items);
        if (File.Exists(_log))
        {
            File.Delete(_log);
        }

        _pending = 0;
    }

    public void Append(QuarantineItem item) => Write(new LogLine(item, null));

    public void AppendRemoval(string id) => Write(new LogLine(null, id));

    private void Write(LogLine line)
    {
        var bytes = Encoding.UTF8.GetBytes("\n" + JsonSerializer.Serialize(line, LineOptions));
        using var fs = new FileStream(_log, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
        var start = fs.Length;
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
                // the leading newline keeps the next line readable anyway
            }

            throw;
        }

        _pending++;
    }

    private sealed record LogLine(QuarantineItem? Item, string? RemovedId);
}

public sealed class InMemoryQuarantineIndex : IQuarantineIndex
{
    private List<QuarantineItem> _items = [];

    public IReadOnlyList<QuarantineItem> Load() => _items.ToList();

    public void Save(IReadOnlyList<QuarantineItem> items) => _items = items.ToList();
}

/// <summary>Quarantine: files are moved (never copied-then-deleted) into the app's own folder and can be restored.</summary>
public sealed class QuarantineStore
{
    private readonly IQuarantineIndex _index;
    private readonly object _lock = new();
    private List<QuarantineItem>? _cache;
    private long _lastLoadTicks;
    private bool _repaired;
    private Dictionary<string, QuarantineItem>? _byId;

    public QuarantineStore(string canonicalRoot, IQuarantineIndex index)
    {
        var c = WindowsPath.Canonicalize(canonicalRoot);
        if (!c.Allowed || c.CanonicalPath is null)
        {
            throw new ArgumentException("Invalid quarantine root: " + c.ReasonCode, nameof(canonicalRoot));
        }

        Root = c.CanonicalPath;
        Scope = new OperationScope("quarantine", [Root]);
        _index = index ?? throw new ArgumentNullException(nameof(index));
    }

    public string Root { get; }

    public OperationScope Scope { get; }

    /// <summary>The saved list was damaged at start-up (entries before the damage kept, a copy of the file set aside).</summary>
    public bool IndexDamaged
    {
        get
        {
            _ = Items;
            return _index.Damaged || _index.Unreadable;
        }
    }

    /// <summary>
    /// What to tell the user about the saved list at start-up, as a text key, or null when it read cleanly. Each text says
    /// only what is true: a copy is mentioned only when one was kept.
    /// </summary>
    public string? IndexProblem
    {
        get
        {
            _ = Items;
            return _index.CopyFailed ? "quarantine.index-damaged-no-copy"
                : _index.Damaged ? "quarantine.index-damaged"
                : _index.Unreadable ? "quarantine.index-unreadable"
                : null;
        }
    }

    /// <summary>
    /// True while the saved list could not be read (held by another program, no access, or damaged with no copy kept):
    /// records may be missing from <see cref="Items"/> and come back once it reads, so nothing may conclude from their
    /// absence that a file is not in the quarantine. Waiting helps here; for a damaged list whose copy was kept it does
    /// not (the unusable entries never come back by themselves): see <see cref="ListDamaged"/>.
    /// </summary>
    public bool ListIncomplete
    {
        get
        {
            _ = Items;
            return _index.Unreadable;
        }
    }

    /// <summary>True when the saved list was damaged at start-up: some entries may be missing for good (a byte-exact copy was kept).</summary>
    public bool ListDamaged
    {
        get
        {
            _ = Items;
            return _index.Damaged;
        }
    }

    public IReadOnlyList<QuarantineItem> Items
    {
        get
        {
            lock (_lock)
            {
                return Cache().ToList();
            }
        }
    }

    public long TotalBytes => Items.Sum(i => i.Size);

    public QuarantineItem? Find(string id)
    {
        lock (_lock)
        {
            Cache();
            return _byId!.GetValueOrDefault(id);
        }
    }

    /// <summary>Forgets the in-memory copy; the next read loads the index again.</summary>
    public void Reload()
    {
        lock (_lock)
        {
            _cache = null;
            _byId = null;
        }
    }

    /// <summary>
    /// Loads the list now, off the window's thread (start-up). Every read and write of the index files happens under the
    /// store's lock, so a load never overlaps a save, an append or the repair of a damaged list; the pages read the list
    /// off the window's thread, so none of them waits for this lock on it.
    /// </summary>
    public void Preload()
    {
        lock (_lock)
        {
            _ = Cache();
        }
    }

    private List<QuarantineItem> Cache()
    {
        // While the list cannot be read, the disk is tried again at most every 30 s (what this session added is kept meanwhile).
        if (_cache is null || (_index.Unreadable && Environment.TickCount64 - _lastLoadTicks > 30_000))
        {
            SetCache(_index.Load().ToList());
        }

        return _cache!;
    }

    /// <summary>Under the lock. A damaged list that was read completely is written back repaired once (its copy is kept aside).</summary>
    private void SetCache(List<QuarantineItem> items)
    {
        _lastLoadTicks = Environment.TickCount64;
        _cache = items;
        _byId = new Dictionary<string, QuarantineItem>(StringComparer.Ordinal);
        foreach (var i in items)
        {
            _byId[i.Id] = i;
        }

        if (_index.Damaged && !_index.Unreadable && !_repaired)
        {
            try
            {
                _index.Save(items); // nothing was added since the read (same version): the list is complete
                _repaired = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // retried at the next load
            }
        }
    }

    internal void Add(QuarantineItem item)
    {
        lock (_lock)
        {
            var cache = Cache();
            _index.Append(item); // durable first; memory only after it is on disk
            if (_byId!.ContainsKey(item.Id))
            {
                cache.RemoveAll(i => i.Id == item.Id);
            }

            cache.Add(item);
            _byId[item.Id] = item;
            CompactIfNeeded(cache);
        }
    }

    private void CompactIfNeeded(List<QuarantineItem> cache)
    {
        if (_index.PendingEntries <= Math.Max(500, cache.Count))
        {
            return;
        }

        try
        {
            _index.Save(cache.ToList());
        }
        catch (IOException)
        {
            // the log still holds every change; compaction is retried later
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private readonly HashSet<string> _moving = new(StringComparer.Ordinal);

    /// <summary>The move of a record added with <see cref="TryAdd"/> is over (done or not): Reconcile may judge it again.</summary>
    internal void EndMove(string id)
    {
        lock (_moving)
        {
            _moving.Remove(id);
        }
    }

    private bool IsMoving(string id)
    {
        lock (_moving)
        {
            return _moving.Contains(id);
        }
    }

    /// <summary>Writes the record atomically. False (with the error) when it cannot be stored, e.g. disk full.</summary>
    internal bool TryAdd(QuarantineItem item, out string? error)
    {
        lock (_moving)
        {
            _moving.Add(item.Id); // its file is not there yet: Reconcile must leave this record alone until the move ends
        }

        try
        {
            Add(item);
            error = null;
            return true;
        }
        catch (IOException ex)
        {
            error = ex.Message;
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    internal bool TryRemove(string id)
    {
        try
        {
            Remove(id);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Drops records whose stored file does not exist (a move that failed or a restore whose record could not be removed).
    /// Records whose file exists are kept, so every quarantined file stays listed and restorable. Returns the records dropped.
    /// </summary>
    public int Reconcile(ISecureFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        List<QuarantineItem> snapshot;
        lock (_lock)
        {
            _cache = null; // read the disk again: another run may have changed it
            snapshot = Cache().ToList();
        }

        // The disk is probed without holding the lock: the window and the tray read the list meanwhile.
        var missing = snapshot.Where(i => !IsMoving(i.Id) && fs.Probe(i.StoredPath) is null).Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        if (missing.Count == 0)
        {
            return 0;
        }

        lock (_lock)
        {
            var list = Cache();
            var keep = list.Where(i => !missing.Contains(i.Id) || IsMoving(i.Id) || fs.Probe(i.StoredPath) is not null).ToList();
            if (keep.Count == list.Count)
            {
                return 0;
            }

            try
            {
                _index.Save(keep);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return 0;
            }

            _cache = null;
            return list.Count - keep.Count;
        }
    }

    internal void Remove(string id)
    {
        lock (_lock)
        {
            var cache = Cache();
            if (!_byId!.ContainsKey(id))
            {
                return;
            }

            _index.AppendRemoval(id);
            cache.RemoveAll(i => i.Id == id);
            _byId.Remove(id);
            CompactIfNeeded(cache);
        }
    }
}
