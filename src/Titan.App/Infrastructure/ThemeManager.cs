using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using VoltMachyne.Titan.Core.Settings;

namespace VoltMachyne.Titan.App.Infrastructure;

/// <summary>Light, dark, system and Windows high contrast. The palette is always the first merged dictionary.</summary>
public static class ThemeManager
{
    public const string Dark = "dark";
    public const string Light = "light";
    public const string HighContrast = "high-contrast";

    private static readonly string[] Keys =
    [
        "Brush.Window", "Brush.Panel", "Brush.PanelAlt", "Brush.Border", "Brush.Text", "Brush.TextMuted", "Brush.Accent", "Brush.AccentText",
        "Brush.AccentSoft", "Brush.Safe", "Brush.Warning", "Brush.Danger", "Brush.Selection", "Brush.Focus", "Brush.DemoBanner",
        "Brush.Hover", "Brush.Line", "Brush.TextDisabled", "Brush.Popup", "Brush.SelectionText", "Brush.SelectionMark",
        "Brush.SelectionEdge",
    ];

    /// <summary>Raised after a palette switch (theme or high contrast changed while TITAN runs): views rebind brushes that a
    /// converter or code picked once, and code-drawn controls repaint.</summary>
    public static event EventHandler? ThemeChanged;

    /// <summary>Every token a palette must define (checked by the UI tests for light, dark and high contrast).</summary>
    public static IReadOnlyList<string> TokenKeys => Keys;

    public static string Current { get; private set; } = Dark;

    public static string Resolve(ThemeChoice choice, bool? forceHighContrast = null)
    {
        if (forceHighContrast ?? SystemParameters.HighContrast)
        {
            return HighContrast;
        }

        return choice switch
        {
            ThemeChoice.Light => Light,
            ThemeChoice.Dark => Dark,
            _ => SystemUsesLightTheme() ? Light : Dark,
        };
    }

    public static void Apply(ResourceDictionary resources, string theme)
    {
        ArgumentNullException.ThrowIfNull(resources);
        // Settings saves and Windows broadcasts call this often: only a real change swaps the palette and tells the views
        // (a needless rebind would reset the open page's scroll, focus and selection).
        var signature = theme == HighContrast
            ? $"{theme}|{SystemColors.WindowColor}|{SystemColors.WindowTextColor}|{SystemColors.HighlightColor}|{SystemColors.HighlightTextColor}|{SystemColors.GrayTextColor}"
            : theme;
        if (resources.MergedDictionaries.Count > 0 && _applied.TryGetTarget(out var last) && ReferenceEquals(last, resources) && _signature == signature)
        {
            return;
        }

        var palette = theme == HighContrast ? BuildHighContrast() : new ResourceDictionary { Source = new Uri($"pack://application:,,,/PcOptimizerProTitan;component/Themes/{(theme == Light ? "Light" : "Dark")}.xaml", UriKind.Absolute) };
        if (resources.MergedDictionaries.Count > 0)
        {
            resources.MergedDictionaries[0] = palette;
        }
        else
        {
            resources.MergedDictionaries.Add(palette);
        }

        var changed = _signature is not null;
        Current = theme;
        _signature = signature;
        _applied.SetTarget(resources);
        if (changed)
        {
            ThemeChanged?.Invoke(null, EventArgs.Empty); // not at the first apply: nothing is bound yet
        }
    }

    private static readonly WeakReference<ResourceDictionary> _applied = new(new ResourceDictionary());
    private static string? _signature;

    public static bool SystemUsesLightTheme()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is int v && v == 1;
        }
        catch (System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>The high-contrast palette: system colours for EVERY brush the themes define (a missing key would leave a
    /// style without its colour, e.g. a primary button's label on no background).</summary>
    internal static ResourceDictionary BuildHighContrast()
    {
        var d = new ResourceDictionary();
        var map = new Dictionary<string, Brush>
        {
            ["Brush.Window"] = SystemColors.WindowBrush,
            ["Brush.Panel"] = SystemColors.WindowBrush,
            ["Brush.PanelAlt"] = SystemColors.WindowBrush,
            ["Brush.Border"] = SystemColors.WindowTextBrush,
            ["Brush.Text"] = SystemColors.WindowTextBrush,
            ["Brush.TextMuted"] = SystemColors.WindowTextBrush,
            ["Brush.Accent"] = SystemColors.HighlightBrush,
            ["Brush.AccentText"] = SystemColors.HighlightTextBrush,
            ["Brush.AccentSoft"] = SystemColors.WindowBrush,
            ["Brush.Safe"] = SystemColors.WindowTextBrush,
            ["Brush.Warning"] = SystemColors.WindowTextBrush,
            ["Brush.Danger"] = SystemColors.WindowTextBrush,
            // Selected or highlighted rows and items keep the window colours (every text in them stays readable, whatever
            // style it has) and show the state with a highlight-coloured edge.
            ["Brush.Selection"] = SystemColors.WindowBrush,
            ["Brush.Focus"] = SystemColors.HighlightBrush,
            ["Brush.DemoBanner"] = SystemColors.WindowBrush,
            ["Brush.Hover"] = SystemColors.WindowBrush,
            ["Brush.Line"] = SystemColors.WindowTextBrush,
            ["Brush.TextDisabled"] = SystemColors.GrayTextBrush,
            ["Brush.Popup"] = SystemColors.WindowBrush,
            ["Brush.SelectionText"] = SystemColors.WindowTextBrush,
            ["Brush.SelectionMark"] = SystemColors.HighlightBrush,
            ["Brush.SelectionEdge"] = SystemColors.HighlightBrush,
            ["Brush.AccentHi"] = SystemColors.HighlightBrush,
            ["Brush.AccentGradient"] = SystemColors.HighlightBrush,
            // Disk map: plain window boxes with text-coloured edges (no colour shades, labels in window text).
            ["Brush.MapGap"] = SystemColors.WindowTextBrush,
        };
        for (var n = 1; n <= 8; n++)
        {
            map["Brush.Map" + n] = SystemColors.WindowBrush;
        }

        foreach (var (k, v) in map)
        {
            d[k] = v;
        }

        return d;
    }
}
