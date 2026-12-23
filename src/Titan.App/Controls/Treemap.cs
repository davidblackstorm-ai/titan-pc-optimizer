using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VoltMachyne.Titan.Core.Duplicates;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.App.Controls;

/// <summary>
/// Disk map: one box per folder, its area proportional to the size (squarified layout, <see cref="TreemapLayout"/>).
/// Drawn in one pass (no element per box), so it stays light on a weak PC. Click or Enter opens the folder; the same
/// data is always listed in the table under it, which is what a screen reader uses.
/// </summary>
public sealed class Treemap : FrameworkElement
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IEnumerable), typeof(Treemap), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnItemsChanged));

    public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(nameof(Command), typeof(ICommand), typeof(Treemap));

    /// <summary>Tells which folders are protected («Non toccare»): they get a lock and a dashed border.</summary>
    public static readonly DependencyProperty IsProtectedProperty = DependencyProperty.Register(
        nameof(IsProtected), typeof(Func<FolderSize, bool>), typeof(Treemap), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private IReadOnlyList<TreemapCell<FolderSize>> _cells = [];
    private int _hover = -1;
    private int _focus;

    public Treemap()
    {
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.Hand;
        SnapsToDevicePixels = true;
        ToolTipService.SetInitialShowDelay(this, 300);
        // Colours are read while drawing: repaint when the theme or high contrast changes while the page is open.
        EventHandler repaint = (_, _) => InvalidateVisual();
        Loaded += (_, _) => Infrastructure.ThemeManager.ThemeChanged += repaint;
        Unloaded += (_, _) => Infrastructure.ThemeManager.ThemeChanged -= repaint;
    }

    public IEnumerable? ItemsSource
    {
        get => (IEnumerable?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public Func<FolderSize, bool>? IsProtected
    {
        get => (Func<FolderSize, bool>?)GetValue(IsProtectedProperty);
        set => SetValue(IsProtectedProperty, value);
    }

    /// <summary>Boxes as laid out on the last render (tests and keyboard use them).</summary>
    public IReadOnlyList<TreemapCell<FolderSize>> Cells => _cells;

    private static void OnItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var map = (Treemap)d;
        if (e.OldValue is INotifyCollectionChanged o)
        {
            o.CollectionChanged -= map.OnCollectionChanged;
        }

        if (e.NewValue is INotifyCollectionChanged n)
        {
            n.CollectionChanged += map.OnCollectionChanged;
        }

        map._focus = 0;
        map.InvalidateVisual();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _focus = 0;
        InvalidateVisual();
    }

    private Brush Res(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        var w = ActualWidth;
        var h = ActualHeight;
        var items = ItemsSource?.OfType<FolderSize>().ToList() ?? [];
        _cells = TreemapLayout.Squarify(items, f => f.Bytes, 0, 0, w, h);
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, Math.Max(0, w), Math.Max(0, h)));
        if (_cells.Count == 0)
        {
            return;
        }

        var accent = Res("Brush.Accent", SystemColors.HighlightBrush);
        var shades = Enumerable.Range(1, 8).Select(n => Res("Brush.Map" + n, accent)).ToArray();
        var hoverPen = new Pen(accent, 2);
        var text = Res("Brush.Text", SystemColors.ControlTextBrush);
        var line = Res("Brush.Panel", SystemColors.ControlBrush);
        var focusPen = new Pen(Res("Brush.Focus", text), 2);
        var gap = new Pen(Res("Brush.MapGap", line), 2); // high contrast: text-coloured edges between the boxes
        var dashed = new Pen(text, 1) { DashStyle = DashStyles.Dash };
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var max = _cells.Max(c => c.Item.Bytes);
        for (var i = 0; i < _cells.Count; i++)
        {
            var c = _cells[i];
            var r = new Rect(c.X, c.Y, c.Width, c.Height);

            // One shade per folder (theme tokens, text ≥ 4.5:1 on each), 2 px gap between boxes; hover: orange edge.
            drawingContext.DrawRectangle(shades[i % shades.Length], gap, r);
            if (i == _hover)
            {
                drawingContext.DrawRectangle(null, hoverPen, new Rect(r.X + 2, r.Y + 2, Math.Max(0, r.Width - 4), Math.Max(0, r.Height - 4)));
            }

            var isProtected = IsProtected?.Invoke(c.Item) == true;
            if (isProtected)
            {
                drawingContext.DrawRectangle(null, dashed, new Rect(r.X + 3, r.Y + 3, Math.Max(0, r.Width - 6), Math.Max(0, r.Height - 6)));
            }

            if (i == _focus && IsKeyboardFocused)
            {
                drawingContext.DrawRectangle(null, focusPen, new Rect(r.X + 1, r.Y + 1, Math.Max(0, r.Width - 2), Math.Max(0, r.Height - 2)));
            }

            // A label only where it fits whole: name on the first line, size (and «Non toccare») on the second.
            if (r.Width < 60 || r.Height < 40)
            {
                continue;
            }

            var name = Label(c.Item);
            var sub = Format.Bytes(c.Item.Bytes) + (isProtected ? " · " + Loc.T("files.map-protected") : string.Empty);
            var ft = new FormattedText(name, CultureInfo.CurrentUICulture, FlowDirection, typeface, 13, text, dpi)
            {
                MaxTextWidth = r.Width - 16,
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            var st = new FormattedText(sub, CultureInfo.CurrentUICulture, FlowDirection, new Typeface(typeface.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 12, text, dpi)
            {
                MaxTextWidth = r.Width - 16,
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            // Name and size centred in the box.
            ft.TextAlignment = TextAlignment.Center;
            st.TextAlignment = TextAlignment.Center;
            var top = r.Y + Math.Max(4, (r.Height - ft.Height - st.Height - 1) / 2);
            drawingContext.DrawText(ft, new Point(r.X + 8, top));
            drawingContext.DrawText(st, new Point(r.X + 8, top + ft.Height + 1));
        }
    }

    /// <summary>The folder's own name (last part of the path), or «File in questa cartella» for loose files.</summary>
    public static string Label(FolderSize f)
    {
        ArgumentNullException.ThrowIfNull(f);
        var i = f.Path.LastIndexOf('\\');
        return i < 0 ? Loc.T("files.map-loose") : f.Path[(i + 1)..];
    }

    private int HitTest(Point p)
    {
        for (var i = 0; i < _cells.Count; i++)
        {
            var c = _cells[i];
            if (p.X >= c.X && p.X < c.X + c.Width && p.Y >= c.Y && p.Y < c.Y + c.Height)
            {
                return i;
            }
        }

        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseMove(e);
        var i = HitTest(e.GetPosition(this));
        if (i != _hover)
        {
            _hover = i;
            ToolTip = i < 0 ? null : Loc.F("files.map-tip", _cells[i].Item.Path, Format.Bytes(_cells[i].Item.Bytes), _cells[i].Item.Files);
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = -1;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseLeftButtonUp(e);
        var i = HitTest(e.GetPosition(this));
        if (i >= 0)
        {
            _focus = i;
            Open(i);
            e.Handled = true;
        }
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        InvalidateVisual();
    }

    /// <summary>Arrows move between boxes (largest first), Enter or Space opens the folder.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnKeyDown(e);
        if (_cells.Count == 0)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Right or Key.Down:
                _focus = Math.Min(_cells.Count - 1, _focus + 1);
                break;
            case Key.Left or Key.Up:
                _focus = Math.Max(0, _focus - 1);
                break;
            case Key.Enter or Key.Space:
                Open(_focus);
                break;
            default:
                return;
        }

        e.Handled = true;
        InvalidateVisual();
    }

    private void Open(int i)
    {
        var item = _cells[i].Item;
        if (Command?.CanExecute(item) == true)
        {
            Command.Execute(item);
        }
    }
}
