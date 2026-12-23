using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VoltMachyne.Titan.App.Infrastructure;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Presentation.Demo;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;
using VoltMachyne.Titan.Presentation.ViewModels;

namespace VoltMachyne.Titan.App.UiTests;

/// <summary>
/// Renders every page with labelled demo data in every theme, both languages and several
/// logical sizes (physical resolution ÷ DPI scale). Fails on cut text, unnamed controls or missing translations.
/// </summary>
public sealed class RenderTests
{
    public static readonly TheoryData<string, string, int, int, double> Matrix = new()
    {
        { ThemeManager.Dark, "it", 1366, 768, 1.0 },
        { ThemeManager.Dark, "it", 1366, 768, 1.25 },
        { ThemeManager.Dark, "it", 1366, 768, 1.5 },
        { ThemeManager.Dark, "it", 1920, 1080, 1.25 },
        { ThemeManager.Dark, "it", 1920, 1080, 1.5 },
        { ThemeManager.Dark, "it", 2560, 1440, 2.0 },
        { ThemeManager.Dark, "it", 1920, 1080, 1.0 },
        { ThemeManager.Light, "en", 1366, 768, 1.0 },
        { ThemeManager.Light, "en", 1366, 768, 1.5 },
        { ThemeManager.Light, "it", 1920, 1080, 1.0 },
        { ThemeManager.HighContrast, "it", 1366, 768, 1.0 },
        { ThemeManager.Dark, "en", 1366, 768, 1.25 },
        // Adaptive layout: smallest supported window, the compact-sidebar boundary, 175%, 4K and ultrawide.
        { ThemeManager.Dark, "it", 960, 648, 1.0 },
        { ThemeManager.Light, "en", 960, 648, 1.0 },
        { ThemeManager.Dark, "it", 1199, 768, 1.0 },
        { ThemeManager.Dark, "it", 1920, 1080, 1.75 },
        { ThemeManager.Light, "en", 2560, 1440, 1.75 },
        { ThemeManager.Dark, "en", 3840, 2160, 1.5 },
        { ThemeManager.Dark, "it", 3840, 2160, 2.0 },
        { ThemeManager.Dark, "it", 3840, 2160, 1.0 },
        { ThemeManager.Dark, "en", 3440, 1440, 1.0 },
    };

    [Theory]
    [InlineData(1366, 768, 1.0)]
    [InlineData(1366, 768, 1.25)]
    [InlineData(1366, 768, 1.5)]
    [InlineData(1024, 768, 1.0)]
    [InlineData(1920, 1080, 1.0)]
    public void The_window_always_fits_the_visible_screen_so_every_page_bottom_can_be_reached(int physicalWidth, int physicalHeight, double scale)
    {
        // Work area as Windows reports it in logical units: physical size minus a 48 px taskbar.
        var wa = new Rect(0, 0, Math.Floor(physicalWidth / scale), Math.Floor((physicalHeight - 48) / scale));
        var (r, minW, minH) = MainWindow.Fit(wa, 1366, 768);
        Assert.True(r.Width <= wa.Width && r.Height <= wa.Height, $"{r} in {wa}");
        Assert.True(minW <= wa.Width && minH <= wa.Height, $"min {minW}x{minH} in {wa}");
        Assert.True(r.Left >= wa.Left && r.Top >= wa.Top && r.Right <= wa.Right && r.Bottom <= wa.Bottom, $"{r} in {wa}");
        if (wa.Width >= MainWindow.DesignMinWidth && wa.Height >= MainWindow.DesignMinHeight)
        {
            Assert.Equal((MainWindow.DesignMinWidth, MainWindow.DesignMinHeight), (minW, minH)); // the design minimum where it fits
        }
    }

