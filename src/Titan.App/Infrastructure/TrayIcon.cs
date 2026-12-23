using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;

namespace VoltMachyne.Titan.App.Infrastructure;

/// <summary>
/// The notification-area icon (Shell_NotifyIcon, documented Win32 API; no hooks). A hidden top-level window gets
/// its clicks, WM_DEVICECHANGE (drives plugged in or removed) and "TaskbarCreated" (Explorer restarted: the icon is
/// added again). <see cref="Dispose"/> removes the icon (NIM_DELETE), so no ghost icon stays behind.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const int WmTray = 0x8000 + 1;
    private const int WmDeviceChange = 0x0219;
    private const int WmClose = 0x0010;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;
    private const int NinSelect = 0x0400;
    private const int NinKeySelect = 0x0401;
    private const uint NimAdd = 0, NimModify = 1, NimDelete = 2, NimSetVersion = 4;
    private const uint NifMessage = 1, NifIcon = 2, NifTip = 4, NifInfo = 0x10, NifShowTip = 0x80;
    private const uint NiifInfo = 1, NiifRespectQuietTime = 0x80;
    private const uint Id = 1;

    private readonly HwndSource _source;
    private readonly uint _taskbarCreated;
    private readonly DispatcherTimer _clickTimer;
    private readonly string _tip;
    private IntPtr _icon;
    private bool _disposed;

    public TrayIcon(string tip)
    {
        _tip = tip.Length > 127 ? tip[..127] : tip;
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        // WS_POPUP, never shown: a top-level window (unlike a message-only one) also receives broadcasts.
        _source = new HwndSource(new HwndSourceParameters("TitanTray") { Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000) });
        _source.AddHook(WndProc);
        _clickTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(GetDoubleClickTime()) };
        _clickTimer.Tick += (_, _) =>
        {
            _clickTimer.Stop();
            Click?.Invoke(this, EventArgs.Empty);
        };
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        Add();
    }

    /// <summary>Single click (after the double-click time has passed without a second click).</summary>
    public event EventHandler? Click;

    public event EventHandler? DoubleClick;

    public event EventHandler? MenuRequested;

    /// <summary>A drive was added or removed (WM_DEVICECHANGE).</summary>
    public event EventHandler? DevicesChanged;

    /// <summary>Someone (an uninstaller, taskkill) asked this window to close: the app should exit.</summary>
    public event EventHandler? CloseRequested;

    public IntPtr Handle => _source.Handle;

    /// <summary>False when Windows has no notification area for this session (then X must exit, never hide).</summary>
    public bool IsAdded { get; private set; }

    /// <summary>True while the shell still knows our icon (NIM_MODIFY succeeds): used by the tests to prove there is no ghost icon.</summary>
    public static bool ShellHasIcon(IntPtr hwnd)
    {
        var d = new NotifyIconData { Size = (uint)Marshal.SizeOf<NotifyIconData>(), Hwnd = hwnd, Id = Id };
        return Shell_NotifyIcon(NimModify, ref d);
    }

    public static bool TaskbarExists() => FindWindow("Shell_TrayWnd", null) != IntPtr.Zero;

    /// <summary>The variant that reads on the current taskbar: light rim on a dark taskbar, anthracite on a light one.</summary>
    public static string IconFile()
    {
        var light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is int v && v == 1;
        return Path.Combine(AppContext.BaseDirectory, "Assets", light ? "tray-light.ico" : "tray-dark.ico");
    }

    public void ShowBalloon(string title, string text)
    {
        if (!IsAdded)
        {
            return;
        }

        var d = Data(NifInfo);
        d.InfoTitle = title.Length > 63 ? title[..63] : title;
        d.Info = text.Length > 255 ? text[..255] : text;
        d.InfoFlags = NiifInfo | NiifRespectQuietTime;
        Shell_NotifyIcon(NimModify, ref d);
    }

    /// <summary>Removes the icon from the notification area now (the hidden window stays until <see cref="Dispose"/>).</summary>
    public void Remove()
    {
        if (IsAdded)
        {
            var d = Data(0);
            Shell_NotifyIcon(NimDelete, ref d);
            IsAdded = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        _clickTimer.Stop();
        Remove();
        if (_icon != IntPtr.Zero)
        {
            DestroyIcon(_icon);
            _icon = IntPtr.Zero;
        }

        _source.RemoveHook(WndProc);
        _source.Dispose();
    }

    private void Add()
    {
        LoadIcon();
        var d = Data(NifMessage | NifIcon | NifTip | NifShowTip);
        IsAdded = Shell_NotifyIcon(NimAdd, ref d);
        if (IsAdded)
        {
            d.TimeoutOrVersion = 4; // NOTIFYICON_VERSION_4: NIN_SELECT, WM_CONTEXTMENU, keyboard support
            Shell_NotifyIcon(NimSetVersion, ref d);
        }
    }

    private void LoadIcon()
    {
        var old = _icon;
        var dpi = GetDpiForWindow(_source.Handle);
        var size = GetSystemMetricsForDpi(49 /* SM_CXSMICON */, dpi > 0 ? dpi : 96u);
        _icon = LoadImage(IntPtr.Zero, IconFile(), 1 /* IMAGE_ICON */, size, size, 0x10 /* LR_LOADFROMFILE */);
        if (old != IntPtr.Zero)
        {
            DestroyIcon(old);
        }
    }

    private void OnPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color && IsAdded)
        {
            _source.Dispatcher.BeginInvoke(() =>
            {
                LoadIcon();
                var d = Data(NifIcon);
                Shell_NotifyIcon(NimModify, ref d);
            });
        }
    }

    private NotifyIconData Data(uint flags) => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyIconData>(),
        Hwnd = _source.Handle,
        Id = Id,
        Flags = flags,
        CallbackMessage = WmTray,
        Icon = _icon,
        Tip = _tip,
        Info = string.Empty,
        InfoTitle = string.Empty,
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmTray)
        {
            switch ((int)((long)lParam & 0xFFFF))
            {
                case NinSelect:
                case NinKeySelect:
                case WmLButtonUp:
                    _clickTimer.Stop();
                    _clickTimer.Start();
                    break;
                case WmLButtonDblClk:
                    _clickTimer.Stop();
                    DoubleClick?.Invoke(this, EventArgs.Empty);
                    break;
                case WmContextMenu:
                case WmRButtonUp:
                    MenuRequested?.Invoke(this, EventArgs.Empty);
                    break;
            }

            handled = true;
        }
        else if (msg == WmDeviceChange)
        {
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (msg == WmClose)
        {
            handled = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        else if (_taskbarCreated != 0 && msg == (int)_taskbarCreated)
        {
            Add();
        }

        return IntPtr.Zero;
    }

#pragma warning disable CA1707, CA1815, SYSLIB1054 // Win32 interop
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public IntPtr Hwnd;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Tip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string Info;
        public uint TimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public IntPtr BalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterWindowMessageW")]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowW")]
    private static extern IntPtr FindWindow(string cls, string? name);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "LoadImageW", SetLastError = true)]
    private static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
#pragma warning restore CA1707, CA1815, SYSLIB1054
}
