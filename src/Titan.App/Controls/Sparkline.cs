using System.Collections;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;

namespace VoltMachyne.Titan.App.Controls;

/// <summary>Draws the last measured samples (0..Maximum). Decorative: the numeric value is always shown as text next to it.</summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IEnumerable), typeof(Sparkline), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnValuesChanged));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(Sparkline), new FrameworkPropertyMetadata(SystemColors.HighlightBrush, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(Sparkline), new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public Sparkline()
    {
        MinHeight = 24;
        SnapsToDevicePixels = true;
    }

    public IEnumerable? Values
    {
        get => (IEnumerable?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    /// <summary>Upper bound; 0 or less scales to the largest sample.</summary>
    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        var values = Values?.OfType<double>().ToList() ?? [];
        var w = ActualWidth;
        var h = ActualHeight;
        if (values.Count < 2 || w <= 0 || h <= 0)
        {
            return;
        }

        var max = Maximum > 0 ? Maximum : Math.Max(1, values.Max());
        const int slots = 60;
        var step = w / (slots - 1);
        var start = slots - values.Count;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (var i = 0; i < values.Count; i++)
            {
                var x = (start + i) * step;
                var y = h - (Math.Clamp(values[i] / max, 0, 1) * (h - 2)) - 1;
                if (i == 0)
                {
                    ctx.BeginFigure(new Point(x, y), false, false);
                }
                else
                {
                    ctx.LineTo(new Point(x, y), true, true);
                }
            }
        }

        geo.Freeze();
        var pen = new Pen(Stroke, 1.6) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        drawingContext.DrawGeometry(null, pen, geo);
    }

    private static void OnValuesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var s = (Sparkline)d;
        if (e.OldValue is INotifyCollectionChanged o)
        {
            o.CollectionChanged -= s.OnCollectionChanged;
        }

        if (e.NewValue is INotifyCollectionChanged n)
        {
            n.CollectionChanged += s.OnCollectionChanged;
        }
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();
}