    [Fact]
    public void On_two_screens_the_window_fits_the_screen_it_is_on_not_the_main_one()
    {
        var main = new Rect(0, 0, 2560, 1400);          // big main screen at 100 %
        var laptop = new Rect(2560, 0, 1366, 720);      // 1366×768 laptop at 150 % (taskbar off): ~910×480 in text units
        var onLaptop = new Rect(2700, 50, 1366 * 1.5, 768 * 1.5);
        var (px, minW, minH) = MainWindow.FitOnScreen(onLaptop, laptop, 1.5);
        Assert.True(px.Left >= laptop.Left && px.Top >= laptop.Top && px.Right <= laptop.Right + 1 && px.Bottom <= laptop.Bottom + 1, $"{px} in {laptop}");
        Assert.True(minW * 1.5 <= laptop.Width + 1 && minH * 1.5 <= laptop.Height + 1, $"min {minW}x{minH}");

        // Back on the big screen: the design minimum again, and a window already fully on it is not moved.
        var onMain = new Rect(100, 100, 1366, 768);
        var (px2, minW2, minH2) = MainWindow.FitOnScreen(onMain, main, 1.0);
        Assert.Equal(onMain, px2);
        Assert.Equal((MainWindow.DesignMinWidth, MainWindow.DesignMinHeight), (minW2, minH2));

        // Snapped or flush to an edge: not moved at all (the visible frame is checked, not the invisible borders).
        var flush = new Rect(main.Right - 1280, main.Bottom - 700, 1280, 700);
        Assert.Equal(flush, MainWindow.FitOnScreen(flush, main, 1.0).Pixels);
        var leftHalf = new Rect(0, 0, 1280, 1400);
        Assert.Equal(leftHalf, MainWindow.FitOnScreen(leftHalf, main, 1.0).Pixels);

        // A window left where a screen used to be (Windows gives the nearest screen) is moved onto it.
        var (px3, _, _) = MainWindow.FitOnScreen(new Rect(5000, 100, 800, 600), laptop, 1.5);
        Assert.True(px3.Left >= laptop.Left && px3.Right <= laptop.Right + 1, $"{px3}");
    }

