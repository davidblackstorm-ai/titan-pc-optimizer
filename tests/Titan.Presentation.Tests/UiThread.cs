using System.Collections.Concurrent;

namespace VoltMachyne.Titan.Presentation.Tests;

/// <summary>
/// Runs a test on one thread with a single-threaded <see cref="SynchronizationContext"/>, like the WPF window thread:
/// every continuation of the view models (and of the work they start without waiting) runs there, one at a time.
/// Without it, xUnit runs continuations on pool threads at the same time, which never happens in the app.
/// After the test's own task ends, the queue is drained until it stays empty for a moment, so work the test started
/// in the background finishes before the next test changes shared state (such as the language).
/// </summary>
internal static class UiThread
{
    public static Task RunAsync(Func<Task> test)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var ctx = new Context();
            SynchronizationContext.SetSynchronizationContext(ctx);
            Task t;
            try
            {
                t = test();
            }
            catch (Exception ex)
            {
                t = Task.FromException(ex);
            }

            ctx.Pump(t);
            if (t.IsFaulted)
            {
                done.SetException(t.Exception!.InnerExceptions);
            }
            else if (t.IsCanceled)
            {
                done.SetCanceled();
            }
            else
            {
                done.SetResult();
            }
        })
        { IsBackground = true, Name = "test-ui" };
        thread.Start();
        return done.Task;
    }

    private sealed class Context : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback, object?)> _queue = [];

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

        public void Pump(Task test)
        {
            var limit = DateTime.UtcNow.AddMinutes(2);
            var idleSince = DateTime.MinValue;
            while (DateTime.UtcNow < limit)
            {
                if (_queue.TryTake(out var item, 50))
                {
                    item.Item1(item.Item2);
                    idleSince = DateTime.MinValue;
                    continue;
                }

                if (!test.IsCompleted)
                {
                    continue;
                }

                if (idleSince == DateTime.MinValue)
                {
                    idleSince = DateTime.UtcNow;
                }
                else if (DateTime.UtcNow - idleSince > TimeSpan.FromMilliseconds(300))
                {
                    return;
                }
            }
        }
    }
}
