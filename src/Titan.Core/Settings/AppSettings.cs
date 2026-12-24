using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Storage;

namespace VoltMachyne.Titan.Core.Settings;

/// <summary>
/// Legacy (1.0): there is one interface for everybody now. The value is still read from old settings files and ignored;
/// safety comes from defaults, previews, confirmations and Safeguard X, not from a mode.
/// </summary>
public enum AppMode
{
    Simple,
    Advanced,
}

public enum ThemeChoice
{
    System,
    Light,
    Dark,
}

public sealed record AppSettings
{
    public int SchemaVersion { get; init; } = 1;

    /// <summary>"system", "it" or "en".</summary>
    public string Language { get; init; } = "system";

    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>Animations: «auto» (by the PC's profile), «full», «reduced» or «off». Never above what the PC and Windows allow.</summary>
    public string Motion { get; init; } = "auto";

    /// <summary>Legacy, ignored (see <see cref="AppMode"/>).</summary>
    public AppMode Mode { get; init; } = AppMode.Simple;

    public ResourceProfile Profile { get; init; } = ResourceProfile.Balanced;

    public bool PauseOnFullscreen { get; init; } = true;

    public bool PauseOnDaw { get; init; } = true;

    public bool PauseOnBattery { get; init; } = true;

    public bool StudioProtect { get; init; } = true;

    /// <summary>Cleaner rules the user turned off (rule ids).</summary>
    public IReadOnlyList<string> Exclusions { get; init; } = [];

    /// <summary>«Non toccare mai più»: <c>path:</c>, <c>glob:</c> and <c>ext:</c> rules of <see cref="VoltMachyne.Titan.Core.Exclusions.ExclusionService"/>.</summary>
    public IReadOnlyList<string> PathExclusions { get; init; } = [];

    public bool FirstRunCompleted { get; init; }

    /// <summary>When the last analysis ended (shown on the Home page), and how much it found that can be freed.</summary>
    public DateTimeOffset? LastCheckUtc { get; init; }

    /// <summary>When a cleanup last moved at least one file (shown in the tray; kept here, not read back from the log).</summary>
    public DateTimeOffset? LastCleanupUtc { get; init; }

    public long LastCheckBytes { get; init; }

    /// <summary>
    /// Only in a side file written because the real file could not be saved: the hash of the real file it stands in for.
    /// When the real file is still exactly that one at the next start, the side file's lists are the user's latest ones
    /// (removals included) and replace them; otherwise both are kept.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SideBase { get; init; }

    /// <summary>
    /// Changes that are built and tested on Windows Server in CI but not yet on a Windows 10/11 PC (empty the Recycle
    /// Bin, a program's official uninstaller, WinGet upgrade) stay off, with the reason shown, until the user turns this on.
    /// </summary>
    public bool ExperimentalFeatures { get; init; }

    /// <summary>The window's X hides TITAN in the notification area (default) instead of closing it.</summary>
    public bool CloseToTray { get; init; } = true;

    /// <summary>The one-time "TITAN is still running here" balloon was shown.</summary>
    public bool TrayHintShown { get; init; }

    /// <summary>Drive shown in the tray panel (null: the system drive).</summary>
    public string? TrayDrive { get; init; }

    /// <summary>Network drives in the tray selector: off by default (they can be slow or disconnected).</summary>
    public bool TrayNetworkDrives { get; init; }

    /// <summary>Set once the first-run hardware check has chosen a profile; later starts keep the user's choice.</summary>
    public bool ProfileDetected { get; init; }

    /// <summary>Text key of the reason for the automatic profile (null after the user picks one).</summary>
    public string? ProfileReason { get; init; }

    /// <summary>Audio plugins the user protected: vendor or name fragments (the ARC defaults are built in and always apply).</summary>
    public IReadOnlyList<string> ProtectedPlugins { get; init; } = [];

    /// <summary>Plugin files or bundles the user protected by path.</summary>
    public IReadOnlyList<string> ProtectedPluginPaths { get; init; } = [];

    /// <summary>WinGet packages the user chose not to see among the updates («Non mostrare più»).</summary>
    public IReadOnlyList<string> WingetIgnored { get; init; } = [];

    /// <summary>Extra folder the user added to the plugin search.</summary>
    public string? PluginFolder { get; init; }

    public PauseReason EnabledPauseReasons =>
        PauseReason.User
        | (PauseOnFullscreen ? PauseReason.Fullscreen : PauseReason.None)
        | (PauseOnDaw ? PauseReason.DawRunning : PauseReason.None)
        | (PauseOnBattery ? PauseReason.OnBattery : PauseReason.None);
}

public interface ISettingsStore
{
    AppSettings Current { get; }

