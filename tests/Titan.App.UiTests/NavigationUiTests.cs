using System.Windows;
using System.Windows.Controls;
using VoltMachyne.Titan.Core.Settings;
using Xunit;

namespace VoltMachyne.Titan.App.UiTests;

public sealed class NavigationUiTests
{
    [Fact]
    public void A_page_opens_at_its_top_not_where_the_previous_page_was_scrolled() => UiThread.Run(async () =>
    {
        var (host, root, shell) = RenderTests.Build(AppMode.Simple);
        try
        {
            root.Width = 1093;
            root.Height = 614;
            shell.NavigateTo("performance");
            await UiThread.Settle();
            root.UpdateLayout();
            var scroll = RenderTests.Descendants<ScrollViewer>(root).Single(s => s.Name == "PageScroll");
            scroll.ScrollToVerticalOffset(400);
            root.UpdateLayout();
            Assert.True(scroll.VerticalOffset > 0);

            shell.NavigateTo("overview");
            await UiThread.Settle();
            root.UpdateLayout();
            Assert.Equal(0, scroll.VerticalOffset);
        }
        finally
        {
            host.Close();
        }
    });
}

public sealed class DiskMapUiTests
{
    [Fact]
    public void The_disk_map_draws_one_box_per_folder_inside_its_bounds_and_opens_a_folder() => UiThread.Run(async () =>
    {
        var (host, root, shell) = RenderTests.Build(AppMode.Simple);
        try
        {
            root.Width = 1366;
            root.Height = 720;
            var files = (VoltMachyne.Titan.Presentation.ViewModels.FilesViewModel)shell.Pages["files"];
            shell.NavigateTo("files");
            await files.AnalyzeAsync();
            await UiThread.Settle();
            root.UpdateLayout();
            var map = RenderTests.Descendants<VoltMachyne.Titan.App.Controls.Treemap>(root).Single();
            map.UpdateLayout();
            Assert.True(map.ActualWidth > 200 && map.ActualHeight > 200);
            Assert.Equal(files.Children.Count(c => c.Bytes > 0), map.Cells.Count);
            Assert.All(map.Cells, c => Assert.True(c.X >= -0.5 && c.Y >= -0.5 && c.X + c.Width <= map.ActualWidth + 0.5 && c.Y + c.Height <= map.ActualHeight + 0.5));

            var target = map.Cells.First(c => c.Item.Path.Contains('\\', StringComparison.Ordinal)).Item;
            map.Command!.Execute(target);
            for (var i = 0; i < 50 && files.Folder != target.Path; i++)
            {
                await UiThread.Settle();
            }

            Assert.Equal(target.Path, files.Folder);
        }
        finally
        {
            host.Close();
        }
    });
}

public sealed class MotionTests
{
    [Fact]
    public void Motion_is_off_on_weak_profiles_while_paused_and_when_windows_animations_are_off()
    {
        var g = new VoltMachyne.Titan.Core.Resources.ResourceGovernor(new NoActivity());
        bool On() => VoltMachyne.Titan.App.Infrastructure.MotionManager.Allowed(g, windowsAnimations: true);
        g.Profile = VoltMachyne.Titan.Core.Resources.ResourceProfile.Balanced;
        g.Evaluate();
        Assert.True(On());
        g.Profile = VoltMachyne.Titan.Core.Resources.ResourceProfile.LowPower;
        Assert.Equal(VoltMachyne.Titan.App.Infrastructure.MotionLevel.Reduced, VoltMachyne.Titan.App.Infrastructure.MotionManager.Level(g, "auto", true));
        g.Profile = VoltMachyne.Titan.Core.Resources.ResourceProfile.VeryLow;
        Assert.False(On());
        g.Profile = VoltMachyne.Titan.Core.Resources.ResourceProfile.Performance;
        g.SetUserPaused(true);
        Assert.False(On());
        g.SetUserPaused(false);
        Assert.True(On());
        Assert.False(VoltMachyne.Titan.App.Infrastructure.MotionManager.Allowed(g, windowsAnimations: false));
    }

