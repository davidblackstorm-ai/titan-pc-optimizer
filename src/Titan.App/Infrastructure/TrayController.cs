using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using VoltMachyne.Titan.App.Views;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.ViewModels;

namespace VoltMachyne.Titan.App.Infrastructure;

/// <summary>
/// Notification-area mode: the icon, the 320×400 panel (single click), the main window (double click) and the
/// right-click menu (Open TITAN, Studio Mode on/off, Pause analysis, Settings, Exit). Nothing here changes the PC.
/// </summary>
internal sealed class TrayController : IDisposable
{
    private readonly TrayViewModel _vm;
    private readonly Window _flyout;
    private readonly Window _menuHost;
    private readonly ContextMenu _menu;
    private readonly MenuItem _studioItem;
    private readonly MenuItem _pauseItem;
    private DateTime _flyoutHiddenAt;
    private bool _disposed;

    public TrayController(TrayViewModel vm)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        Icon = new TrayIcon(Loc.T("tray.tooltip"));
        _flyout = new Window
        {
            Title = Loc.T("tray.tooltip"),
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowActivated = true,
            Content = new TrayPanel { DataContext = vm },
            DataContext = vm,
        };
        ApplyFlyoutTheme(_flyout);
        SystemParameters.StaticPropertyChanged += OnSystemChanged; // high contrast switched on or off while TITAN runs
        _flyout.Deactivated += (_, _) => HideFlyout();
        _flyout.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                HideFlyout();
            }
        };
        _flyout.Closing += (_, e) =>
        {
            // WM_CLOSE from outside (uninstaller, taskkill): exit the whole app, never leave it half alive.
            if (!_disposed)
            {
                e.Cancel = true;
                CloseRequested?.Invoke(this, EventArgs.Empty);
            }
        };

        _studioItem = new MenuItem { Header = Loc.T("tray.studio-toggle"), IsCheckable = true };
        _studioItem.Click += (_, _) => _vm.ToggleStudio();
        _pauseItem = new MenuItem { Header = Loc.T("tray.pause"), IsCheckable = true };
        _pauseItem.Click += (_, _) => _vm.TogglePause();
        var open = new MenuItem { Header = Loc.T("tray.open"), FontWeight = FontWeights.SemiBold };
        open.Click += (_, _) => _vm.ShowMain?.Invoke(null);
        var settings = new MenuItem { Header = Loc.T("tray.settings") };
        settings.Click += (_, _) => _vm.ShowMain?.Invoke("settings");
        var exit = new MenuItem { Header = Loc.T("tray.exit") };
        exit.Click += (_, _) => _vm.ExitApp?.Invoke();
        _menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        foreach (var item in new object[] { open, _studioItem, _pauseItem, settings, new Separator(), exit })
        {
            _menu.Items.Add(item);
        }

        // A tiny invisible owner window takes the foreground so the menu closes when the user clicks elsewhere.
        _menuHost = new Window { WindowStyle = WindowStyle.None, ShowInTaskbar = false, Width = 0, Height = 0, Left = -32000, Top = -32000, Topmost = true, AllowsTransparency = false, ShowActivated = true };
        _menuHost.Deactivated += (_, _) => _menu.IsOpen = false;
        _menuHost.Closing += (_, e) =>
        {
            if (!_disposed)
            {
                e.Cancel = true;
                CloseRequested?.Invoke(this, EventArgs.Empty);
            }
        };
        _menu.Closed += (_, _) => _menuHost.Hide();

        Icon.Click += (_, _) => ToggleFlyout();
        Icon.DoubleClick += (_, _) =>
        {
            HideFlyout();
            _vm.ShowMain?.Invoke(null);
        };
        Icon.MenuRequested += (_, _) => ShowMenu();
        Icon.DevicesChanged += async (_, _) => await _vm.RefreshDrivesAsync();
        Icon.CloseRequested += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty);
        Loc.Instance.LanguageChanged += OnLanguageChanged;
        ThemeManager.ThemeChanged += OnThemeChanged;
    }

    public event EventHandler? CloseRequested;

    /// <summary>Raised when the panel opens or closes, so the app can switch the metrics interval (2 s open, 10 s hidden).</summary>
    public event EventHandler? FlyoutVisibilityChanged;

    public TrayIcon Icon { get; }

    public bool IsFlyoutOpen => _flyout.IsVisible;

    /// <summary>The panel's root, for the UI tests.</summary>
    public FrameworkElement FlyoutContent => (FrameworkElement)_flyout.Content;

    public void ShowHintOnce(Func<bool> alreadyShown, Action markShown)
    {
        ArgumentNullException.ThrowIfNull(alreadyShown);
        ArgumentNullException.ThrowIfNull(markShown);
        if (!alreadyShown() && Icon.IsAdded)
        {
            Icon.ShowBalloon(Loc.T("tray.hint-title"), Loc.T("tray.hint"));
            markShown();
        }
    }

    public async void ToggleFlyout()
    {
        if (_flyout.IsVisible)
        {
            HideFlyout();
            return;
        }

        // A click on the icon while the panel is open first deactivates it (hiding it): do not reopen at once.
        if ((DateTime.UtcNow - _flyoutHiddenAt).TotalMilliseconds < 300)
        {
            return;
        }

        _flyout.Show();
        PlaceNearTray(_flyout);
        _flyout.Activate();
        FlyoutVisibilityChanged?.Invoke(this, EventArgs.Empty);
        await _vm.RefreshAsync();
    }

    public void HideFlyout()
    {
        if (_flyout.IsVisible)
        {
            _flyout.Hide();
            _flyoutHiddenAt = DateTime.UtcNow;
            FlyoutVisibilityChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Removes the icon (no ghost icon) and closes the helper windows.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SystemParameters.StaticPropertyChanged -= OnSystemChanged;
        Loc.Instance.LanguageChanged -= OnLanguageChanged;
        ThemeManager.ThemeChanged -= OnThemeChanged;
        _menu.IsOpen = false;
        Icon.Dispose();
        _flyout.Close();
        _menuHost.Close();
    }

    private void OnSystemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemParameters.HighContrast) or null)
        {
            _flyout.Dispatcher.BeginInvoke(() =>
            {
                if (!_disposed)
                {
                    ApplyFlyoutTheme(_flyout);
                }
            });
        }
    }

    private static readonly Uri FlyoutPalette = new("pack://application:,,,/PcOptimizerProTitan;component/Themes/Dark.xaml", UriKind.Absolute);

    /// <summary>
    /// The flyout keeps the dark VOLT look in light mode too; high contrast keeps the system colours (the app's palette).
    /// Safe to call again whenever high contrast changes: the dark palette is added once, or taken away.
    /// </summary>
    internal static void ApplyFlyoutTheme(FrameworkElement e, bool? highContrast = null)
    {
        ArgumentNullException.ThrowIfNull(e);
        var mine = e.Resources.MergedDictionaries.Where(d => d.Source == FlyoutPalette).ToList();
        if (highContrast ?? SystemParameters.HighContrast)
        {
            foreach (var d in mine)
            {
                e.Resources.MergedDictionaries.Remove(d);
            }
        }
        else if (mine.Count == 0)
        {
            e.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = FlyoutPalette });
        }
    }

    private void ShowMenu()
    {
        HideFlyout();
        _studioItem.IsChecked = _vm.StudioOn;
        _pauseItem.IsChecked = _vm.UserPaused;
        _pauseItem.Header = Loc.T(_vm.UserPaused ? "tray.resume" : "tray.pause");
        _menuHost.Show();
        _menuHost.Activate();
        SetForegroundWindow(new WindowInteropHelper(_menuHost).Handle);
        _menu.PlacementTarget = _menuHost;
        _menu.IsOpen = true;
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        var c = (FrameworkElement)_flyout.Content;
        var dc = c.DataContext;
        c.DataContext = null;
        c.DataContext = dc;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        _studioItem.Header = Loc.T("tray.studio-toggle");
        var items = _menu.Items.OfType<MenuItem>().ToList();
        items[0].Header = Loc.T("tray.open");
        items[3].Header = Loc.T("tray.settings");
        items[4].Header = Loc.T("tray.exit");
        var c = (FrameworkElement)_flyout.Content;
        c.DataContext = null;
        c.DataContext = _vm;
    }

    /// <summary>Bottom-right of the work area of the monitor under the cursor (or next to the taskbar wherever it is), in physical pixels.</summary>
    private static void PlaceNearTray(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        GetCursorPos(out var pt);
        var mon = MonitorFromPoint(pt, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(mon, ref mi))
        {
            return;
        }

        // First move onto that monitor so per-monitor DPI v2 rescales the window, then read its real size.
        SetWindowPos(hwnd, IntPtr.Zero, mi.Work.Left, mi.Work.Top, 0, 0, 0x0001 | 0x0004 | 0x0010);
        w.UpdateLayout();
        GetWindowRect(hwnd, out var r);
        int width = r.Right - r.Left, height = r.Bottom - r.Top, gap = 8;
        var x = Math.Clamp(pt.X - (width / 2), mi.Work.Left + gap, mi.Work.Right - width - gap);
        var y = pt.Y >= mi.Work.Bottom ? mi.Work.Bottom - height - gap
            : pt.Y <= mi.Work.Top ? mi.Work.Top + gap
            : Math.Clamp(pt.Y - height - gap, mi.Work.Top + gap, mi.Work.Bottom - height - gap);
        if (pt.X >= mi.Work.Right)
        {
            x = mi.Work.Right - width - gap;
        }
        else if (pt.X <= mi.Work.Left)
        {
            x = mi.Work.Left + gap;
        }

        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);
    }

#pragma warning disable CA1707, CA1815, SYSLIB1054 // Win32 interop
    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect32 Monitor;
        public Rect32 Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point32 pt);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point32 pt, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
#pragma warning restore CA1707, CA1815, SYSLIB1054
}