    event EventHandler<AppSettings>? Changed;

    /// <summary>Null, or why the saved settings could not be used at start-up (settings.unreadable / settings.damaged).</summary>
    string? LoadProblem => null;

    /// <summary>
    /// True while the user's protections (folders never to touch again, protected plugins) may be missing from Current: the
    /// file could not be read, or was damaged and could not be salvaged in full. File and plugin changes stop until then.
    /// </summary>
    bool ProtectionsUncertain => false;

    /// <summary>
    /// The user has looked at the protections (Settings page, explicit button): write them and allow changes again. Ordinary
    /// saves (automatic ones included) never do this. False if it cannot be done (the file still cannot be written).
    /// </summary>
    bool ConfirmProtections() => false;

    /// <summary>Takes in protections added to the file by hand since it was read (called right before a change is made).</summary>
    void RefreshFromDisk()
    {
    }

    void Save(AppSettings settings);
}

public sealed class JsonSettingsStore : ISettingsStore
{
    private readonly string _file;

    private bool _writeBlocked;

    /// <summary>Protections added while the real file cannot be trusted or written (kept for the next start, merged then).</summary>
    private string ReviewFile => _file + ".review.json";

    public JsonSettingsStore(string hostFile)
        : this(hostFile, AtomicFile.KeepCorruptCopy)
    {
    }

    /// <summary>For tests: how the byte-exact copy of a damaged file is kept (e.g. one that fails, as on a full disk).</summary>
    internal JsonSettingsStore(string hostFile, Func<string, byte[], bool> keepCopy)
    {
        _file = hostFile;
        _keepCopy = keepCopy;
        Current = new AppSettings();
        Load();
    }

    private readonly Func<string, byte[], bool> _keepCopy;

    /// <summary>The damaged file's bytes while no copy of them could be kept: nothing writes over them until one is.</summary>
    private byte[]? _uncopiedDamage;

