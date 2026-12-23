using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace VoltMachyne.Titan.App.UiTests;

/// <summary>
/// Readability of every text on screen (release gate, docs/VISUAL-QA.md): size never below 12 px at 100 %, contrast never below
/// 4.5:1 (3:1 for large text), orange text only for labels of 12 px semibold or more, and no clipped or cut («…») single-line text.
/// Also collects the numbers for the report: smallest size and lowest contrast found.
/// </summary>
internal static class TextAudit
{
    public const double MinSize = 12;

    public sealed record Stats(double SmallestSize, string SmallestText, double LowestContrast, string LowestText, int Texts);

    public static string TextOf(TextBlock tb) => !string.IsNullOrEmpty(tb.Text) ? tb.Text : string.Concat(tb.Inlines.OfType<Run>().Select(r => r.Text));

    /// <summary>Adds the defects of <paramref name="root"/> to <paramref name="problems"/> and folds its numbers into <paramref name="stats"/>.</summary>
    public static Stats Inspect(FrameworkElement root, string tag, List<string> problems, Stats? stats = null, Brush? background = null, bool highContrast = false)
    {
        stats ??= new Stats(double.MaxValue, string.Empty, double.MaxValue, string.Empty, 0);
        var accent = (Application.Current.TryFindResource("Brush.Accent") as SolidColorBrush)?.Color;
        foreach (var tb in RenderTests.Descendants<TextBlock>(root).Where(RenderTests.IsShown))
        {
            var text = TextOf(tb);
            if (string.IsNullOrWhiteSpace(text) || VisualQaTests.IsIcon(tb))
            {
                continue;
            }

            stats = stats with { Texts = stats.Texts + 1 };
            if (tb.FontSize < stats.SmallestSize)
            {
                stats = stats with { SmallestSize = tb.FontSize, SmallestText = Short(text) };
            }

            if (tb.FontSize < MinSize - 0.01)
            {
                problems.Add($"{tag}: text smaller than {MinSize} px ({tb.FontSize:0.#}) «{Short(text)}»");
            }

            if (tb.TextWrapping == TextWrapping.NoWrap && tb.ActualWidth > 0)
            {
                var ft = new FormattedText(text, CultureInfo.CurrentUICulture, tb.FlowDirection, new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch), tb.FontSize, Brushes.Black, null, TextOptions.GetTextFormattingMode(tb), 1.0);
                var room = tb.ActualWidth - tb.Padding.Left - tb.Padding.Right;
                if (ft.WidthIncludingTrailingWhitespace > room + 1.5)
                {
                    problems.Add($"{tag}: text cut or clipped ({ft.Width:0} px in {room:0} px{(tb.TextTrimming == TextTrimming.None ? string.Empty : ", shown with …")}) «{Short(text)}»");
                }
            }

            if (highContrast || VisualQaTests.IsDimmed(tb) || tb.Foreground is not SolidColorBrush fg || VisualQaTests.Behind(tb, background, fg.Color) is not { } bg)
            {
                continue;
            }

            var ratio = VisualQaTests.Contrast(VisualQaTests.Blend(fg.Color, bg), bg);
            if (ratio < stats.LowestContrast)
            {
                stats = stats with { LowestContrast = ratio, LowestText = Short(text) };
            }

            var semibold = tb.FontWeight.ToOpenTypeWeight() >= 600;
            if (accent is { } a && fg.Color == a && Luminance(bg) < 0.2 && !(tb.FontSize >= MinSize && semibold))
            {
                problems.Add($"{tag}: orange text on a dark background must be a label of {MinSize} px semibold or more ({tb.FontSize:0.#} px) «{Short(text)}»");
            }
        }

        return stats;
    }

    private static double Luminance(Color c)
    {
        static double Ch(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
    }

    private static string Short(string s) => s.Length > 60 ? s[..60] + "…" : s;
}
