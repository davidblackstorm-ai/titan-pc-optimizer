using System.Windows;
using System.Windows.Media;
using VoltMachyne.Titan.App.Infrastructure;

namespace VoltMachyne.Titan.App.Controls;

/// <summary>
/// Busy ring shown while a page analyses. Only a RotateTransform is animated (no layout, no redraw per frame), started and
/// stopped by <see cref="MotionManager"/>; with motion off (weak PC, Windows animations off, high contrast, pause) it is a
/// still arc. Decorative: the page always says in text what is running.
/// </summary>
public sealed class ProgressRing : FrameworkElement
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive), typeof(bool), typeof(ProgressRing), new FrameworkPropertyMetadata(false, (d, _) => ((ProgressRing)d).Update()));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(ProgressRing), new FrameworkPropertyMetadata(SystemColors.HighlightBrush, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Brush), typeof(ProgressRing), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly RotateTransform _spin = new();

    public ProgressRing()
    {
        Width = 20;
        Height = 20;
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = _spin;
        Focusable = false;
        IsVisibleChanged += (_, _) => Update();
        Unloaded += (_, _) =>
        {
            MotionManager.Untrack(this);
            MotionManager.StopSpin(_spin);
        };
    }

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public Brush? Track
    {
        get => (Brush?)GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    /// <summary>Starts or stops the rotation for the current state and motion level (also called on a pause or profile change).</summary>
    internal void Update()
    {
        if (IsActive && IsVisible)
        {
            MotionManager.Track(this);
            MotionManager.Spin(_spin);
        }
        else
        {
            MotionManager.Untrack(this);
            MotionManager.StopSpin(_spin);
        }
    }

    /// <summary>True while the ring is rotating (tests).</summary>
    internal bool IsSpinning => _spin.HasAnimatedProperties;

    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 4)
        {
            return;
        }

        const double thickness = 2.5;
        var r = (size - thickness) / 2;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        if (Track is { } track)
        {
            drawingContext.DrawEllipse(null, new Pen(track, thickness), c, r, r);
        }

        // A 270° arc with round ends.
        var start = new Point(c.X, c.Y - r);
        var end = new Point(c.X - r, c.Y);
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(start, false, false);
            g.ArcTo(end, new Size(r, r), 0, true, SweepDirection.Clockwise, true, false);
        }

        geo.Freeze();
        drawingContext.DrawGeometry(null, new Pen(Stroke, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, geo);
    }
}
