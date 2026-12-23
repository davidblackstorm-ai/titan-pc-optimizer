using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using VoltMachyne.Titan.App.Infrastructure;
using VoltMachyne.Titan.App.Services;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.App.UiTests;

/// <summary>
/// Visual QA crawler (grave defects for the release gate): opens EVERY page, expands every «Dettagli» expander, opens every
/// drop-down list and the confirmation/information dialogs, in light, dark and high contrast, Italian and English. Fails on
/// framework text on screen («System.Windows.Controls.TextBlock», «{Binding …}», view-model names), untranslated keys,
/// empty labels, and text below WCAG AA contrast (4.5:1, 3:1 for large text) against what is really behind it.
/// Screenshots of every page, every opened list and every dialog go to the CI artifacts (docs/VISUAL-QA.md explains them).
/// </summary>
public sealed partial class VisualQaTests
{
    [GeneratedRegex(@"System\.|Windows\.Controls|\{Binding|ViewModel|\[\w+\.\w+\]", RegexOptions.CultureInvariant)]
    private static partial Regex FrameworkText();

    [GeneratedRegex(@"^[a-z][a-z0-9]*(\.[a-z0-9-]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyShape();

    public static readonly TheoryData<string, string> Matrix = new()
    {
        { ThemeManager.Dark, "it" },
        { ThemeManager.Light, "it" },
        { ThemeManager.Dark, "en" },
        { ThemeManager.Light, "en" },
        { ThemeManager.HighContrast, "it" },
    };

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Every_page_list_and_dialog_shows_no_framework_text_and_readable_contrast(string theme, string lang)
    {
        var problems = new List<string>();
        var shots = new List<string>();
        UiThread.Run(async () =>
        {
            Loc.MissingKeys.Clear();
            Loc.Instance.Language = lang;
            ThemeManager.Apply(Application.Current.Resources, theme);
            var (host, root, shell) = RenderTests.Build(AppMode.Simple);
            root.Width = 1366;
            root.Height = 720;
            host.Window.UpdatePanel(1366);
            try
            {
                foreach (var key in shell.Pages.Keys)
                {
                    shell.NavigateTo(key);
                    await shell.Pages[key].ActivateAsync();
                    await UiThread.Settle();
                    foreach (var ex in RenderTests.Descendants<Expander>(root).Where(RenderTests.IsShown))
                    {
                        ex.IsExpanded = true;
                    }

                    await UiThread.Settle();
                    root.UpdateLayout();
                    var tag = $"{theme}-{lang}/{key}";
                    Check(root, tag, theme, problems);
                    shots.Add(Shot(root, $"{theme}_{lang}_{key}"));

                    var n = 0;
                    foreach (var combo in RenderTests.Descendants<ComboBox>(root).Where(c => RenderTests.IsShown(c) && c.IsEnabled && c.HasItems).ToList())
                    {
                        combo.IsDropDownOpen = true;
                        await UiThread.Settle();
                        if (combo.Template.FindName("PART_Popup", combo) is Popup { Child: FrameworkElement list })
                        {
                            list.UpdateLayout();
                            Check(list, $"{tag}/list:{AutomationProperties.GetName(combo)}", theme, problems, popup: true);
                            if (n++ < 3)
                            {
                                shots.Add(Shot(list, $"{theme}_{lang}_{key}_list{n}"));
                            }
                        }
                        else
                        {
                            problems.Add($"{tag}: drop-down «{AutomationProperties.GetName(combo)}» has no themed popup");
                        }

                        combo.IsDropDownOpen = false;
                    }
                }

                // Row menu («⋯»): themed panel (solid popup colour), readable entries.
                shell.NavigateTo("files");
                await ((VoltMachyne.Titan.Presentation.ViewModels.FilesViewModel)shell.Pages["files"]).AnalyzeAsync();
                await UiThread.Settle();
                root.UpdateLayout();
                var more = RenderTests.Descendants<Button>(root).FirstOrDefault(b => RenderTests.IsShown(b) && b.ContextMenu is not null);
                if (more is null)
                {
                    problems.Add($"{theme}-{lang}: no «⋯» row menu on the largest files");
                }
                else
                {
                    more.ContextMenu!.PlacementTarget = more;
                    more.ContextMenu.IsOpen = true;
                    await UiThread.Settle();
                    var menu = more.ContextMenu;
                    menu.UpdateLayout();
                    var panelBorder = RenderTests.Descendants<Border>(menu).FirstOrDefault();
                    var want = (SolidColorBrush)Application.Current.FindResource("Brush.Popup");
                    if (panelBorder?.Background is not SolidColorBrush { Color.A: 255 } bgb || bgb.Color != want.Color)
                    {
                        problems.Add($"{theme}-{lang}: row menu has no themed background (found {panelBorder?.Background?.ToString() ?? "none"}, items {menu.Items.Count})");
                    }

                    Check(menu, $"{theme}-{lang}/row-menu", theme, problems, popup: true, background: want);
                    shots.Add(Shot(menu, $"{theme}_{lang}_row_menu"));
                    menu.IsOpen = false;
                }

                // Dialogs, as the user sees them.
                foreach (var (name, w) in new (string, Window)[]
                {
                    ("confirm", new ConfirmWindow(Loc.T("cleaner.confirm-title"), Loc.F("op.confirm-summary", 12, "1,2 GB", Format.Risk(RiskLevel.Low)) + "\n\n" + Loc.T("op.reversible"), RiskLevel.Low, Loc.T("op.confirm-button"))),
                    ("info", new InfoWindow(Loc.T("app.title"), Loc.T("firstrun.text"))),
                })
                {
                    w.ShowActivated = false;
                    w.Left = -4000;
                    w.Show();
                    await UiThread.Settle();
                    if (w.Content is FrameworkElement c)
                    {
                        Check(c, $"{theme}-{lang}/dialog:{name}", theme, problems, background: w.Background);
                        shots.Add(Shot(c, $"{theme}_{lang}_dialog_{name}", w.Background));
                    }

                    w.Close();
                }

                problems.AddRange(Loc.MissingKeys.Keys.Select(k => $"{theme}-{lang}: missing-text: {k}"));
            }
            finally
            {
                host.Close();
            }
        });

        Directory.CreateDirectory(Path.Combine(RenderTests.Artifacts, "ui"));
        File.WriteAllText(Path.Combine(RenderTests.Artifacts, "ui", $"visual-qa-{theme}-{lang}.json"),
            JsonSerializer.Serialize(new { theme, lang, defects = problems.Count, problems, screenshots = shots }, new JsonSerializerOptions { WriteIndented = true }));
        WriteContactSheet();
        Assert.True(problems.Count == 0, $"{problems.Count} visual defects:{Environment.NewLine}" + string.Join(Environment.NewLine, problems.Take(80)));
    }

    /// <summary>artifacts/visual-qa/index.html: every screenshot on one page, grouped by theme and language (docs/VISUAL-QA.md).</summary>
    private static void WriteContactSheet()
    {
        var dir = Path.Combine(RenderTests.Artifacts, "visual-qa");
        if (!Directory.Exists(dir))
        {
            return;
        }

        var html = new System.Text.StringBuilder("<!DOCTYPE html><meta charset=\"utf-8\"><title>TITAN visual QA</title><style>body{font:13px Segoe UI,sans-serif;background:#888;margin:16px}figure{display:inline-block;margin:6px;vertical-align:top}img{max-width:420px;border:1px solid #333;display:block}figcaption{font-size:11px}</style><h1>TITAN — visual QA contact sheet</h1>");
        foreach (var group in Directory.GetFiles(dir, "*.png").Select(Path.GetFileName).OrderBy(f => f, StringComparer.Ordinal).GroupBy(f => string.Join('_', f!.Split('_').Take(2))))
        {
            html.Append("<h2>").Append(group.Key).Append("</h2>");
            foreach (var f in group)
            {
                html.Append("<figure><a href=\"").Append(f).Append("\"><img loading=\"lazy\" src=\"").Append(f).Append("\"></a><figcaption>").Append(f).Append("</figcaption></figure>");
            }
        }

        File.WriteAllText(Path.Combine(dir, "index.html"), html.ToString());
    }

    private static string Shot(FrameworkElement e, string name, Brush? background = null)
    {
        var file = Path.Combine(RenderTests.Artifacts, "visual-qa", name + ".png");
        RenderTests.Save(e, file, 1.0);
        return Path.GetFileName(file);
    }

    private static void Check(FrameworkElement root, string tag, string theme, List<string> problems, bool popup = false, Brush? background = null)
    {
        TextAudit.Inspect(root, tag, problems, background: background, highContrast: theme == ThemeManager.HighContrast);
        foreach (var tb in RenderTests.Descendants<TextBlock>(root).Where(t => RenderTests.IsShown(t)))
        {
            var text = tb.Text;
            if (string.IsNullOrEmpty(text) && tb.Inlines.Count > 0)
            {
                text = string.Concat(tb.Inlines.OfType<Run>().Select(r => r.Text));
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            if (FrameworkText().IsMatch(text))
            {
                problems.Add($"{tag}: framework text on screen: «{Short(text)}»");
            }

            if (KeyShape().IsMatch(text) && (Loc.Has("it", text) || Loc.Has("en", text)))
            {
                problems.Add($"{tag}: untranslated key on screen: «{text}»");
            }

            if (theme == ThemeManager.HighContrast || IsDimmed(tb) || IsIcon(tb))
            {
                continue; // Windows high contrast colours are the user's; disabled text must say why (checked elsewhere).
            }

            if (tb.Foreground is SolidColorBrush fg && Behind(tb, background, fg.Color) is { } bg)
            {
                var ratio = Contrast(Blend(fg.Color, bg), bg);
                var large = tb.FontSize >= 18.66 || (tb.FontSize >= 14 && tb.FontWeight.ToOpenTypeWeight() >= 700);
                var need = large ? 3.0 : 4.5;
                if (ratio < need)
                {
                    problems.Add($"{tag}: low contrast {ratio:0.00}:1 (< {need}) «{Short(text)}» fg #{fg.Color.R:X2}{fg.Color.G:X2}{fg.Color.B:X2} on #{bg.R:X2}{bg.G:X2}{bg.B:X2}");
                }
            }
        }

        // Controls that need a name for screen readers and for sighted users.
        foreach (var c in RenderTests.Descendants<ButtonBase>(root).Where(b => RenderTests.IsShown(b) && b.TemplatedParent is null))
        {
            var label = AutomationProperties.GetName(c);
            if (string.IsNullOrWhiteSpace(label) && c.Content is null or "")
            {
                problems.Add($"{tag}: {c.GetType().Name} without a label");
            }

            if (c.Content is string s && FrameworkText().IsMatch(s))
            {
                problems.Add($"{tag}: framework text in a control: «{Short(s)}»");
            }
        }
    }

    internal static bool IsIcon(TextBlock tb) => tb.FontFamily.Source.Contains("Icons", StringComparison.OrdinalIgnoreCase) || tb.FontFamily.Source.Contains("MDL2", StringComparison.Ordinal);

    internal static bool IsDimmed(DependencyObject d)
    {
        for (var p = d; p is not null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is UIElement { IsEnabled: false } or UIElement { Opacity: < 1 })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The opaque colour really behind the text: the first ancestor with a solid background, else the window colour. On a
    /// gradient (main button) every stop is checked and the one with the LOWEST contrast against the text is returned.
    /// </summary>
    internal static Color? Behind(DependencyObject d, Brush? fallback, Color? text = null)
    {
        for (var p = VisualTreeHelper.GetParent(d); p is not null; p = VisualTreeHelper.GetParent(p))
        {
            var b = p switch
            {
                Border x => x.Background,
                Panel x => x.Background,
                Control x => x.Background,
                _ => null,
            };
            if (b is SolidColorBrush { Color.A: > 0 } s && b.Opacity > 0)
            {
                return s.Color;
            }

            // Only what really paints (a Border or Panel): a Control's own Background may be a system gradient its template ignores.
            if (p is Border or Panel && b is GradientBrush { GradientStops.Count: > 0 } g && b.Opacity > 0 && g.GradientStops.All(x => x.Color.A == 255))
            {
                return text is { } t ? g.GradientStops.Select(x => x.Color).MinBy(c => Contrast(t, c)) : g.GradientStops[0].Color;
            }
        }

        return (fallback ?? Application.Current.FindResource("Brush.Window") as Brush) is SolidColorBrush w ? w.Color : null;
    }

    internal static Color Blend(Color fg, Color bg)
    {
        var a = fg.A / 255.0;
        return Color.FromRgb((byte)((fg.R * a) + (bg.R * (1 - a))), (byte)((fg.G * a) + (bg.G * (1 - a))), (byte)((fg.B * a) + (bg.B * (1 - a))));
    }

    internal static double Contrast(Color a, Color b)
    {
        static double L(Color c)
        {
            static double Ch(byte v)
            {
                var x = v / 255.0;
                return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
            }

            return (0.2126 * Ch(c.R)) + (0.7152 * Ch(c.G)) + (0.0722 * Ch(c.B));
        }

        var (hi, lo) = (Math.Max(L(a), L(b)), Math.Min(L(a), L(b)));
        return (hi + 0.05) / (lo + 0.05);
    }

    private static string Short(string s) => s.Length > 60 ? s[..60] + "…" : s;
}