    [Fact]
    public void High_contrast_gives_a_system_colour_to_every_brush_the_themes_define() => UiThread.Run(() =>
    {
        var hc = VoltMachyne.Titan.App.Infrastructure.ThemeManager.BuildHighContrast();
        foreach (var theme in new[] { "Dark", "Light" })
        {
            var d = new System.Windows.ResourceDictionary { Source = new Uri($"pack://application:,,,/PcOptimizerProTitan;component/Themes/{theme}.xaml", UriKind.Absolute) };
            foreach (var k in d.Keys.OfType<string>().Where(k => k.StartsWith("Brush.", StringComparison.Ordinal)))
            {
                Assert.True(hc.Contains(k), $"{k} ({theme}) has no high-contrast colour");
            }
        }

        // Primary button: system highlight colours, label never on nothing.
        Assert.Same(System.Windows.SystemColors.HighlightBrush, hc["Brush.AccentGradient"]);
        Assert.Same(System.Windows.SystemColors.HighlightTextBrush, hc["Brush.AccentText"]);
        // Selected and highlighted rows, list items and menu entries keep the window colours, so every text in them (whatever
        // its own style: muted, risk colour, wrapped cell) stays window text on window; the state is a highlight edge.
        foreach (var bg in new[] { "Brush.Selection", "Brush.Hover" })
        {
            Assert.Same(System.Windows.SystemColors.WindowBrush, hc[bg]);
        }

        foreach (var fg in new[] { "Brush.Text", "Brush.TextMuted", "Brush.Safe", "Brush.Warning", "Brush.Danger", "Brush.SelectionText" })
        {
            Assert.Same(System.Windows.SystemColors.WindowTextBrush, hc[fg]);
        }

        Assert.Same(System.Windows.SystemColors.HighlightBrush, hc["Brush.SelectionEdge"]);
        return Task.CompletedTask;
    });

    [Fact]
    public void Applying_the_same_theme_again_changes_nothing_and_tells_no_view() => UiThread.Run(() =>
    {
        var res = new System.Windows.ResourceDictionary();
        var count = 0;
        EventHandler h = (_, _) => count++;
        VoltMachyne.Titan.App.Infrastructure.ThemeManager.ThemeChanged += h;
        var before = VoltMachyne.Titan.App.Infrastructure.ThemeManager.Current;
        try
        {
            VoltMachyne.Titan.App.Infrastructure.ThemeManager.Apply(res, VoltMachyne.Titan.App.Infrastructure.ThemeManager.Light);
            var palette = res.MergedDictionaries[0];
            var after = count;
            VoltMachyne.Titan.App.Infrastructure.ThemeManager.Apply(res, VoltMachyne.Titan.App.Infrastructure.ThemeManager.Light); // e.g. a settings save
            Assert.Equal(after, count);
            Assert.Same(palette, res.MergedDictionaries[0]);
            VoltMachyne.Titan.App.Infrastructure.ThemeManager.Apply(res, VoltMachyne.Titan.App.Infrastructure.ThemeManager.Dark);
            Assert.Equal(after + 1, count);
        }
        finally
        {
            VoltMachyne.Titan.App.Infrastructure.ThemeManager.ThemeChanged -= h;
            VoltMachyne.Titan.App.Infrastructure.ThemeManager.Apply(System.Windows.Application.Current.Resources, before);
        }

        return Task.CompletedTask;
    });

