using System.ComponentModel;
using System.Globalization;
using System.Text.Json;

namespace VoltMachyne.Titan.Presentation.Localization;

/// <summary>
/// Runtime-switchable string resources (Italian default, English). Bind to the indexer: [key].
/// Missing keys show as "⟦key⟧" so they are visible in tests and screenshots, never silently empty.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static readonly IReadOnlyList<string> Languages = ["it", "en"];

    private static readonly Lazy<Dictionary<string, Dictionary<string, string>>> Tables = new(LoadAll);
    private string _language = "it";

    private Loc()
    {
    }

    public static Loc Instance { get; } = new();

    /// <summary>Every key requested but not found since start (used by tests to fail on missing translations).</summary>
    public static System.Collections.Concurrent.ConcurrentDictionary<string, byte> MissingKeys { get; } = new(StringComparer.Ordinal);

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler? LanguageChanged;

    public string Language
    {
        get => _language;
        set
        {
            var v = Resolve(value);
            if (v == _language)
            {
                return;
            }

            _language = v;
            CultureInfo.DefaultThreadCurrentUICulture = Culture;
            CultureInfo.CurrentUICulture = Culture;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
            LanguageChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public CultureInfo Culture => CultureInfo.GetCultureInfo(_language == "en" ? "en-US" : "it-IT");

    public string this[string key] => Get(_language, key);

    public static string T(string key) => Instance[key];

    public static string F(string key, params object?[] args) => string.Format(Instance.Culture, Instance[key], args);

    public static IReadOnlyCollection<string> Keys(string lang) => Tables.Value[lang].Keys;

    public static bool Has(string lang, string key) => Tables.Value.TryGetValue(lang, out var t) && t.ContainsKey(key);

    /// <summary>"system" follows the Windows display language: Italian if it is Italian, otherwise English.</summary>
    public static string Resolve(string? setting) => setting switch
    {
        "it" => "it",
        "en" => "en",
        _ => CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "it" ? "it" : "en",
    };

    private static string Get(string lang, string key)
    {
        if (Tables.Value[lang].TryGetValue(key, out var v))
        {
            return v;
        }

        MissingKeys.TryAdd(key, 0);
        return "⟦" + key + "⟧";
    }

    private static Dictionary<string, Dictionary<string, string>> LoadAll()
    {
        var all = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var lang in Languages)
        {
            using var s = typeof(Loc).Assembly.GetManifestResourceStream($"strings.{lang}.json")
                ?? throw new InvalidOperationException("Missing strings for " + lang);
            all[lang] = JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? [];
        }

        return all;
    }
}
