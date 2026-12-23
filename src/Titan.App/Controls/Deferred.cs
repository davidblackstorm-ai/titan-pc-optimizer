using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

namespace VoltMachyne.Titan.App.Controls;

/// <summary>
/// Builds part of a page right after the page's first frame, as a separate step, instead of in the same step as the rest.
/// On a very slow single-core PC, building a whole page at once kept the window busy for more than 100 ms (measured in
/// CI); in two steps, input and drawing are handled in between. Clicks and keys are processed before this step
/// (Background is below Input in the dispatcher), so the window never waits for it.
/// </summary>
public sealed class Deferred : ContentControl
{
    public Deferred()
    {
        Focusable = false;
        IsTabStop = false;
        // No Content until Body is applied: a view model as Content with no template would pick the page's own implicit
        // template, and the page would contain itself (endless recursion).
        Loaded += OnLoaded;
    }

    /// <summary>What to build after the first frame (its DataContext is the page's).</summary>
    public DataTemplate? Body { get; set; }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (ContentTemplate is not null || Body is null)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (ContentTemplate is null)
            {
                ContentTemplate = Body;
                SetBinding(ContentProperty, new Binding());
            }
        }));
    }
}