    [Fact]
    public void A_checked_menu_item_shows_a_tick_and_an_unchecked_one_does_not() => UiThread.Run(async () =>
    {
        var on = new MenuItem { Header = "Studio Mode", IsCheckable = true, IsChecked = true };
        var off = new MenuItem { Header = "Ordine inverso", IsCheckable = true };
        var menu = new Menu { Items = { on, off } };
        var w = new Window { Content = menu, Width = 300, Height = 100, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
        w.Show();
        try
        {
            await UiThread.Settle();
            TextBlock Tick(MenuItem m)
            {
                m.ApplyTemplate();
                return (TextBlock)m.Template.FindName("Check", m);
            }

            Assert.Equal(Visibility.Visible, Tick(on).Visibility);
            Assert.Equal(Visibility.Collapsed, Tick(off).Visibility);
            off.IsChecked = true;
            Assert.Equal(Visibility.Visible, Tick(off).Visibility);
        }
        finally
        {
            w.Close();
        }
    });

    [Fact]
    public void The_card_glow_is_hidden_on_a_weak_pc_and_comes_back_when_motion_is_allowed() => UiThread.Run(() =>
    {
        var g = new VoltMachyne.Titan.Core.Resources.ResourceGovernor(new NoActivity());
        g.Evaluate();
        var before = (VoltMachyne.Titan.App.Infrastructure.MotionManager.Governor, VoltMachyne.Titan.App.Infrastructure.MotionManager.WindowsAnimationsOverride);
        var dict = new System.Windows.ResourceDictionary();
        dict.MergedDictionaries.Add(new System.Windows.ResourceDictionary { Source = new Uri("pack://application:,,,/PcOptimizerProTitan;component/Themes/Dark.xaml", UriKind.Absolute) });
        try
        {
            VoltMachyne.Titan.App.Infrastructure.MotionManager.Governor = g;
            VoltMachyne.Titan.App.Infrastructure.MotionManager.WindowsAnimationsOverride = true;
            g.Profile = VoltMachyne.Titan.Core.Resources.ResourceProfile.VeryLow;
            VoltMachyne.Titan.App.Infrastructure.MotionManager.ApplyEffects(dict);
            Assert.Null(dict["Effect.CardGlow"]);
            g.Profile = VoltMachyne.Titan.Core.Resources.ResourceProfile.Balanced;
            VoltMachyne.Titan.App.Infrastructure.MotionManager.ApplyEffects(dict);
            Assert.IsType<System.Windows.Media.Effects.DropShadowEffect>(dict["Effect.CardGlow"]);
        }
        finally
        {
            (VoltMachyne.Titan.App.Infrastructure.MotionManager.Governor, VoltMachyne.Titan.App.Infrastructure.MotionManager.WindowsAnimationsOverride) = before;
        }

        return Task.CompletedTask;
    });

    [Fact]
    public void A_busy_ring_stops_the_moment_a_pause_starts_and_spins_again_after() => UiThread.Run(async () =>
    {
        var g = new VoltMachyne.Titan.Core.Resources.ResourceGovernor(new NoActivity());
        g.Evaluate();
        var before = (VoltMachyne.Titan.App.Infrastructure.MotionManager.Governor, VoltMachyne.Titan.App.Infrastructure.MotionManager.WindowsAnimationsOverride);
        var ring = new VoltMachyne.Titan.App.Controls.ProgressRing();
        var w = new System.Windows.Window { Content = ring, Width = 120, Height = 120, ShowInTaskbar = false, WindowStyle = System.Windows.WindowStyle.None };
        try
        {
            VoltMachyne.Titan.App.Infrastructure.MotionManager.Governor = g;
            VoltMachyne.Titan.App.Infrastructure.MotionManager.WindowsAnimationsOverride = true;
            w.Show();
            ring.IsActive = true;
            await UiThread.Settle();
            VoltMachyne.Titan.App.Infrastructure.MotionManager.Governor = g;
            ring.Update();
            Assert.True(ring.IsSpinning);

            // Set again after the await: a main window left open by another test may have put its own governor there.
            VoltMachyne.Titan.App.Infrastructure.MotionManager.Governor = g;
            g.SetUserPaused(true); // e.g. a music program opened
            VoltMachyne.Titan.App.Infrastructure.MotionManager.Refresh(null);
            Assert.False(ring.IsSpinning);

            g.SetUserPaused(false);
            VoltMachyne.Titan.App.Infrastructure.MotionManager.Refresh(null);
            Assert.True(ring.IsSpinning);

            ring.IsActive = false;
            Assert.False(ring.IsSpinning);
        }
        finally
        {
            w.Close();
            (VoltMachyne.Titan.App.Infrastructure.MotionManager.Governor, VoltMachyne.Titan.App.Infrastructure.MotionManager.WindowsAnimationsOverride) = before;
        }
    });

    [Fact]
    public void The_settings_choice_can_lower_the_level_but_never_raise_it()
    {
        var g = new VoltMachyne.Titan.Core.Resources.ResourceGovernor(new NoActivity());
        g.Evaluate();
        VoltMachyne.Titan.App.Infrastructure.MotionLevel L(string s) => VoltMachyne.Titan.App.Infrastructure.MotionManager.Level(g, s, true);
        g.Profile = VoltMachyne.Titan.Core.Resources.ResourceProfile.Balanced;
        Assert.Equal(VoltMachyne.Titan.App.Infrastructure.MotionLevel.Full, L("auto"));
        Assert.Equal(VoltMachyne.Titan.App.Infrastructure.MotionLevel.Reduced, L("reduced"));
        Assert.Equal(VoltMachyne.Titan.App.Infrastructure.MotionLevel.Off, L("off"));
        g.Profile = VoltMachyne.Titan.Core.Resources.ResourceProfile.VeryLow;
        Assert.Equal(VoltMachyne.Titan.App.Infrastructure.MotionLevel.Off, L("full")); // a weak PC stays still
        Assert.Equal(30, VoltMachyne.Titan.App.Infrastructure.MotionManager.MaxFramesPerSecond);
    }

    [Fact]
    public void A_page_is_fully_visible_at_once_when_motion_is_off() => UiThread.Run(async () =>
    {
        var (host, root, shell) = RenderTests.Build(AppMode.Simple); // the test host switches motion off
        try
        {
            shell.NavigateTo("cleaning");
            await UiThread.Settle();
            var page = RenderTests.Descendants<ContentControl>(root).Single(c => c.Name == "PageHost");
            Assert.Equal(1.0, page.Opacity);
            Assert.False(page.HasAnimatedProperties);
        }
        finally
        {
            host.Close();
        }
    });

    private sealed class NoActivity : VoltMachyne.Titan.Core.Resources.IActivityMonitor
    {
        public VoltMachyne.Titan.Core.Resources.PauseReason CurrentConditions() => VoltMachyne.Titan.Core.Resources.PauseReason.None;
    }
}

public sealed class EmptyStateUiTests
{
    [Fact]
    public void An_empty_list_says_so_and_the_note_goes_away_when_it_fills() => UiThread.Run(async () =>
    {
        var (host, root, shell) = RenderTests.Build(VoltMachyne.Titan.Core.Settings.AppMode.Advanced);
        try
        {
            shell.NavigateTo("performance");
            await UiThread.Settle();
            var perf = (VoltMachyne.Titan.Presentation.ViewModels.PerformanceViewModel)shell.Pages["performance"];
            perf.Startup.Clear();
            await UiThread.Settle();
            var note = VoltMachyne.Titan.Presentation.Localization.Loc.T("list.empty");
            var grid = RenderTests.Descendants<DataGrid>(root).First(g => ReferenceEquals(g.ItemsSource, perf.Startup));
            var panel = (Panel)System.Windows.Media.VisualTreeHelper.GetParent(grid);
            bool NoteShown() => panel.Children.OfType<TextBlock>().Any(t => t.Text == note && t.Visibility == System.Windows.Visibility.Visible);
            Assert.True(NoteShown());

            await perf.RefreshCommand.ExecuteAsync(null);
            await UiThread.Settle();
            Assert.NotEmpty(perf.Startup);
            Assert.False(NoteShown());
        }
        finally
        {
            host.Close();
        }
    });
}

public sealed class GridFilterTests
{
    [Fact]
    public void Every_typed_word_must_match_a_text_of_the_row_and_nested_items_count()
    {
        var row = new VoltMachyne.Titan.Presentation.ViewModels.StartupRow(new VoltMachyne.Titan.Core.SystemInfo.StartupItem(
            "u|Chat App", "Chat App", @"C:\Users\Demo\chat.exe --minimized", "HKCU\\Run", VoltMachyne.Titan.Core.SystemInfo.StartupScope.CurrentUser, true, true, null, "run"));
        Assert.True(VoltMachyne.Titan.App.Infrastructure.GridFilter.Matches(row, ["chat"]));
        Assert.True(VoltMachyne.Titan.App.Infrastructure.GridFilter.Matches(row, ["CHAT", "minimized"]));
        Assert.False(VoltMachyne.Titan.App.Infrastructure.GridFilter.Matches(row, ["chat", "steam"]));
    }

