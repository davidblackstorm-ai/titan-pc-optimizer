using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.ViewModels;
using Xunit;

namespace VoltMachyne.Titan.App.UiTests;

/// <summary>TITAN for music producers: the sidebar group and the Overview card exist, are visible and open «Gestione VST».</summary>
public sealed class ProducersUiTests
{
    [Theory]
    [InlineData("it")]
    [InlineData("en")]
    public void Producers_section_and_card_are_shown_and_open_the_plugin_page(string lang)
    {
        UiThread.Run(async () =>
        {
            Loc.Instance.Language = lang;
            var (host, root, shell) = RenderTests.Build(AppMode.Simple);
            try
            {
                root.Width = 1366;
                root.Height = 720;
                host.Window.UpdatePanel(1366);
                await UiThread.Settle();
                root.UpdateLayout();

                // Sidebar: the group heading is shown, followed by «Gestione VST» and «Studio Mode».
                var heading = RenderTests.Descendants<TextBlock>(root).Where(t => t.Text == Loc.T("nav.section.producers")).ToList();
                Assert.Contains(heading, RenderTests.IsShown);
                var keys = shell.Nav.Select(n => n.Key).ToList();
                var at = shell.Nav.ToList().FindIndex(n => n.SectionStart == "producers");
                Assert.Equal("plugins", keys[at]);
                Assert.Equal("studio", keys[at + 1]);

                // Home: the «Per chi fa musica» line is shown, and its button opens the plugin page.
                var title = RenderTests.Descendants<TextBlock>(root).Single(t => t.Text == Loc.T("home.producers"));
                Assert.True(RenderTests.IsShown(title));
                Assert.True(title.FontWeight.ToOpenTypeWeight() >= FontWeights.SemiBold.ToOpenTypeWeight());
                var open = RenderTests.Descendants<Button>(root).Single(b => AutomationProperties.GetName(b) == Loc.T("overview.producers-open"));
                Assert.True(RenderTests.IsShown(open));
                ((IInvokeProvider)new ButtonAutomationPeer(open).GetPattern(PatternInterface.Invoke)!).Invoke();
                await UiThread.Settle();
                Assert.IsType<PluginsViewModel>(shell.Current);
                Assert.Equal("plugins", shell.Selected.Key);

                // The page itself: Scan, Open folder, Copy path, Remove, Restore are there.
                shell.NavigateTo("plugins");
                await UiThread.Settle();
                root.UpdateLayout();
                var names = RenderTests.Descendants<Button>(root).Select(AutomationProperties.GetName).ToList();
                Assert.Contains(Loc.T("plugins.analyze"), names);
                // Grouping and exports live in the «Altro» menu (sorting: click a column header).
                var more = RenderTests.Descendants<Button>(root).Single(b => AutomationProperties.GetName(b) == Loc.T("plugins.more"));
                Assert.True(RenderTests.IsShown(more));
                Assert.NotNull(more.ContextMenu);
                more.ContextMenu!.DataContext = more.DataContext;
                var items = more.ContextMenu.Items.OfType<MenuItem>().Select(AutomationProperties.GetName).ToList();
                Assert.Contains(Loc.T("plugins.export-html"), items);
                Assert.Contains(Loc.T("plugins.group-folder"), items);
                Assert.NotNull(more.ContextMenu.Items.OfType<MenuItem>().Single(m => AutomationProperties.GetName(m) == Loc.T("plugins.export-html")).Command);
            }
            finally
            {
                Loc.Instance.Language = "it";
                host.Close();
            }
        });
    }
}