    private void Load()
    {
        var hostFile = _file;
        _uncopiedDamage = null;
        AppSettings? salvaged = null;
        AppSettings? parsed = null;
        if (File.Exists(hostFile))
        {
            string? text = null;
            byte[] raw = [];
            var utf8Ok = true; // true: the bytes are valid UTF-8
            for (var attempt = 0; attempt < 3 && text is null; attempt++)
            {
                try
                {
                    raw = File.ReadAllBytes(hostFile);
                    text = AtomicFile.DecodeStrict(raw, out utf8Ok);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(150); // an antivirus or indexer holding it for a moment
                }
            }

            if (text is null)
            {
                // Still unreadable: work with defaults but never write over the real file (it still holds the exclusions).
                LoadProblem = "settings.unreadable";
                _writeBlocked = true;
                ProtectionsUncertain = true; // until the file can be read again (restart, or «Riprova» in Settings)
                Current = WithoutBlankEntries(WithReviewAdditions(new AppSettings()));
                return;
            }

            try
            {
                // The text already read is the one used (a second read could meet the file held again and give defaults).
                if (RepeatsAProtectionList(text))
                {
                    // The same protection list twice (a hand edit): the reader would keep only one of them. Handled as
                    // damage: a byte-exact copy, and every entry of both kept below.
                    throw new System.Text.Json.JsonException("a protection list appears twice");
                }

                parsed = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(text, AtomicFile.JsonOptions) is { } v
                    ? AtomicFile.FillNulls(v, () => new AppSettings())
                    : new AppSettings();
                if (!utf8Ok)
                {
                    // Saved by hand in another encoding (read as Windows-1252, so «Niccolò» stays right): every setting is
                    // kept, a byte-exact copy is made, and the user checks the lists before anything is written over it.
                    var copiedAnsi = _keepCopy(hostFile, raw);
                    LoadProblem = copiedAnsi ? "settings.damaged" : "settings.damaged-no-copy";
                    if (!copiedAnsi)
                    {
                        _uncopiedDamage = raw;
                    }

                    ProtectionsUncertain = true;
                }
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
            {
                salvaged = Salvage(text, out var complete);
                // Never written over unless a copy of the damaged file exists (else the user checks first).
                var copied = _keepCopy(hostFile, raw);
                LoadProblem = copied ? "settings.damaged" : "settings.damaged-no-copy";
                if (!copied)
                {
                    _uncopiedDamage = raw;
                }

                ProtectionsUncertain = !complete | !copied | !utf8Ok;
            }
        }

        _stamp = StampOf(hostFile);
        _known = null; // set below from what was read
        // What was salvaged is used as it is: reading the file again could accept it (a list given twice) and lose entries.
        _mainParsed = parsed is not null && !ProtectionsUncertain;
        Current = WithoutBlankEntries(WithReviewAdditions(parsed ?? salvaged ?? AtomicFile.ReadJson(hostFile, () => new AppSettings())));
        _known = Current;
        if (!ProtectionsUncertain && _sideRead.Count > 0)
        {
            TryWrite(Current); // protections added in an earlier session that could not write them: now in the real file
        }
    }

    // Side files: settings.json.review.json (and settings.json.review-<n>.json when that one must not be touched).
    private readonly HashSet<string> _sideRead = new(StringComparer.OrdinalIgnoreCase); // fully taken in: may go after a write
    private bool _sideUnreadable; // one could not be read at all: kept, read again by «Riprova»
    private bool _sideUntrusted; // one was not fully read: never written over
    private string? _ownSideFile;
    private readonly HashSet<string> _sideFull = new(StringComparer.OrdinalIgnoreCase); // parsed whole (all of it is in Current)

    private IEnumerable<string> SideFiles()
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(_file))!;
        if (!Directory.Exists(dir))
        {
            return [];
        }

        try
        {
            return Directory.GetFiles(dir, Path.GetFileName(_file) + ".review*.json").Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _sideUnreadable = _sideUntrusted = ProtectionsUncertain = true;
            LoadProblem = LoadProblem == "settings.unreadable" ? LoadProblem : "settings.review-unreadable";
            return [];
        }
    }