    [Fact]
    public void Typing_in_the_box_filters_the_startup_list_on_screen_only() => UiThread.Run(async () =>
    {
        var (host, root, shell) = RenderTests.Build(VoltMachyne.Titan.Core.Settings.AppMode.Advanced);
        try
        {
            shell.NavigateTo("performance");
            await UiThread.Settle();
            var perf = (VoltMachyne.Titan.Presentation.ViewModels.PerformanceViewModel)shell.Pages["performance"];
            await perf.RefreshCommand.ExecuteAsync(null);
            await UiThread.Settle();
            var all = perf.Startup.Count;
            Assert.True(all > 1);
            var box = RenderTests.Descendants<TextBox>(root).Single(b => b.Name == "StartupFilter");
            var grid = RenderTests.Descendants<DataGrid>(root).First(g => ReferenceEquals(g.ItemsSource, perf.Startup));
            box.Text = "C";
            box.Text = "Ch";
            box.Text = "Chat";
            await UiThread.Settle();
            Assert.Equal(all, grid.Items.Count); // still typing: the list is filtered after a short pause, not at every key
            await Task.Delay(VoltMachyne.Titan.App.Infrastructure.GridFilter.Debounce * 3);
            await UiThread.Settle();
            Assert.Single(grid.Items.Cast<object>());
            Assert.Equal(all, perf.Startup.Count); // the list itself is untouched
            box.Text = string.Empty;
            await UiThread.Settle();
            Assert.Equal(all, grid.Items.Count);
        }
        finally
        {
            host.Close();
        }
    });
}

public sealed class DisabledReasonUiTests
{
    private static List<(string Page, string Control, string? Reason)> GreyControls(FrameworkElement root, string page) =>
        RenderTests.Descendants<FrameworkElement>(root)
            .Where(e => e is System.Windows.Controls.Primitives.ButtonBase or MenuItem && !e.IsEnabled && RenderTests.IsShown(e))
            .Select(e => (page, (e as ContentControl)?.Content?.ToString() ?? e.GetType().Name, VoltMachyne.Titan.App.Infrastructure.Why.Reason(e)))
            .ToList();

