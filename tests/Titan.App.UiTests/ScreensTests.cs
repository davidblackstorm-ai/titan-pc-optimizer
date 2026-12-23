using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VoltMachyne.Titan.App.Infrastructure;
using VoltMachyne.Titan.App.Services;
using VoltMachyne.Titan.App.Views;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Presentation.Demo;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;
using VoltMachyne.Titan.Presentation.ViewModels;

namespace VoltMachyne.Titan.App.UiTests;

/// <summary>
/// The review set for docs/screens (only when TITAN_SCREENS names a folder, i.e. the «screens» workflow): Home, analysis,
/// results, disk space, VST, Settings with an open list, a row menu open, the confirmation dialog and the tray, dark and light.
/// Open lists and menus are drawn where Windows would show them, over the page.
/// </summary>
public sealed class ScreensTests
{
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Review_screenshots(string theme)
    {
        var dir = Environment.GetEnvironmentVariable("TITAN_SCREENS");
        if (string.IsNullOrEmpty(dir))
        {
            return; // normal CI: nothing to do (the visual QA test covers the checks)
        }

        Directory.CreateDirectory(dir);
        UiThread.Run(async () =>
        {
            Loc.Instance.Language = "it";
            ThemeManager.Apply(Application.Current.Resources, theme == "dark" ? ThemeManager.Dark : ThemeManager.Light);
            var dialogs = new ScriptedDialogService(); // declines: no change happens until the «Cronologia» shot
            var (host, root, shell) = RenderTests.Build(AppMode.Simple, dialogs);
            root.Width = 1366;
            root.Height = 720;
            host.Window.UpdatePanel(1366);
            try
            {
                async Task Page(string key, string name, Func<Task>? prepare = null)
                {
                    shell.NavigateTo(key);
                    await shell.Pages[key].ActivateAsync();
                    await Idle(shell.Pages[key]); // a page may start its own reading when opened
                    if (prepare is not null)
                    {
                        await prepare();
                    }

                    await Idle(shell.Pages[key]); // the photo shows the result, never a half-done job
                    await UiThread.Settle();
                    root.UpdateLayout();
                    Write(root, null, Path.Combine(dir, $"{name}_{theme}.png"));
                }

                static async Task Idle(PageViewModel page)
                {
                    for (var i = 0; i < 600 && page.IsBusy; i++)
                    {
                        await Task.Delay(50);
                    }
                }

                var cleaner = shell.Cleaner;
                var files = (FilesViewModel)shell.Pages["files"];
                await Page("overview", "01-home");
                await Page("cleaning", "02-analisi", () => cleaner.ScanAsync());
                await Page("cleaning", "03-risultati", () =>
                {
                    foreach (var r in cleaner.Rows.Where(r => r.IsSelectable))
                    {
                        r.IsSelected = true;
                    }

                    cleaner.Review();
                    return Task.CompletedTask;
                });
                await Page("files", "04-spazio-disco", () => files.AnalyzeAsync());
                await Page("plugins", "05-gestione-vst", () => ((PluginsViewModel)shell.Pages["plugins"]).AnalyzeCommand.ExecuteAsync(null));
                await Page("performance", "10-prestazioni");

                // «Cronologia» after two real (demo) changes: one file to the quarantine, one startup entry switched off.
                dialogs.Answer = true;
                await files.QuarantineItemCommand.ExecuteAsync(files.Largest.First(f => files.ItemCapabilitiesFor(f).CanQuarantine));
                var perf = (PerformanceViewModel)shell.Pages["performance"];
                await perf.ToggleCommand.ExecuteAsync(perf.Startup.First(r => r.Item.Enabled));
                dialogs.Answer = false;
                await Page("history", "11-cronologia");

                // Settings with the «Tema» list open.
                shell.NavigateTo("settings");
                await UiThread.Settle();
                root.UpdateLayout();
                var combo = RenderTests.Descendants<ComboBox>(root).First(c => RenderTests.IsShown(c) && System.Windows.Automation.AutomationProperties.GetName(c) == Loc.T("settings.theme"));
                combo.BringIntoView();
                await UiThread.Settle();
                combo.IsDropDownOpen = true;
                await UiThread.Settle();
                var popup = (Popup)combo.Template.FindName("PART_Popup", combo);
                Write(root, ((FrameworkElement)popup.Child, combo.TranslatePoint(new Point(0, combo.ActualHeight + 2), root)), Path.Combine(dir, $"06-impostazioni-menu_{theme}.png"));
                combo.IsDropDownOpen = false;

                // Row menu («⋯») on the largest files.
                shell.NavigateTo("files");
                await UiThread.Settle();
                root.UpdateLayout();
                var more = RenderTests.Descendants<Button>(root).First(b => RenderTests.IsShown(b) && b.ContextMenu is not null);
                more.BringIntoView();
                await UiThread.Settle();
                more.ContextMenu!.PlacementTarget = more;
                more.ContextMenu.IsOpen = true;
                await UiThread.Settle();
                Write(root, (more.ContextMenu, more.TranslatePoint(new Point(0, more.ActualHeight), root)), Path.Combine(dir, $"07-menu-riga_{theme}.png"));
                more.ContextMenu.IsOpen = false;

                // Confirmation dialog.
                var w = new ConfirmWindow(Loc.T("items.confirm-quarantine"),
                    Loc.F("items.confirm-quarantine-text", 3, "1,4 GB") + "\n\n• C:\\Users\\Demo\\Videos\\vacanza.mp4\n• C:\\Users\\Demo\\Downloads\\archivio.zip\n• C:\\Users\\Demo\\Downloads\\iso-vecchia.zip\n\n" + Loc.T("op.reversible"),
                    RiskLevel.Medium, Loc.T("op.confirm-button")) { ShowActivated = false, Left = -4000 };
                w.Show();
                await UiThread.Settle();
                Write((FrameworkElement)w.Content, null, Path.Combine(dir, $"08-conferma_{theme}.png"), w.Background, margin: 20);
                w.Close();

                // Every page of the Advanced mode, as it opens, plus the row menus of the startup and VST lists.
                var (host2, root2, shell2) = RenderTests.Build(AppMode.Advanced, new ScriptedDialogService());
                root2.Width = 1366;
                root2.Height = 720;
                host2.Window.UpdatePanel(1366);
                try
                {
                    var n = 20;
                    foreach (var key in shell2.Pages.Keys.ToList())
                    {
                        shell2.NavigateTo(key);
                        await shell2.Pages[key].ActivateAsync();
                        if (shell2.Pages[key] is PluginsViewModel vst)
                        {
                            await vst.AnalyzeCommand.ExecuteAsync(null);
                        }

                        for (var wait = 0; wait < 100 && shell2.Pages[key].IsBusy; wait++)
                        {
                            await Task.Delay(50); // the page's own reading finishes before the picture
                        }

                        await UiThread.Settle();
                        root2.UpdateLayout();
                        Write(root2, null, Path.Combine(dir, $"{n++}-pagina-{key}_{theme}.png"));
                        var menuButton = key is "performance" or "plugins"
                            ? RenderTests.Descendants<Button>(root2).FirstOrDefault(b => RenderTests.IsShown(b) && b.ContextMenu is not null)
                            : null;
                        if (menuButton is not null)
                        {
                            menuButton.BringIntoView();
                            await UiThread.Settle();
                            root2.UpdateLayout();
                            menuButton.ContextMenu!.PlacementTarget = menuButton;
                            menuButton.ContextMenu.IsOpen = true;
                            await UiThread.Settle();
                            Write(root2, (menuButton.ContextMenu, menuButton.TranslatePoint(new Point(0, menuButton.ActualHeight), root2)), Path.Combine(dir, $"{n++}-menu-{key}_{theme}.png"));
                            menuButton.ContextMenu.IsOpen = false;
                        }
                    }
                }
                finally
                {
                    host2.Close();
                }

                // Readability at other sizes and scales (release gate): 1280×720 at 100 %, a 1366×768 screen at 125 %
                // (1093×614 logical) and a 1920×1080 screen at 150 % (1280×720 logical); Italian and English.
                var problems = new List<string>();
                TextAudit.Stats? stats = null;
                foreach (var (lw, lh, scale, label) in new[] { (1366, 720, 1.0, "100"), (1280, 720, 1.0, "1280x720"), (1093, 614, 1.25, "125"), (1280, 720, 1.5, "150") })
                {
                    root.Width = lw;
                    root.Height = lh;
                    host.Window.UpdatePanel(lw);
                    foreach (var lang in new[] { "it", "en" })
                    {
                        Loc.Instance.Language = lang;
                        foreach (var key in new[] { "overview", "cleaning", "files", "performance", "plugins", "settings" })
                        {
                            shell.NavigateTo(key);
                            await UiThread.Settle();
                            root.UpdateLayout();
                            stats = TextAudit.Inspect(root, $"{theme}-{lang}-{label}/{key}", problems, stats);
                            if (lang == "it" && label != "100" && key is "overview" or "cleaning")
                            {
                                RenderTests.Save(root, Path.Combine(dir, $"{(key == "overview" ? "01-home" : "03-risultati")}_{theme}_{label}.png"), scale);
                            }
                        }
                    }
                }

                Loc.Instance.Language = "it";
                File.WriteAllText(Path.Combine(dir, $"readability_{theme}.json"), System.Text.Json.JsonSerializer.Serialize(new
                {
                    theme,
                    texts = stats?.Texts,
                    smallestFontPx = stats?.SmallestSize,
                    smallestText = stats?.SmallestText,
                    lowestContrast = stats is null ? 0 : Math.Round(stats.LowestContrast, 2),
                    lowestContrastText = stats?.LowestText,
                    defects = problems.Distinct().ToList(),
                }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            }
            finally
            {
                host.Close();
            }

            // Notification-area panel (always the dark VOLT look).
            var s = DemoServices.Create(new ScriptedDialogService(), new InMemorySettingsStore(new AppSettings { Language = "it" }));
            var tshell = new ShellViewModel(s);
            for (var i = 0; i < 5; i++)
            {
                tshell.Tick();
            }

            var vm = new TrayViewModel(s, tshell);
            await vm.RefreshAsync();
            var panel = new TrayPanel { DataContext = vm };
            TrayController.ApplyFlyoutTheme(panel);
            var th = new Window { Content = new Canvas { Children = { panel } }, Width = 400, Height = 450, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = -4000 };
            th.Show();
            await UiThread.Settle();
            panel.UpdateLayout();
            Write(panel, null, Path.Combine(dir, $"09-notifiche_{theme}.png"), (Brush)panel.FindResource("Brush.Window"));
            th.Close();
        });
    }

    private static void Write(FrameworkElement root, (FrameworkElement Overlay, Point At)? overlay, string file, Brush? background = null, double margin = 0)
    {
        var w = root.ActualWidth + (2 * margin);
        var h = root.ActualHeight + (2 * margin);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(background ?? (Brush)Application.Current.FindResource("Brush.Window"), null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(margin, margin, root.ActualWidth, root.ActualHeight));
            if (overlay is { } o && o.Overlay.ActualWidth > 0)
            {
                // Like Windows: a list or menu that does not fit below opens above its control.
                var y = o.At.Y + o.Overlay.ActualHeight > h ? Math.Max(0, o.At.Y - o.Overlay.ActualHeight - 34) : o.At.Y;
                var x = Math.Min(o.At.X, w - o.Overlay.ActualWidth);
                var r = new Rect(x, y, o.Overlay.ActualWidth, o.Overlay.ActualHeight);
                // Rendered on its own (a VisualBrush of a pop-up skips its background), then placed over the page.
                var pop = new RenderTargetBitmap((int)Math.Ceiling(r.Width), (int)Math.Ceiling(r.Height), 96, 96, PixelFormats.Pbgra32);
                pop.Render(o.Overlay);
                dc.DrawImage(pop, r);
            }
        }

        var bmp = new RenderTargetBitmap((int)Math.Ceiling(w), (int)Math.Ceiling(h), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(file);
        enc.Save(fs);
    }
}
