using System.Windows;
using System.Windows.Controls;

namespace VoltMachyne.Titan.App.Controls;

/// <summary>
/// Two children side by side (the second one with a fixed width) when there is room,
/// otherwise one under the other, so tables never get squeezed until words break.
/// </summary>
public sealed class AdaptiveSplit : Panel
{
    public static readonly DependencyProperty SideWidthProperty = DependencyProperty.Register(
        nameof(SideWidth), typeof(double), typeof(AdaptiveSplit), new FrameworkPropertyMetadata(270.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MinMainWidthProperty = DependencyProperty.Register(
        nameof(MinMainWidth), typeof(double), typeof(AdaptiveSplit), new FrameworkPropertyMetadata(640.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double SideWidth
    {
        get => (double)GetValue(SideWidthProperty);
        set => SetValue(SideWidthProperty, value);
    }

    public double MinMainWidth
    {
        get => (double)GetValue(MinMainWidthProperty);
        set => SetValue(MinMainWidthProperty, value);
    }

    private bool SideBySide(double width) => !double.IsInfinity(width) && width >= MinMainWidth + SideWidth;

    protected override Size MeasureOverride(Size availableSize)
    {
        var children = InternalChildren;
        if (children.Count == 0)
        {
            return default;
        }

        var main = children[0];
        var side = children.Count > 1 ? children[1] : null;
        if (side is null)
        {
            main.Measure(availableSize);
            return main.DesiredSize;
        }

        if (SideBySide(availableSize.Width))
        {
            main.Measure(new Size(availableSize.Width - SideWidth, availableSize.Height));
            side.Measure(new Size(SideWidth, availableSize.Height));
            return new Size(availableSize.Width, Math.Max(main.DesiredSize.Height, side.DesiredSize.Height));
        }

        main.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        side.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return new Size(Math.Max(main.DesiredSize.Width, side.DesiredSize.Width), main.DesiredSize.Height + side.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var children = InternalChildren;
        if (children.Count == 0)
        {
            return finalSize;
        }

        var main = children[0];
        var side = children.Count > 1 ? children[1] : null;
        if (side is null)
        {
            main.Arrange(new Rect(finalSize));
        }
        else if (SideBySide(finalSize.Width))
        {
            main.Arrange(new Rect(0, 0, finalSize.Width - SideWidth, finalSize.Height));
            side.Arrange(new Rect(finalSize.Width - SideWidth, 0, SideWidth, finalSize.Height));
        }
        else
        {
            main.Arrange(new Rect(0, 0, finalSize.Width, main.DesiredSize.Height));
            side.Arrange(new Rect(0, main.DesiredSize.Height, finalSize.Width, side.DesiredSize.Height));
        }

        return finalSize;
    }
}
