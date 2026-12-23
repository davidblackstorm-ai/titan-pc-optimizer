using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.ViewModels;

namespace VoltMachyne.Titan.App;

public partial class MainWindow : Window
{
    private bool _userClose;

    public MainWindow()
    {
        InitializeComponent();
        FitToWorkArea();
        InputBindings.Add(new KeyBinding(new RelayKey(() => SearchBox.Focus()), Key.F, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayKey(() => (DataContext as ShellViewModel)?.ToggleHelpCommand.Execute(null)), Key.F1, ModifierKeys.None));
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && DataContext is ShellViewModel s)
            {
                s.SearchText = string.Empty;
                e.Handled = true;
            }
        };
        SizeChanged += (_, _) => UpdatePanel(ActualWidth);

        // A page always opens at its top, not at the scroll position of the page shown before.
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ContentControl.ContentProperty, typeof(ContentControl))
            .AddValueChanged(PageHost, (_, _) =>
            {
                PageScroll.ScrollToHome();
                Infrastructure.MotionManager.Governor = (DataContext as ShellViewModel)?.Governor;
                Infrastructure.MotionManager.Setting = (DataContext as ShellViewModel)?.MotionSetting;
                Infrastructure.MotionManager.PageIn(PageHost, Infrastructure.MotionManager.Governor, Infrastructure.MotionManager.Setting);
                if (Application.Current is { } app)
                {
                    Infrastructure.MotionManager.ApplyEffects(app.Resources);
                }
            });
        Loc.Instance.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => Loc.Instance.LanguageChanged -= OnLanguageChanged;
        // Risk and status colours chosen by converters are picked once per binding: rebind after a theme switch too.
        Infrastructure.ThemeManager.ThemeChanged += OnLanguageChanged;
        Closed += (_, _) => Infrastructure.ThemeManager.ThemeChanged -= OnLanguageChanged;

        // Motion rules follow pauses, Windows settings and the PC tier while a page is open (rings stop, glow goes).
        void RefreshMotion()
        {
            Infrastructure.MotionManager.Governor = (DataContext as ShellViewModel)?.Governor;
            Infrastructure.MotionManager.Setting = (DataContext as ShellViewModel)?.MotionSetting;
            Infrastructure.MotionManager.Refresh(Application.Current?.Resources);
        }

        var motionTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        motionTimer.Tick += (_, _) => RefreshMotion();
        motionTimer.Start();
        System.ComponentModel.PropertyChangedEventHandler onSystem = (_, _) => Dispatcher.BeginInvoke(RefreshMotion);
        SystemParameters.StaticPropertyChanged += onSystem;
        EventHandler<VoltMachyne.Titan.Core.Resources.PauseReason>? onPause = null;
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is ShellViewModel old && onPause is not null)
            {
                old.Governor.PauseStateChanged -= onPause;
            }

            if (e.NewValue is ShellViewModel now)
            {
                onPause = (_, _) => Dispatcher.BeginInvoke(RefreshMotion);
                now.Governor.PauseStateChanged += onPause;
            }
        };
        if (DataContext is ShellViewModel already)
        {
            onPause = (_, _) => Dispatcher.BeginInvoke(RefreshMotion);
            already.Governor.PauseStateChanged += onPause;
        }

        Closed += (_, _) =>
        {
            motionTimer.Stop();
            SystemParameters.StaticPropertyChanged -= onSystem;
            if (DataContext is ShellViewModel s && onPause is not null)
            {
                s.Governor.PauseStateChanged -= onPause;
            }
        };
    }

    /// <summary>
    /// Re-binds the whole layout after a language switch, so list items (menu, tiles, rows) that are
    /// plain records also show the new language, not only the texts bound to the resources.
    /// </summary>
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        var dc = Root.DataContext;
        Root.DataContext = null;
        Root.DataContext = dc;
    }

    /// <summary>
    /// True once, right after the user closed the window (X, Alt+F4, title-bar menu: WM_SYSCOMMAND SC_CLOSE). A plain
    /// WM_CLOSE from outside (the uninstaller, taskkill) is not a user close, so it always exits instead of hiding.
    /// </summary>
    public bool ConsumeUserClose()
    {
        var v = _userClose;
        _userClose = false;
        return v;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(SysCommandHook);
        EnsureOnScreen(); // the screen Windows actually opened it on, which may not be the main one
    }

    private IntPtr SysCommandHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0231 /* WM_ENTERSIZEMOVE */)
        {
            _inSizeMove = true;
        }
        else if (msg == 0x0232 /* WM_EXITSIZEMOVE */)
        {
            _inSizeMove = false;
            if (_fitAfterMove)
            {
                _fitAfterMove = false;
                Dispatcher.BeginInvoke(EnsureOnScreen, System.Windows.Threading.DispatcherPriority.Background);
            }
        }

        if (msg == 0x0112 && ((int)(long)wParam & 0xFFF0) == 0xF060)
        {
            _userClose = true;
        }

        return IntPtr.Zero;
    }

    /// <summary>Below this width the sidebar shows only icons (names in tooltips and for screen readers).</summary>
    public const double CompactNavWidth = 1200;

    public bool IsNavCompact => NavList.Tag is "compact";

    /// <summary>
    /// Adapts the layout to the window width: the sidebar collapses to icons below 1200 px so page text never gets cut.
    /// </summary>
    public void UpdatePanel(double width)
    {
        var compact = width < CompactNavWidth;
        NavList.Tag = compact ? "compact" : null;
        NavBorder.MinWidth = compact ? 0 : 190;
        NavBorder.Padding = compact ? new Thickness(6, 12, 6, 12) : new Thickness(10, 12, 10, 12);
    }

    /// <summary>For UI tests: the layout root, rendered at any logical size without a real screen of that size.</summary>
    internal FrameworkElement DetachRoot()
    {
        Content = null;
        return Root;
    }

    /// <summary>The design minimum (960×600); on a smaller visible area the minimum shrinks to fit it.</summary>
    internal const double DesignMinWidth = 960, DesignMinHeight = 600;

    /// <summary>
    /// The window inside the visible work area: on a small screen or with large text (e.g. 1366×768 at 150 %, about
    /// 910×480) the minimum size shrinks to the work area, so the window and every page's bottom stay reachable; the
    /// adaptive layout (compact sidebar under 1200) handles the narrower width. Centered in the work area.
    /// </summary>
    internal static (Rect Bounds, double MinWidth, double MinHeight) Fit(Rect workArea, double width, double height)
    {
        var minW = Math.Min(DesignMinWidth, workArea.Width);
        var minH = Math.Min(DesignMinHeight, workArea.Height);
        var w = Math.Clamp(width, minW, workArea.Width);
        var h = Math.Clamp(height, minH, workArea.Height);
        return (new Rect(workArea.Left + ((workArea.Width - w) / 2), workArea.Top + ((workArea.Height - h) / 2), w, h), minW, minH);
    }

    private void FitToWorkArea()
    {
        var wa = SystemParameters.WorkArea;
        if (wa.Width <= 0 || wa.Height <= 0)
        {
            return;
        }

        var (r, minW, minH) = Fit(wa, Width, Height);
        MinWidth = minW;
        MinHeight = minH;
        Width = r.Width;
        Height = r.Height;
        WindowStartupLocation = WindowStartupLocation.Manual; // centered in the work area, not over the taskbar
        Left = r.Left;
        Top = r.Top;
    }

    /// <summary>
    /// The window's visible frame inside its own screen's work area (in that screen's pixels; scale = its text size).
    /// The size is kept when it fits; the position moves only as far as needed (a window snapped or flush to an edge
    /// stays where it is).
    /// </summary>
    internal static (Rect Pixels, double MinWidth, double MinHeight) FitOnScreen(Rect framePx, Rect workPx, double scale)
    {
        var waDip = new Rect(workPx.Left / scale, workPx.Top / scale, workPx.Width / scale, workPx.Height / scale);
        var (r, minW, minH) = Fit(waDip, framePx.Width / scale, framePx.Height / scale);
        var w = Math.Abs(r.Width - (framePx.Width / scale)) < 0.01 ? framePx.Width : r.Width * scale;
        var h = Math.Abs(r.Height - (framePx.Height / scale)) < 0.01 ? framePx.Height : r.Height * scale;
        var left = Math.Clamp(framePx.Left, workPx.Left, Math.Max(workPx.Left, workPx.Right - w));
        var top = Math.Clamp(framePx.Top, workPx.Top, Math.Max(workPx.Top, workPx.Bottom - h));
        return (new Rect(left, top, w, h), minW, minH);
    }

    private bool _inSizeMove;
    private bool _fitAfterMove;

    /// <summary>
    /// Keeps the window on the screen it is on, sized for that screen: after it is created, after a move to a screen
    /// with another text size (once the drag has ended), and each time it is shown again from the notification area.
    /// The visible frame is used, not the invisible resize borders around it.
    /// </summary>
    internal void EnsureOnScreen()
    {
        if (_inSizeMove)
        {
            _fitAfterMove = true;
            return;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || WindowState != WindowState.Normal || !GetWindowRect(hwnd, out var wr))
        {
            return;
        }

        var mi = new MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */), ref mi))
        {
            return;
        }

        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (scale <= 0)
        {
            return;
        }

        var outer = ToRect(wr);
        var frame = DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var fr, System.Runtime.InteropServices.Marshal.SizeOf<Rect32>()) == 0 ? ToRect(fr) : outer;
        var (px, minW, minH) = FitOnScreen(frame, ToRect(mi.Work), scale);
        MinWidth = minW;
        MinHeight = minH;
        if (px != frame)
        {
            // Back from the visible frame to the window's own rectangle (with its invisible borders).
            var l = px.Left - (frame.Left - outer.Left);
            var t = px.Top - (frame.Top - outer.Top);
            var w = px.Width + (outer.Width - frame.Width);
            var h = px.Height + (outer.Height - frame.Height);
            _ = SetWindowPos(hwnd, IntPtr.Zero, (int)Math.Round(l), (int)Math.Round(t), (int)Math.Round(w), (int)Math.Round(h), 0x0004 | 0x0010 /* NOZORDER | NOACTIVATE */);
        }
    }

    private static Rect ToRect(Rect32 r) => new(r.Left, r.Top, Math.Max(0, r.Right - r.Left), Math.Max(0, r.Bottom - r.Top));

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect32 value, int size);

    /// <summary>Moved to a screen with another text size: fitted to that screen once Windows has finished the move.</summary>
    protected override void OnDpiChanged(System.Windows.DpiScale oldDpi, System.Windows.DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.BeginInvoke(EnsureOnScreen, System.Windows.Threading.DispatcherPriority.Background);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left, Top, Right, Bottom;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect32 Monitor;
        public Rect32 Work;
        public uint Flags;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    private sealed class RelayKey(Action action) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => action();
    }
}
