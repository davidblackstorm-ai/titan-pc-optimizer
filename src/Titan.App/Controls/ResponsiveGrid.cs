using System.Windows;
using System.Windows.Controls.Primitives;

namespace VoltMachyne.Titan.App.Controls;

/// <summary>A UniformGrid that picks its column count from the available width, so cards never squeeze or overflow.</summary>
public sealed class ResponsiveGrid : UniformGrid
{
    public static readonly DependencyProperty MinItemWidthProperty = DependencyProperty.Register(
        nameof(MinItemWidth), typeof(double), typeof(ResponsiveGrid), new FrameworkPropertyMetadata(220.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MaxColumnsProperty = DependencyProperty.Register(
        nameof(MaxColumns), typeof(int), typeof(ResponsiveGrid), new FrameworkPropertyMetadata(4, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double MinItemWidth
    {
        get => (double)GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    public int MaxColumns
    {
        get => (int)GetValue(MaxColumnsProperty);
        set => SetValue(MaxColumnsProperty, value);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (!double.IsInfinity(constraint.Width) && MinItemWidth > 0)
        {
            var cols = (int)Math.Clamp(Math.Floor(constraint.Width / MinItemWidth), 1, Math.Max(1, MaxColumns));
            if (Columns != cols)
            {
                Columns = cols;
            }
        }

        return base.MeasureOverride(constraint);
    }
}
