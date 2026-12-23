using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace VoltMachyne.Titan.App.Controls;

/// <summary>
/// Sharp text at every scale. At 100 % (96 DPI) small text is drawn snapped to pixels (TextFormattingMode Display + ClearType),
/// which is the crispest; above 100 % the pixels are dense enough and Microsoft recommends Ideal mode (Display mode there
/// rounds glyph widths and can cut a word by a pixel). The mode follows the monitor, also when the window moves to another one.
/// </summary>
public static class CrispText
{
    public static void Apply(DependencyObject d, DpiScale dpi)
    {
        TextOptions.SetTextFormattingMode(d, dpi.DpiScaleX <= 1.0001 ? TextFormattingMode.Display : TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(d, TextRenderingMode.ClearType);
    }
}

/// <summary>A Grid whose text mode follows the monitor's scale (see <see cref="CrispText"/>).</summary>
public sealed class CrispTextGrid : Grid
{
    protected override void OnVisualParentChanged(DependencyObject oldParent)
    {
        base.OnVisualParentChanged(oldParent);
        CrispText.Apply(this, VisualTreeHelper.GetDpi(this));
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        CrispText.Apply(this, newDpi);
    }
}

/// <summary>A Border whose text mode follows the monitor's scale (see <see cref="CrispText"/>).</summary>
public sealed class CrispTextBorder : Border
{
    protected override void OnVisualParentChanged(DependencyObject oldParent)
    {
        base.OnVisualParentChanged(oldParent);
        CrispText.Apply(this, VisualTreeHelper.GetDpi(this));
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        CrispText.Apply(this, newDpi);
    }
}
