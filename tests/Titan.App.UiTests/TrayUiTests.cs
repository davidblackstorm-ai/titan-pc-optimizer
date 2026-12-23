using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VoltMachyne.Titan.App.Infrastructure;
using VoltMachyne.Titan.App.Views;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Presentation.Demo;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;
using VoltMachyne.Titan.Presentation.ViewModels;
using Xunit.Abstractions;

namespace VoltMachyne.Titan.App.UiTests;

/// <summary>Notification-area icon (added and removed, no ghost icon), the single icon file, and the 320×400 panel at 3 DPIs in IT/EN.</summary>
public sealed class TrayUiTests(ITestOutputHelper output)
{
    [Fact]
    public void The_flyout_follows_high_contrast_switched_on_or_off_while_titan_runs() => UiThread.Run(() =>
    {
        var panel = new System.Windows.Controls.Border();
        int Dark() => panel.Resources.MergedDictionaries.Count(d => d.Source?.OriginalString.EndsWith("Themes/Dark.xaml", StringComparison.Ordinal) == true);
        TrayController.ApplyFlyoutTheme(panel, highContrast: false);
        TrayController.ApplyFlyoutTheme(panel, highContrast: false);
        Assert.Equal(1, Dark()); // added once, never piled up
        TrayController.ApplyFlyoutTheme(panel, highContrast: true);
        Assert.Equal(0, Dark()); // system colours of the app's high-contrast palette
        TrayController.ApplyFlyoutTheme(panel, highContrast: false);
        Assert.Equal(1, Dark());
        return Task.CompletedTask;
    });

    [Fact]
    public void Tray_icon_is_added_and_removed_without_leaving_a_ghost()
    {
        UiThread.Run(() =>
        {
            var taskbar = TrayIcon.TaskbarExists();
            using var icon = new TrayIcon("PC OPTIMIZER PRO TITAN (test)");
            output.WriteLine($"taskbar={taskbar} added={icon.IsAdded} icon={TrayIcon.IconFile()}");
            if (taskbar)
            {
                Assert.True(icon.IsAdded);
                Assert.True(TrayIcon.ShellHasIcon(icon.Handle));
                icon.Remove();
                Assert.False(TrayIcon.ShellHasIcon(icon.Handle));
            }
            else
            {
                // No notification area in this session: the icon reports it, so X exits instead of hiding TITAN.
                Assert.False(icon.IsAdded);
            }

            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Disposing_the_controller_removes_the_icon()
    {
        UiThread.Run(() =>
        {
            var s = DemoServices.Create(new ScriptedDialogService());
            var shell = new ShellViewModel(s);
            var tray = new TrayController(new TrayViewModel(s, shell));
            var hwnd = tray.Icon.Handle;
            var added = tray.Icon.IsAdded;
            tray.Dispose();
            Assert.False(tray.Icon.IsAdded);
            if (added)
            {
                Assert.False(TrayIcon.ShellHasIcon(hwnd));
            }

            return Task.CompletedTask;
        });
    }

    [Fact]
    public void One_icon_with_every_size_is_used_by_the_app_and_the_tray()
    {
        var root = FindRepoRoot();
        foreach (var f in new[] { @"assets\titan.ico", @"assets\icons\tray-dark.ico", @"assets\icons\tray-light.ico" })
        {
            var sizes = IcoSizes(Path.Combine(root, f));
            Assert.Equal([16, 20, 24, 32, 40, 48, 64, 256], sizes.Order().ToArray());
        }

        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "Assets", "tray-dark.ico")));
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "Assets", "tray-light.ico")));
        var csproj = File.ReadAllText(Path.Combine(root, @"src\Titan.App\Titan.App.csproj"));
        Assert.Contains(@"<ApplicationIcon>..\..\assets\titan.ico</ApplicationIcon>", csproj, StringComparison.Ordinal);
        var iss = File.ReadAllText(Path.Combine(root, @"installer\titan.iss"));
        Assert.Contains(@"SetupIconFile=..\assets\titan.ico", iss, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("it", 1.0)]
    [InlineData("it", 1.5)]
    [InlineData("it", 2.0)]
    [InlineData("en", 1.0)]
    [InlineData("en", 1.5)]
    [InlineData("en", 2.0)]
    public void Tray_panel_fits_320x400_without_cut_text(string lang, double scale)
    {
        var problems = new List<string>();
        UiThread.Run(async () =>
        {
            Loc.Instance.Language = lang;
            ThemeManager.Apply(Application.Current.Resources, ThemeManager.Light);
            var s = DemoServices.Create(new ScriptedDialogService(), new InMemorySettingsStore(new AppSettings { Language = lang }));
            var shell = new ShellViewModel(s);
            for (var i = 0; i < 5; i++)
            {
                shell.Tick();
            }

            var vm = new TrayViewModel(s, shell);
            await vm.RefreshAsync();
            var panel = new TrayPanel { DataContext = vm };
            TrayController.ApplyFlyoutTheme(panel);
            var host = new Window { Content = new Canvas { Children = { panel } }, Width = 400, Height = 450, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = 0, Top = 0 };
            host.Show();
            try
            {
                VisualTreeHelper.SetRootDpi(host, new DpiScale(scale, scale));
                await UiThread.Settle();
                panel.UpdateLayout();
                Assert.Equal(320, panel.ActualWidth);
                Assert.Equal(400, panel.ActualHeight);
                RenderTests.Inspect(panel, $"tray-{lang}@{scale * 100:0}%", problems, 320);
                var scroller = RenderTests.Descendants<ScrollViewer>(panel).Single();
                if (scroller.ScrollableHeight > 0)
                {
                    problems.Add($"tray-{lang}@{scale * 100:0}%: content taller than the panel by {scroller.ScrollableHeight:0} px");
                }

                // Dark VOLT look even with the light app theme.
                Assert.Equal(Color.FromRgb(0x0E, 0x0F, 0x11), ((SolidColorBrush)panel.FindResource("Brush.Window")).Color);
                RenderTests.Save(panel, Path.Combine(RenderTests.Artifacts, "screenshots", $"tray_{lang}_{scale * 100:0}.png"), scale);
                problems.AddRange(Loc.MissingKeys.Keys.Select(k => "missing-text: " + k));
            }
            finally
            {
                host.Close();
                ThemeManager.Apply(Application.Current.Resources, ThemeManager.Dark);
                Loc.Instance.Language = "it";
            }
        });
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private static List<int> IcoSizes(string file)
    {
        using var r = new BinaryReader(File.OpenRead(file));
        r.ReadUInt16();
        Assert.Equal(1, r.ReadUInt16());
        var n = r.ReadUInt16();
        var sizes = new List<int>();
        for (var i = 0; i < n; i++)
        {
            var w = r.ReadByte();
            r.ReadBytes(15);
            sizes.Add(w == 0 ? 256 : w);
        }

        return sizes;
    }

    private static string FindRepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            if (File.Exists(Path.Combine(d.FullName, "Directory.Build.props")))
            {
                return d.FullName;
            }
        }

        throw new DirectoryNotFoundException("repository root");
    }
}
