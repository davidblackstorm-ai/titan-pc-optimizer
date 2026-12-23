using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace VoltMachyne.Titan.App.UiTests;

/// <summary>One STA thread with one WPF Application for the whole test run (WPF allows a single Application per process).</summary>
internal static class UiThread
{
    private static readonly Lazy<Dispatcher> Instance = new(Start);

    public static void Run(Func<Task> body)
    {
        ExceptionDispatchInfo? error = null;
        App.LastUnhandled = null;
        var op = Instance.Value.InvokeAsync(async () =>
        {
            try
            {
                await body();
            }
            catch (Exception ex)
            {
                error = ExceptionDispatchInfo.Capture(ex);
            }
        });
        op.Task.Unwrap().Wait(TimeSpan.FromMinutes(10));
        error?.Throw();

        // A layout or binding error caught by the dispatcher fails the test with the real exception.
        if (App.LastUnhandled is { } unhandled)
        {
            throw new InvalidOperationException("Unhandled UI exception: " + unhandled.Message, unhandled);
        }
    }

    /// <summary>Lets bindings, templates and layout settle.</summary>
    public static async Task Settle()
    {
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
    }

    private static Dispatcher Start()
    {
        Dispatcher? d = null;
        using var ready = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            Dispatcher.CurrentDispatcher.UnhandledException += (_, e) =>
            {
                App.LastUnhandled ??= e.Exception;
                Console.Error.WriteLine("UI test: unhandled exception: " + e.Exception);
                e.Handled = true;
            };
            d = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "wpf-ui-tests",
        };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        ready.Wait();
        return d!;
    }
}