    [Theory]
    [InlineData(VoltMachyne.Titan.Core.Settings.AppMode.Simple)]
    [InlineData(VoltMachyne.Titan.Core.Settings.AppMode.Advanced)]
    public void Every_grey_button_on_every_page_says_why(VoltMachyne.Titan.Core.Settings.AppMode mode) => UiThread.Run(async () =>
    {
        var (host, root, shell) = RenderTests.Build(mode);
        try
        {
            var busy = VoltMachyne.Titan.Presentation.Localization.Loc.T("ui.disabled-busy");
            var bad = new List<string>();
            var seen = 0;
            foreach (var page in shell.Pages.Keys.ToList())
            {
                shell.NavigateTo(page);
                await UiThread.Settle();
                root.UpdateLayout();
                foreach (var (p, c, reason) in GreyControls(root, page))
                {
                    seen++;
                    if (string.IsNullOrWhiteSpace(reason) || reason == busy)
                    {
                        bad.Add($"{p}: «{c}» → {reason ?? "(nessun motivo)"}");
                    }
                }
            }

            Assert.True(bad.Count == 0, string.Join("\n", bad));
            Assert.True(seen >= 0);
        }
        finally
        {
            host.Close();
        }
    });

    [Fact]
    public void Studio_choices_locked_while_the_tuning_is_on_say_how_to_change_them() => UiThread.Run(async () =>
    {
        var (host, root, shell) = RenderTests.Build(VoltMachyne.Titan.Core.Settings.AppMode.Advanced, new VoltMachyne.Titan.Presentation.Services.ScriptedDialogService { Answer = true });
        var studio = (VoltMachyne.Titan.Presentation.ViewModels.StudioViewModel)shell.Pages["studio"];
        try
        {
            shell.NavigateTo("studio");
            await UiThread.Settle();
            await studio.ApplyTuning();
            Assert.True(studio.TuningOn, studio.TuningStatus);
            await UiThread.Settle();
            root.UpdateLayout();
            var locked = VoltMachyne.Titan.Presentation.Localization.Loc.T("studio.tune-locked");
            var grey = GreyControls(root, "studio");
            Assert.True(grey.Count(g => g.Reason == locked) >= 3, string.Join("\n", grey.Select(g => g.Control + " → " + g.Reason)));
            var box = RenderTests.Descendants<CheckBox>(root).First(c => !c.IsEnabled && RenderTests.IsShown(c));
            Assert.Equal(locked, System.Windows.Automation.AutomationProperties.GetHelpText(box)); // screen readers hear it too
            Assert.True(ToolTipService.GetShowOnDisabled(box));
        }
        finally
        {
            await studio.RevertTuning();
            host.Close();
        }
    });
}