    private AppSettings WithReviewAdditions(AppSettings s, bool onlyChanged = false)
    {
        static IReadOnlyList<string> U(IReadOnlyList<string>? a, IReadOnlyList<string>? b) => (a ?? []).Concat(b ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var f in SideFiles().Where(f => !onlyChanged || !SideUnchanged(f)).ToList())
        {
            AppSettings r;
            try
            {
                var sideRaw = File.ReadAllBytes(f);
                _sideHash[f] = Hash(sideRaw);
                var text = AtomicFile.DecodeStrict(sideRaw, out var sideUtf8);
                try
                {
                    if (!sideUtf8)
                    {
                        throw new System.Text.Json.JsonException("not UTF-8");
                    }

                    if (RepeatsAProtectionList(text))
                    {
                        throw new System.Text.Json.JsonException("a protection list appears twice"); // every entry of both kept below
                    }

                    r = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(text, AtomicFile.JsonOptions) ?? new AppSettings();
                    _sideRead.Add(f);
                    _sideFull.Add(f);
                }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
                {
                    // Damaged too: keep what is still readable, keep a copy, and stay careful until the user checks.
                    r = Salvage(text, out var complete);
                    if (!complete || !sideUtf8)
                    {
                        ProtectionsUncertain = _sideUntrusted = true;
                        LoadProblem ??= "settings.damaged";
                    }

                    if (_keepCopy(f, sideRaw))
                    {
                        _sideRead.Add(f); // a copy of this very damage exists: it may go once the user has checked
                    }
                    else
                    {
                        ProtectionsUncertain = _sideUntrusted = true;
                        LoadProblem ??= "settings.damaged";
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Held or not readable now: its protections are unknown, so nothing changes until it can be read.
                _sideUnreadable = _sideUntrusted = ProtectionsUncertain = true;
                // Told before any damage: the first step is to read it again («Riprova»), then the lists are checked.
                LoadProblem = LoadProblem == "settings.unreadable" ? LoadProblem : "settings.review-unreadable";
                continue;
            }

            if (_mainParsed && r.SideBase is { } sideBase && sideBase == _stamp && _sideFull.Contains(f))
            {
                // Written when the real file could not be saved, and the real file is still that same one: the side file
                // holds the user's latest lists, so a folder taken off the list then stays off.
                s = s with { PathExclusions = r.PathExclusions, ProtectedPlugins = r.ProtectedPlugins, ProtectedPluginPaths = r.ProtectedPluginPaths };
                continue;
            }

            s = s with
            {
                PathExclusions = U(s.PathExclusions, r.PathExclusions),
                ProtectedPlugins = U(s.ProtectedPlugins, r.ProtectedPlugins),
                ProtectedPluginPaths = U(s.ProtectedPluginPaths, r.ProtectedPluginPaths),
            };
        }

        return s;
    }

    /// <summary>SHA-256 of the settings file's bytes as TITAN last read or wrote it (any other change is a hand edit).</summary>
    private string? _stamp;

    /// <summary>The real file was read and understood whole at the start.</summary>
    private bool _mainParsed;

    /// <summary>The protections as TITAN last read or wrote them: only entries beyond these came from a hand edit.</summary>
    private AppSettings? _known;

    private static string Hash(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));

    /// <summary>Hash of each side file as TITAN last read or wrote it: one changed since (by hand) is never deleted or written over unread.</summary>
    private readonly Dictionary<string, string> _sideHash = new(StringComparer.OrdinalIgnoreCase);

    private bool SideUnchanged(string f)
    {
        try
        {
            return !File.Exists(f) || (_sideHash.TryGetValue(f, out var h) && h == Hash(File.ReadAllBytes(f)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Writes the settings and remembers the hash of exactly these bytes (a hand edit right after is still seen).</summary>
    private void WriteOwn(AppSettings s)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(s, AtomicFile.JsonOptions);
        AtomicFile.WriteAllText(_file, json);
        _stamp = Hash(new System.Text.UTF8Encoding(false).GetBytes(json));
        _known = s;
    }

    private static string? StampOf(string file)
    {
        try
        {
            return File.Exists(file) ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The file was changed by someone else since TITAN read it (a hand edit while TITAN runs): handled as at a start.
    /// Readable: its protections are added to <paramref name="s"/>, so a save never takes one away. Damaged: a byte-exact
    /// copy is kept and what can be salvaged is added; without the copy, or when not everything could be salvaged, the
    /// protections become uncertain and nothing is written over the file until the user checks them.
    /// </summary>
    private AppSettings WithOutsideProtections(AppSettings s)
    {
        if (!File.Exists(_file))
        {
            return s;
        }

        byte[] raw;
        try
        {
            raw = File.ReadAllBytes(_file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return s; // held for a moment: the write below fails too, or the next save looks again
        }

        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw));
        if (hash == _stamp)
        {
            return s;
        }

        var text = AtomicFile.DecodeStrict(raw, out var utf8);
        AppSettings outside;
        try
        {
            if (!utf8)
            {
                throw new System.Text.Json.JsonException("not UTF-8"); // as at a start: copied, and the user checks
            }

            if (RepeatsAProtectionList(text))
            {
                throw new System.Text.Json.JsonException("a protection list appears twice");
            }

            outside = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(text, AtomicFile.JsonOptions) is { } v
                ? AtomicFile.FillNulls(v, () => new AppSettings())
                : new AppSettings();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            outside = Salvage(text, out var complete);
            var copied = _keepCopy(_file, raw);
            LoadProblem = copied ? "settings.damaged" : "settings.damaged-no-copy";
            if (!copied)
            {
                _uncopiedDamage = raw;
            }

            ProtectionsUncertain |= !complete | !copied | !utf8;
        }

        _stamp = hash; // taken in: the same bytes are not taken in twice
        // Only what the hand edit added comes in: an entry the user removed in TITAN since never comes back.
        var known = _known;
        IReadOnlyList<string> U(IReadOnlyList<string> mine, IReadOnlyList<string> disk, IReadOnlyList<string>? before) =>
            mine.Concat(disk.Where(x => before is null || !before.Contains(x, StringComparer.OrdinalIgnoreCase)))
                .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var merged = s with
        {
            PathExclusions = U(s.PathExclusions, outside.PathExclusions, known?.PathExclusions),
            ProtectedPlugins = U(s.ProtectedPlugins, outside.ProtectedPlugins, known?.ProtectedPlugins),
            ProtectedPluginPaths = U(s.ProtectedPluginPaths, outside.ProtectedPluginPaths, known?.ProtectedPluginPaths),
        };
        Current = merged;
        return merged;
    }

    private bool TryWrite(AppSettings s)
    {
        var wasUncertain = ProtectionsUncertain;
        s = WithOutsideProtections(s);
        if (ProtectionsUncertain && !wasUncertain)
        {
            return false; // a hand edit just made them uncertain: kept aside by the caller, never written over the file
        }

        // A damaged file of which no copy exists yet is never written over: the copy is tried again first (space may have
        // been freed since), and without it nothing is written.
        if (_uncopiedDamage is { } damage)
        {
            if (!_keepCopy(_file, damage))
            {
                return false;
            }

            _uncopiedDamage = null;
        }

        try
        {
            WriteOwn(s);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        DeleteTakenSideFiles();

        return true;
    }

    /// <summary>True until the protections are known again (see ISettingsStore).</summary>
    public bool ProtectionsUncertain { get; private set; }

    private static readonly string[] ProtectionLists = ["pathExclusions", "protectedPlugins", "protectedPluginPaths"];

    /// <summary>
    /// Reads, from a damaged settings file, the lists that protect the user's things, as far as the text is intact. complete
    /// is true only if every one of them was found whole (so nothing the user protected can be missing).
    /// </summary>
    /// <summary>An empty or null entry in a protection list (a hand edit) protects nothing and is never kept.</summary>
    private static AppSettings WithoutBlankEntries(AppSettings s)
    {
        static IReadOnlyList<string> C(IReadOnlyList<string>? l) => (l ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        s = s with { PathExclusions = C(s.PathExclusions), ProtectedPlugins = C(s.ProtectedPlugins), ProtectedPluginPaths = C(s.ProtectedPluginPaths) };
        // A hand-edited value outside the known choices (e.g. «"profile": 7») goes back to the default, so no page or
        // text ever meets a choice it does not know; the profile is then worked out from the hardware again.
        if (!Enum.IsDefined(s.Theme))
        {
            s = s with { Theme = ThemeChoice.System };
        }

        if (!Enum.IsDefined(s.Mode))
        {
            s = s with { Mode = AppMode.Simple };
        }

        if (!Enum.IsDefined(s.Profile))
        {
            s = s with { Profile = Resources.ResourceProfile.Balanced, ProfileDetected = false };
        }

        return s;
    }

    /// <summary>True when one of the protection lists is written more than once (letter case ignored) at the top level.</summary>
    internal static bool RepeatsAProtectionList(string text)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reader = new System.Text.Json.Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(text), new System.Text.Json.JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip });
        try
        {
            while (reader.Read())
            {
                if (reader.TokenType == System.Text.Json.JsonTokenType.PropertyName && reader.CurrentDepth == 1
                    && reader.GetString() is { } p && Array.Exists(ProtectionLists, n => n.Equals(p, StringComparison.OrdinalIgnoreCase)) && !seen.Add(p))
                {
                    return true;
                }
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // damaged anyway: the normal reading says so
        }

        return false;
    }

    internal static AppSettings Salvage(string text, out bool complete)
    {
        var lists = new Dictionary<string, (List<string> Items, bool Whole)>(StringComparer.OrdinalIgnoreCase);
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var reader = new System.Text.Json.Utf8JsonReader(bytes, new System.Text.Json.JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip });
        string? inList = null;
        try
        {
            while (reader.Read())
            {
                var prop = inList is null && reader.TokenType == System.Text.Json.JsonTokenType.PropertyName && reader.CurrentDepth == 1 ? reader.GetString() : null;
                if (prop is not null && Array.Find(ProtectionLists, n => n.Equals(prop, StringComparison.OrdinalIgnoreCase)) is { } name)
                {
                    if (reader.Read() && reader.TokenType == System.Text.Json.JsonTokenType.StartArray)
                    {
                        inList = name;
                        lists[name] = (lists.TryGetValue(name, out var earlier) ? earlier.Items : [], false); // twice: both kept
                    }
                }
                else if (inList is not null && reader.TokenType == System.Text.Json.JsonTokenType.String)
                {
                    lists[inList].Items.Add(reader.GetString()!);
                }
                else if (inList is not null && reader.TokenType == System.Text.Json.JsonTokenType.EndArray)
                {
                    lists[inList] = (lists[inList].Items, true);
                    inList = null;
                }
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // The damage starts here: what was read before it is kept.
        }
        catch (InvalidOperationException)
        {
        }

        complete = ProtectionLists.All(n => lists.TryGetValue(n, out var l) && l.Whole);
        IReadOnlyList<string> Of(string n) => lists.TryGetValue(n, out var l) ? l.Items : [];
        return OtherSettingsThatRead(text) with { PathExclusions = Of("pathExclusions"), ProtectedPlugins = Of("protectedPlugins"), ProtectedPluginPaths = Of("protectedPluginPaths") };
    }

    /// <summary>
    /// When the file is well-formed JSON and only some values are wrong («"theme": "Neon"», a date that is not a date),
    /// every other setting is kept one by one: only the wrong values go back to their defaults (language, first run,
    /// close-to-tray… never lost because of one bad value). Protection lists are taken by <see cref="Salvage"/> itself.
    /// </summary>
    private static AppSettings OtherSettingsThatRead(string text)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(text, null, new System.Text.Json.JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip })
                is not System.Text.Json.Nodes.JsonObject o)
            {
                return new AppSettings();
            }

            var good = new System.Text.Json.Nodes.JsonObject();
            foreach (var (name, value) in o.ToList())
            {
                if (Array.Exists(ProtectionLists, n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) || good.Any(g => g.Key.Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var one = new System.Text.Json.Nodes.JsonObject { [name] = value?.DeepClone() };
                try
                {
                    _ = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(one.ToJsonString(), AtomicFile.JsonOptions);
                    good[name] = value?.DeepClone();
                }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException or ArgumentException or InvalidOperationException or FormatException)
                {
                    // this one value goes back to its default
                }
            }

            return System.Text.Json.JsonSerializer.Deserialize<AppSettings>(good.ToJsonString(), AtomicFile.JsonOptions) is { } v
                ? AtomicFile.FillNulls(v, () => new AppSettings())
                : new AppSettings();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException or ArgumentException or InvalidOperationException or FormatException)
        {
            return new AppSettings(); // not even well-formed: only the protection lists are taken
        }
    }

    public event EventHandler<AppSettings>? Changed;

    public AppSettings Current { get; private set; }

    public string? LoadProblem { get; private set; }

    public bool ConfirmProtections()
    {
        if (!ProtectionsUncertain)
        {
            return true;
        }

        TakeInChangedSideFiles(); // a side file edited by hand meanwhile: what it holds now is in the lists confirmed

        if (_writeBlocked || _sideUnreadable)
        {
            // Unreadable file: try to read it again now (the program holding it may have let it go). What the user protected
            // in this session is kept whatever happens (also if it could not be put aside).
            var kept = Current;
            ProtectionsUncertain = false;
            LoadProblem = null;
            _writeBlocked = _sideUnreadable = _sideUntrusted = false;
            _sideRead.Clear();
            _sideFull.Clear();
            Load();
            static IReadOnlyList<string> U(IReadOnlyList<string> a, IReadOnlyList<string> b) => a.Concat(b).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var merged = Current with
            {
                PathExclusions = U(Current.PathExclusions, kept.PathExclusions),
                ProtectedPlugins = U(Current.ProtectedPlugins, kept.ProtectedPlugins),
                ProtectedPluginPaths = U(Current.ProtectedPluginPaths, kept.ProtectedPluginPaths),
            };
            var added = !merged.PathExclusions.SequenceEqual(Current.PathExclusions) || !merged.ProtectedPlugins.SequenceEqual(Current.ProtectedPlugins)
                || !merged.ProtectedPluginPaths.SequenceEqual(Current.ProtectedPluginPaths);
            Current = merged;
            if (added && !ProtectionsUncertain && !TryWrite(Current))
            {
                ProtectionsUncertain = true; // they could not be written: stay careful rather than lose them at the next start
            }

            if (added && ProtectionsUncertain)
            {
                Current = KeepAside(Current);
            }
            Changed?.Invoke(this, Current);
            return !ProtectionsUncertain;
        }

        if (!TryWrite(Current))
        {
            return false;
        }

        ProtectionsUncertain = false;
        Changed?.Invoke(this, Current);
        return true;
    }

    /// <summary>Side files whose whole content is now in the real file (and that nobody changed since) go away.</summary>
    private void DeleteTakenSideFiles()
    {
        foreach (var f in _sideRead.ToList())
        {
            if (!SideUnchanged(f))
            {
                continue; // changed by hand since it was read: kept, and taken in at the next start
            }

            try
            {
                File.Delete(f); // only side files whose content is now in the real file
                _sideRead.Remove(f);
                _sideFull.Remove(f);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // merged again (no duplicates) at the next start
            }
        }
    }

    /// <summary>
    /// Side files written or changed by someone else since TITAN read them are read again, exactly as at a start (damage:
    /// a byte-exact copy, and the lists become uncertain): their protections are in Current from now on.
    /// </summary>
    /// <returns>The entries that came in this way.</returns>
    private AppSettings TakeInChangedSideFiles()
    {
        var before = Current;
        Current = WithoutBlankEntries(WithReviewAdditions(Current, onlyChanged: true));
        static IReadOnlyList<string> New(IReadOnlyList<string> after, IReadOnlyList<string> was) => after.Except(was, StringComparer.OrdinalIgnoreCase).ToList();
        return new AppSettings
        {
            PathExclusions = New(Current.PathExclusions, before.PathExclusions),
            ProtectedPlugins = New(Current.ProtectedPlugins, before.ProtectedPlugins),
            ProtectedPluginPaths = New(Current.ProtectedPluginPaths, before.ProtectedPluginPaths),
        };
    }

    /// <returns><paramref name="settings"/> with every protection a hand edit of a side file added.</returns>
    private AppSettings KeepAside(AppSettings settings)
    {
        // A side file changed by hand is first read like at a start, never written over unread.
        var added = TakeInChangedSideFiles();
        static IReadOnlyList<string> U(IReadOnlyList<string> a, IReadOnlyList<string> b) => a.Concat(b).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        settings = settings with
        {
            PathExclusions = U(settings.PathExclusions, added.PathExclusions),
            ProtectedPlugins = U(settings.ProtectedPlugins, added.ProtectedPlugins),
            ProtectedPluginPaths = U(settings.ProtectedPluginPaths, added.ProtectedPluginPaths),
        };

        // A side file not fully read is never written over: what this session protects goes to a file of its own.
        // It is one file per data folder, reused at every start (never one more file per start).
        var target = _sideUntrusted
            ? _ownSideFile ??= _sideFull.FirstOrDefault(f => !f.EndsWith(".review.json", StringComparison.OrdinalIgnoreCase))
                ?? _file + ".review-" + DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".json"
            : ReviewFile;
        try
        {
            var json = System.Text.Json.JsonSerializer.Serialize(new AppSettings
            {
                PathExclusions = settings.PathExclusions,
                ProtectedPlugins = settings.ProtectedPlugins,
                ProtectedPluginPaths = settings.ProtectedPluginPaths,
                SideBase = ProtectionsUncertain || _writeBlocked ? null : _stamp, // only when it stands in for a readable real file
            }, AtomicFile.JsonOptions);
            AtomicFile.WriteAllText(target, json);
            _sideHash[target] = Hash(new System.Text.UTF8Encoding(false).GetBytes(json));
            _sideRead.Add(target); // all it holds is in Current
            _sideFull.Add(target);
            foreach (var other in _sideFull.Where(o => !o.Equals(target, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                if (!SideUnchanged(other))
                {
                    continue; // changed by hand: kept for the next start
                }

                try
                {
                    File.Delete(other); // read whole, and now all inside the target: no pile of side files
                    _sideFull.Remove(other);
                    _sideRead.Remove(other);
                }
                catch (Exception dex) when (dex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still in Current for this session; «Riprova» and the confirmation keep them too.
        }

        return settings;
    }

    public void RefreshFromDisk()
    {
        var before = Current;
        var wasUncertain = ProtectionsUncertain;
        TakeInChangedSideFiles();
        var after = WithOutsideProtections(Current);
        if (!ReferenceEquals(before, after) || ProtectionsUncertain != wasUncertain)
        {
            Changed?.Invoke(this, Current); // the exclusion list and plugin protections follow at once
        }
    }

    public void Save(AppSettings settings)
    {
        settings = WithOutsideProtections(settings);
        // While the protections are uncertain nothing is written: the damaged file stays as it is (the next start salvages
        // and asks again) until the user confirms the lists on the Settings page.
        if (!_writeBlocked && !ProtectionsUncertain)
        {
            try
            {
                WriteOwn(settings);
                DeleteTakenSideFiles(); // a copy put aside after an earlier failed write is not needed any more
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Full disk, read-only or held file: the change applies now, and the protections are put in the side file
                // too, so a folder or plugin protected now is still protected at the next start even if no later save works.
                settings = KeepAside(settings);
            }
        }
        else
        {
            // Only the protections are kept aside (never over the real file): folders and plugins the user protects now
            // are still protected at the next start, whatever happens before the check.
            settings = KeepAside(settings);
        }

        Current = settings;
        Changed?.Invoke(this, settings);
    }
}

public sealed class InMemorySettingsStore : ISettingsStore
{
    public InMemorySettingsStore(AppSettings? initial = null) => Current = initial ?? new AppSettings();

    public event EventHandler<AppSettings>? Changed;

    public AppSettings Current { get; private set; }

    public void Save(AppSettings settings)
    {
        Current = settings;
        Changed?.Invoke(this, settings);
    }
}

/// <summary>Backend gate: modifications only outside safe mode and with valid system locations. Every plan still needs its specific confirmation.</summary>
public sealed class ModificationGate : IModificationGate
{
    private readonly ISettingsStore _settings;
    private readonly Func<bool> _safeMode;
    private readonly Func<bool> _locationsValid;

    public ModificationGate(ISettingsStore settings, Func<bool> safeMode, Func<bool> locationsValid)
    {
        _settings = settings;
        _safeMode = safeMode;
        _locationsValid = locationsValid;
    }

    public string CheckModificationsAllowed()
    {
        if (!_locationsValid())
        {
            return RefusalCodes.LocationsUnknown; // not safe mode: it does not end with a restart
        }

        if (_safeMode())
        {
            return RefusalCodes.SafeMode;
        }

        if (_settings.ProtectionsUncertain)
        {
            return _settings.LoadProblem is "settings.unreadable" or "settings.review-unreadable" ? RefusalCodes.SettingsUnreadable : RefusalCodes.SettingsUncertain; // the folders and plugins the user protected may be missing: nothing is changed
        }

        return RefusalCodes.None;
    }
}
