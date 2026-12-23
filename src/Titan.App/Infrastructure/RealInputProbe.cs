using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace VoltMachyne.Titan.App.Infrastructure;

/// <summary>
/// CI performance probe only: real input from Windows (SendInput: a mouse click and a key press, as a person would
/// do), sent to the main window and to the notification-area panel while the app idles, scans and cleans. It measures
/// how long the app takes to receive each one. The click goes to an empty spot (the footer of the main window, the
/// padding of the panel) and the key is F15, which no function uses: the test never changes anything in the app.
/// </summary>
internal sealed class RealInputProbe : IDisposable
{
    private const int TimeoutMs = 2000;
    private readonly Dispatcher _d;
    private readonly Window _main;
    private readonly TrayController? _tray;
    private readonly List<Sample> _samples = [];
    private readonly List<long> _switches = [];
    private readonly object _lock = new();
    private long _pendingStamp;
    private Thread? _thread;
    private volatile bool _run;
    private volatile string _phase = "idle";

    internal sealed record Sample(string Phase, string Target, string Kind, double Ms);

    private RealInputProbe(Dispatcher d, Window main, TrayController? tray)
    {
        _d = d;
        _main = main;
        _tray = tray;
    }

    /// <summary>Set up on the window's thread.</summary>
    public static RealInputProbe Create(Dispatcher d, Window main, TrayController? tray)
    {
        var p = new RealInputProbe(d, main, tray);
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => p.Arrived()), true);
        EventManager.RegisterClassHandler(typeof(Window), Keyboard.PreviewKeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key == Key.F15)
            {
                p.Arrived();
            }
        }), true);
        return p;
    }

    public string Phase
    {
        set => _phase = value;
    }

    public bool TrayAvailable => _tray?.Icon.IsAdded == true;

    public IReadOnlyList<Sample> Samples
    {
        get
        {
            lock (_lock)
            {
                return _samples.ToList();
            }
        }
    }

    /// <summary>When the probe moved between the window and the panel (Environment.TickCount64), to compare with slow samples.</summary>
    public IReadOnlyList<long> Switches
    {
        get
        {
            lock (_lock)
            {
                return _switches.ToList();
            }
        }
    }

    public void Start()
    {
        _run = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Titan real-input probe", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Dispose()
    {
        _run = false;
        _thread?.Join(TimeoutMs + 1000);
    }

    private void Arrived()
    {
        var t0 = Interlocked.Exchange(ref _pendingStamp, 0);
        if (t0 != 0)
        {
            Record(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
        }
    }

    private string _target = "main";
    private string _kind = "click";

    private void Record(double ms)
    {
        lock (_lock)
        {
            _samples.Add(new Sample(_phase, _target, _kind, Math.Round(ms, 1)));
        }
    }

    private void Loop()
    {
        var n = 0;
        while (_run)
        {
            var onTray = TrayAvailable && (n / 10) % 2 == 1;
            var target = onTray ? "tray" : "main";
            if (!PrepareTarget(onTray, out var x, out var y))
            {
                Thread.Sleep(200);
                n++;
                continue;
            }

            _target = target;
            // A click first (it also brings the window in front), then the key goes to the window in front.
            _kind = n % 2 == 0 ? "click" : "key";
            if (_kind == "click")
            {
                SetCursorPos(x, y);
            }

            Interlocked.Exchange(ref _pendingStamp, Stopwatch.GetTimestamp());
            if (_kind == "click")
            {
                Send(MouseInput(MouseLeftDown), MouseInput(MouseLeftUp));
            }
            else
            {
                Send(KeyInput(VkF15, 0), KeyInput(VkF15, KeyUp));
            }

            var sw = Stopwatch.StartNew();
            while (Interlocked.Read(ref _pendingStamp) != 0 && sw.ElapsedMilliseconds < TimeoutMs)
            {
                Thread.Sleep(1);
            }

            if (Interlocked.Exchange(ref _pendingStamp, 0) != 0)
            {
                Record(TimeoutMs); // never arrived within 2 s
            }

            n++;
            Thread.Sleep(400);
        }
    }

    private bool _trayShown;
    private int _misses;

    /// <summary>Why the main window could not be targeted, when it could not (for the report).</summary>
    public string? MainMiss { get; private set; }

    /// <summary>Screen point of an empty spot of the target; opens or closes the panel as needed (without waiting for the window's thread).</summary>
    private bool PrepareTarget(bool onTray, out int x, out int y)
    {
        x = y = 0;
        if (onTray != _trayShown || _misses > 0)
        {
            _trayShown = onTray;
            lock (_lock)
            {
                _switches.Add(Environment.TickCount64);
            }

            _d.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                if (onTray)
                {
                    if (_tray?.IsFlyoutOpen == false)
                    {
                        _tray.ToggleFlyout();
                    }
                }
                else
                {
                    _tray?.HideFlyout();
                    _main.Activate();
                }
            }));
            Thread.Sleep(600);
        }

        // Positions are read once per change of target, through the dispatcher (the windows do not move meanwhile).
        Point? p = null;
        var op = _d.BeginInvoke(DispatcherPriority.Normal, new Func<Point?>(() => onTray ? TrayPoint() : MainPoint()));
        if (op.Wait(TimeSpan.FromSeconds(3)) == DispatcherOperationStatus.Completed)
        {
            p = (Point?)op.Result;
        }

        if (p is null)
        {
            _misses++;
            return false;
        }

        x = (int)p.Value.X;
        y = (int)p.Value.Y;
        _misses = 0;
        return true;
    }

    private Point? MainPoint()
    {
        if (!_main.IsVisible || _main.Content is not FrameworkElement root)
        {
            return null;
        }

        var hwnd = new System.Windows.Interop.WindowInteropHelper(_main).Handle;
        // A grid of spots over the window: the first one that is really on screen on this window (not under the
        // taskbar or another window) and that is not a control (button, box, list, scroll bar...) is the target.
        for (var fy = 0.2; fy < 0.95; fy += 0.15)
        {
            for (var fx = 0.3; fx < 0.95; fx += 0.1)
            {
                var local = new Point(root.ActualWidth * fx, root.ActualHeight * fy);
                var screen = root.PointToScreen(local);
                var at = WindowFromPoint(new Pt { X = (int)screen.X, Y = (int)screen.Y });
                if (at == IntPtr.Zero || GetAncestor(at, 2) != hwnd)
                {
                    continue;
                }

                if (root.InputHitTest(local) is DependencyObject hit && IsInert(hit))
                {
                    MainMiss = null;
                    return screen;
                }
            }
        }

        GetWindowRect(hwnd, out var r);
        MainMiss = $"no free spot of the main window on screen (window {r.L},{r.T}-{r.R},{r.B}, state {_main.WindowState})";
        return null;
    }

    /// <summary>True when no element from the hit one up to the window is a control a click could act on.</summary>
    private static bool IsInert(DependencyObject hit)
    {
        for (DependencyObject? e = hit; e is not null; e = e is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(e) : LogicalTreeHelper.GetParent(e))
        {
            if (e is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.Primitives.TextBoxBase or PasswordBox
                or System.Windows.Controls.Primitives.Selector or System.Windows.Controls.Primitives.ScrollBar or System.Windows.Controls.Primitives.Thumb
                or Slider or Expander or System.Windows.Documents.Hyperlink or DataGrid or TreeView or ListBoxItem or MenuItem)
            {
                return false;
            }

            if (e is Window)
            {
                return true;
            }
        }

        return false;
    }

    private Point? TrayPoint()
    {
        if (_tray is null || !_tray.IsFlyoutOpen)
        {
            return null;
        }

        var content = _tray.FlyoutContent;
        return content.IsVisible ? content.PointToScreen(new Point(4, 4)) : null;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if (e is T t)
            {
                yield return t;
            }

            for (var i = VisualTreeHelper.GetChildrenCount(e) - 1; i >= 0; i--)
            {
                stack.Push(VisualTreeHelper.GetChild(e, i));
            }
        }
    }

    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const ushort VkF15 = 0x7E;
    private const uint KeyUp = 0x0002;

    private static void Send(params Input[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());

    private static Input MouseInput(uint flags) => new() { Type = InputMouse, U = new InputUnion { Mouse = new MouseInputData { Flags = flags } } };

    private static Input KeyInput(ushort vk, uint flags) => new() { Type = InputKeyboard, U = new InputUnion { Keyboard = new KeyboardInputData { Vk = vk, Flags = flags } } };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MouseInputData Mouse;
        [FieldOffset(0)]
        public KeyboardInputData Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInputData
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInputData
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Pt
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int L;
        public int T;
        public int R;
        public int B;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Pt p);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect r);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);
}