    [Theory]
    [InlineData(960.0, true)]
    [InlineData(1199.0, true)]
    [InlineData(1200.0, false)]
    [InlineData(2560.0, false)]
    public void Sidebar_collapses_to_icons_below_1200_and_keeps_names_for_screen_readers(double width, bool compact)
    {
        UiThread.Run(async () =>
        {
            Loc.Instance.Language = "it";
            var (host, root, _) = Build(AppMode.Simple);
            try
            {
                root.Width = width;
                root.Height = 700;
                host.Window.UpdatePanel(width);
                await UiThread.Settle();
                root.UpdateLayout();
                Assert.Equal(compact, host.Window.IsNavCompact);
                var nav = Descendants<ListBox>(root).First(l => AutomationProperties.GetName(l) == "Menu");
                var items = Descendants<ListBoxItem>(nav).ToList();
                Assert.NotEmpty(items);
                Assert.All(items, i => Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(i))));
                var labelsShown = Descendants<TextBlock>(nav).Count(t => IsShown(t) && t.Text == Loc.T("nav.overview"));
                Assert.Equal(compact ? 0 : 1, labelsShown);
                Assert.True(nav.ActualWidth < (compact ? 90 : 400), nav.ActualWidth.ToString(CultureInfo.InvariantCulture));
            }
            finally
            {
                host.Close();
            }
        });
    }

    /// <summary>A per-monitor DPI change (window moved to another screen) re-lays out every page without cut text.</summary>
    [Theory]
    [InlineData(1.0, 1.75)]
    [InlineData(1.5, 1.0)]
    [InlineData(1.25, 2.0)]
    public void Dpi_change_between_monitors_keeps_every_page_readable(double from, double to)
    {
        var problems = new List<string>();
        UiThread.Run(async () =>
        {
            Loc.Instance.Language = "it";
            ThemeManager.Apply(Application.Current.Resources, ThemeManager.Dark);
            var (host, root, shell) = Build(AppMode.Simple);
            try
            {
                VisualTreeHelper.SetRootDpi(host.Host, new DpiScale(from, from));
                var w = Math.Floor(1920 / to);
                root.Width = w;
                root.Height = Math.Floor((1080 - 48) / to);
                host.Window.UpdatePanel(w);
                VisualTreeHelper.SetRootDpi(host.Host, new DpiScale(to, to));
                await UiThread.Settle();
                foreach (var key in shell.Pages.Keys)
                {
                    shell.NavigateTo(key);
                    await UiThread.Settle();
                    root.UpdateLayout();
                    Assert.Equal(to, VisualTreeHelper.GetDpi(root).DpiScaleX, 3);
                    Inspect(root, $"dpi {from * 100:0}%->{to * 100:0}%/{key}", problems, w);
                }

                Save(root, Path.Combine(Artifacts, "screenshots", $"dpi_{from * 100:0}_to_{to * 100:0}_overview.png"), to);
            }
            finally
            {
                host.Close();
            }
        });
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Take(80)));
    }

    internal static string Artifacts => Environment.GetEnvironmentVariable("TITAN_ARTIFACTS") is { Length: > 0 } a ? a : Path.Combine(Path.GetTempPath(), "titan-artifacts");

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Every_page_renders_without_cut_text_or_unnamed_controls(string theme, string lang, int physicalWidth, int physicalHeight, double scale)
    {
        var problems = new List<string>();
        UiThread.Run(async () =>
        {
            Loc.MissingKeys.Clear();
            Loc.Instance.Language = lang;
            ThemeManager.Apply(Application.Current.Resources, theme);
            var (host, root, shell) = Build(AppMode.Simple);
            // Usable area: physical size minus a 48 px taskbar, converted to logical units.
            var w = Math.Floor(physicalWidth / scale);
            var h = Math.Floor((physicalHeight - 48) / scale);
            root.Width = w;
            root.Height = h;
            host.Window.UpdatePanel(w);
            try
            {
                foreach (var key in shell.Pages.Keys)
                {
                    shell.NavigateTo(key);
                    await shell.Pages[key].ActivateAsync();
                    await UiThread.Settle();
                    root.UpdateLayout();
                    var tag = $"{theme}-{lang}-{physicalWidth}x{physicalHeight}@{scale * 100:0}%/{key}";
                    Inspect(root, tag, problems, w);
                    if (ShouldScreenshot(theme, lang, physicalWidth, scale, key))
                    {
                        Save(root, Path.Combine(Artifacts, "screenshots", $"{theme}_{lang}_{physicalWidth}x{physicalHeight}_{scale * 100:0}_{key}.png"), scale);
                    }
                }

                problems.AddRange(Loc.MissingKeys.Keys.Select(k => "missing-text: " + k));
            }
            finally
            {
                host.Close();
            }
        });
        Directory.CreateDirectory(Path.Combine(Artifacts, "ui"));
        File.WriteAllText(Path.Combine(Artifacts, "ui", $"render-{theme}-{lang}-{physicalWidth}x{physicalHeight}-{scale * 100:0}.json"), JsonSerializer.Serialize(problems, new JsonSerializerOptions { WriteIndented = true }));
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Take(80)));
    }

    [Fact]
    public void Language_switch_updates_texts_live()
    {
        UiThread.Run(async () =>
        {
            Loc.Instance.Language = "it";
            var (host, root, _) = Build(AppMode.Simple);
            try
            {
                await UiThread.Settle();
                Assert.Contains("Panoramica", AllTexts(root));
                Loc.Instance.Language = "en";
                await UiThread.Settle();
                root.UpdateLayout();
                var texts = AllTexts(root);
                Assert.Contains("Overview", texts);
                Assert.DoesNotContain("Panoramica", texts);
            }
            finally
            {
                Loc.Instance.Language = "it";
                host.Close();
            }
        });
    }

    [Fact]
    public void Themes_use_the_volt_palette()
    {
        UiThread.Run(() =>
        {
            ThemeManager.Apply(Application.Current.Resources, ThemeManager.Dark);
            Assert.Equal(Color.FromRgb(0x0E, 0x0F, 0x11), ((SolidColorBrush)Application.Current.FindResource("Brush.Window")).Color);
            Assert.Equal(Color.FromRgb(0x1C, 0x1E, 0x21), ((SolidColorBrush)Application.Current.FindResource("Brush.Panel")).Color);
            Assert.Equal(Color.FromRgb(0xFF, 0x7A, 0x1A), ((SolidColorBrush)Application.Current.FindResource("Brush.Accent")).Color);
            foreach (var k in ThemeManager.TokenKeys)
            {
                Assert.IsAssignableFrom<SolidColorBrush>(Application.Current.FindResource(k));
            }

            ThemeManager.Apply(Application.Current.Resources, ThemeManager.Light);
            Assert.Equal(Color.FromRgb(0xF5, 0xF6, 0xF8), ((SolidColorBrush)Application.Current.FindResource("Brush.Window")).Color);
            foreach (var k in ThemeManager.TokenKeys)
            {
                Assert.IsAssignableFrom<SolidColorBrush>(Application.Current.FindResource(k));
            }
            ThemeManager.Apply(Application.Current.Resources, ThemeManager.HighContrast);
            Assert.Equal(SystemColors.WindowColor, ((SolidColorBrush)Application.Current.FindResource("Brush.Window")).Color);
            ThemeManager.Apply(Application.Current.Resources, ThemeManager.Dark);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void No_realtime_claim_no_unavailable_antivirus_and_no_technical_jargon_on_main_views()
    {
        UiThread.Run(async () =>
        {
            Loc.Instance.Language = "it";
            var (host, root, shell) = Build(AppMode.Advanced);
            try
            {
                foreach (var key in shell.Pages.Keys)
                {
                    shell.NavigateTo(key);
                    await shell.Pages[key].ActivateAsync();
                    await UiThread.Settle();
                    root.UpdateLayout();
                    var texts = Descendants<TextBlock>(root).Where(t => IsShown(t) && !IsInsideCollapsedDetails(t)).Select(t => t.Text).Where(t => !string.IsNullOrEmpty(t)).ToList();
                    Assert.DoesNotContain(texts, t => t.Contains("tempo reale", StringComparison.OrdinalIgnoreCase));

                    // Experimental and unavailable features are not shown at all; jargon only inside «Dettagli».
                    foreach (var word in Jargon)
                    {
                        var hit = texts.FirstOrDefault(t => t.Contains(word, StringComparison.OrdinalIgnoreCase));
                        Assert.True(hit is null, $"{key}: «{word}» on the main view: «{hit}»");
                    }
                }
            }
            finally
            {
                host.Close();
            }
        });
    }

    /// <summary>Technical words a beginner should not meet outside «Dettagli» (docs/USABILITY.md).</summary>
    internal static readonly string[] Jargon = ["SHA-256", "WinGet", "ClamAV", "VOLT Guard", "Safeguard", "Sentinel", "Regole versione", "Dump", "Smart Cleaner"];

    private static bool IsInsideCollapsedDetails(DependencyObject d)
    {
        for (var p = VisualTreeHelper.GetParent(d); p is not null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is Expander)
            {
                return true; // a «Dettagli» section: technical words are fine there
            }
        }

        return false;
    }

    internal static (TestHost Host, FrameworkElement Root, ShellViewModel Shell) Build(AppMode mode, ScriptedDialogService? dialogs = null)
    {
        var services = DemoServices.Create(dialogs ?? new ScriptedDialogService(), null, mode);
        var shell = new ShellViewModel(services);
        for (var i = 0; i < 5; i++)
        {
            shell.Tick();
        }

        var host = new TestHost(shell);
        return (host, host.Root, shell);
    }

    private static bool ShouldScreenshot(string theme, string lang, int width, double scale, string page) =>
        (width == 1366 && scale == 1.0) || ((page is "overview" or "cleaning") && width == 1366) || width == 960 || (page is "overview" or "plugins" && width >= 3440);

    internal static void Inspect(FrameworkElement root, string tag, List<string> problems, double width)
    {
        foreach (var tb in Descendants<TextBlock>(root).Where(IsShown))
        {
            if (IsCut(tb))
            {
                problems.Add($"{tag}: cut text \"{Short(tb.Text)}\" ({tb.ActualWidth:0}x{tb.ActualHeight:0})");
            }
            else if (CutByCell(tb) is { } cellRight)
            {
                // A table cell clips what does not fit: the text itself is whole, but the user sees «Protetto (prede…».
                problems.Add($"{tag}: text cut by its table cell \"{Short(tb.Text)}\" (text ends at {cellRight.Text:0}, cell at {cellRight.Cell:0})");
            }
            else if (BrokenWord(tb) is { } word)
            {
                problems.Add($"{tag}: word split across lines \"{Short(word)}\" in \"{Short(tb.Text)}\" (width {tb.ActualWidth:0})");
            }
            else if (!InsideHorizontalScroller(tb) && tb.ActualWidth > 0)
            {
                var r = tb.TransformToAncestor(root).TransformBounds(new Rect(tb.RenderSize));
                if (r.Right > width + 1.5)
                {
                    problems.Add($"{tag}: text outside the window \"{Short(tb.Text)}\" (right edge {r.Right:0} > {width:0})");
                }
            }
        }

        // Overlaps: children of the same StackPanel / WrapPanel must never cover each other.
        foreach (var panel in Descendants<Panel>(root).Where(p => p is StackPanel or WrapPanel && IsShown(p) && !InsideHorizontalScroller(p)))
        {
            var boxes = panel.Children.OfType<FrameworkElement>().Where(e => IsShown(e) && e.ActualWidth > 1 && e.ActualHeight > 1)
                .Select(e => (e, r: e.TransformToAncestor(root).TransformBounds(new Rect(e.RenderSize)))).ToList();
            for (var i = 0; i < boxes.Count; i++)
            {
                for (var j = i + 1; j < boxes.Count; j++)
                {
                    var o = Rect.Intersect(boxes[i].r, boxes[j].r);
                    if (!o.IsEmpty && o.Width > 1.5 && o.Height > 1.5)
                    {
                        problems.Add($"{tag}: overlapping {boxes[i].e.GetType().Name} and {boxes[j].e.GetType().Name} ({o.Width:0}x{o.Height:0}) in {panel.GetType().Name}");
                    }
                }
            }
        }

        foreach (var c in Descendants<Control>(root).Where(IsShown))
        {
            if (c is ButtonBase or ComboBox or TextBox or ListBox or DataGrid)
            {
                var peer = UIElementAutomationPeer.CreatePeerForElement(c);
                var name = AutomationProperties.GetName(c);
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = peer?.GetName() ?? string.Empty;
                }

                if (string.IsNullOrWhiteSpace(name) && c is not TextBox { IsReadOnly: true } && c is not ScrollBar && !IsTemplatePart(c))
                {
                    problems.Add($"{tag}: control without accessible name ({c.GetType().Name})");
                }

                if (c is ButtonBase && !c.IsTabStop && !IsTemplatePart(c))
                {
                    problems.Add($"{tag}: button not reachable with the keyboard ({name})");
                }
            }
        }
    }

    private static bool IsTemplatePart(Control c) => c.TemplatedParent is not null and not ContentPresenter;

    private static (double Text, double Cell)? CutByCell(TextBlock tb)
    {
        if (string.IsNullOrEmpty(tb.Text) || tb.ActualWidth <= 0)
        {
            return null;
        }

        DependencyObject? p = VisualTreeHelper.GetParent(tb);
        while (p is not null and not System.Windows.Controls.Primitives.DataGridColumnHeader and not DataGridCell)
        {
            p = VisualTreeHelper.GetParent(p);
        }

        if (p is not FrameworkElement cell || cell.ActualWidth <= 0)
        {
            return null;
        }

        var t = tb.TransformToAncestor(cell).TransformBounds(new Rect(tb.RenderSize));
        return t.Right > cell.ActualWidth + 1.5 ? (t.Right, cell.ActualWidth) : null;
    }

    private static bool IsCut(TextBlock tb)
    {
        if (string.IsNullOrEmpty(tb.Text) || tb.ActualWidth <= 0)
        {
            return false;
        }

        var ft = new FormattedText(tb.Text, CultureInfo.CurrentUICulture, tb.FlowDirection, new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch), tb.FontSize, Brushes.Black, null, TextOptions.GetTextFormattingMode(tb), VisualTreeHelper.GetDpi(tb).PixelsPerDip);
        // Measured as WPF draws it (Display or Ideal mode), and with the line height the TextBlock uses.
        if (!double.IsNaN(tb.LineHeight) && tb.LineHeight > 0)
        {
            ft.LineHeight = tb.LineHeight;
        }

        var innerWidth = tb.ActualWidth - tb.Padding.Left - tb.Padding.Right;
        if (tb.TextWrapping == TextWrapping.NoWrap)
        {
            return ft.WidthIncludingTrailingWhitespace > innerWidth + 2.0;
        }

        // WPF rounds the box to whole device pixels (layout rounding) after measuring the text with sub-pixel widths:
        // the same small tolerance as for single lines, so a line that WPF itself fitted is not re-wrapped by the check.
        ft.MaxTextWidth = Math.Max(1, innerWidth + 1.5);
        ft.Trimming = TextTrimming.None;
        return ft.Height > tb.ActualHeight - tb.Padding.Top - tb.Padding.Bottom + 2.0;
    }

    // A wrapping TextBlock narrower than one of its words breaks that word in the middle
    // ("tempora-nei"): readable for nobody. Paths, hashes and URLs are allowed to break.
    private static string? BrokenWord(TextBlock tb)
    {
        if (tb.TextWrapping == TextWrapping.NoWrap || string.IsNullOrEmpty(tb.Text) || tb.ActualWidth <= 0)
        {
            return null;
        }

        var innerWidth = tb.ActualWidth - tb.Padding.Left - tb.Padding.Right;
        var typeface = new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch);
        var dip = VisualTreeHelper.GetDpi(tb).PixelsPerDip;
        foreach (var raw in tb.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var word = raw.Trim('.', ',', ';', ':', '(', ')', '«', '»', '"', '!', '?');
            if (word.Length == 0 || word.Length > 24 || word.IndexOfAny(['\\', '/', '_', '@']) >= 0)
            {
                continue;
            }

            var ft = new FormattedText(word, CultureInfo.CurrentUICulture, tb.FlowDirection, typeface, tb.FontSize, Brushes.Black, null, TextOptions.GetTextFormattingMode(tb), dip);
            if (ft.Width > innerWidth + 1.0)
            {
                return word;
            }
        }

        return null;
    }

    private static bool InsideHorizontalScroller(DependencyObject d)
    {
        for (var p = VisualTreeHelper.GetParent(d); p is not null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is DataGrid || (p is ScrollViewer sv && sv.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled && sv.Name != "PageScroll"))
            {
                return true;
            }

            if (p is Popup)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsShown(UIElement e)
    {
        for (DependencyObject? p = e; p is not null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is UIElement u && u.Visibility != Visibility.Visible)
            {
                return false;
            }
        }

        return true;
    }

    internal static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (d is T t)
            {
                yield return t;
            }

            var n = VisualTreeHelper.GetChildrenCount(d);
            for (var i = 0; i < n; i++)
            {
                stack.Push(VisualTreeHelper.GetChild(d, i));
            }
        }
    }

    private static List<string> AllTexts(DependencyObject root) => Descendants<TextBlock>(root).Select(t => t.Text).Where(t => !string.IsNullOrEmpty(t)).ToList();

    private static string Short(string s) => s.Length > 60 ? s[..60] + "…" : s;

    internal static void Save(FrameworkElement root, string file, double scale)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * scale), (int)Math.Ceiling(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle((Brush)Application.Current.FindResource("Brush.Window"), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }

        bmp.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(file);
        enc.Save(fs);
    }
}

/// <summary>Hosts the real main-window layout on a canvas so it can be laid out at any logical size.</summary>
internal sealed class TestHost
{
    public TestHost(ShellViewModel shell)
    {
        VoltMachyne.Titan.App.Infrastructure.MotionManager.WindowsAnimationsOverride = false; // screenshots and contrast checks see the final frame
        Window = new MainWindow { DataContext = shell };
        Root = Window.DetachRoot();
        Root.DataContext = shell;
        var canvas = new Canvas();
        canvas.Children.Add(Root);
        Host = new Window
        {
            DataContext = shell,
            Content = canvas,
            Width = 300,
            Height = 200,
            Left = 0,
            Top = 0,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
        };
        Host.SetResourceReference(Control.BackgroundProperty, "Brush.Window");
        Host.Show();
    }

    public MainWindow Window { get; }

    public Window Host { get; }

    public FrameworkElement Root { get; }

    public void Close()
    {
        Host.Close();
        Window.Close();
    }
}
