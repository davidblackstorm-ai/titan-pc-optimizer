using VoltMachyne.Titan.Core.Operations;

namespace VoltMachyne.Titan.Presentation.Services;

/// <summary>
/// The plans being carried out right now. Closing TITAN (tray «Esci», X, the uninstaller's exit request, Windows logging off)
/// first asks them to stop and waits: a transactional plan is rolled back whole, never killed between two moves.
/// </summary>
public sealed class RunningOperations
{
    private readonly object _gate = new();
    private int _count;
    private CancellationTokenSource _stop = new();
    private TaskCompletionSource _idle = Completed();

    public bool Any
    {
        get
        {
            lock (_gate)
            {
                return _count > 0;
            }
        }
    }

    public bool Stopping => _stop.IsCancellationRequested;

    /// <summary>Runs one plan with the executor, tracked, and stopped when TITAN is closing.</summary>
    public OperationReport Execute(OperationExecutor executor, OperationPlan plan, Confirmation confirmation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(executor);
        CancellationToken stop;
        lock (_gate)
        {
            if (_count++ == 0)
            {
                _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            stop = _stop.Token;
        }

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stop);
            return executor.Execute(plan, confirmation, linked.Token);
        }
        finally
        {
            lock (_gate)
            {
                if (--_count == 0)
                {
                    _idle.TrySetResult();
                }
            }
        }
    }

    /// <summary>
    /// Runs other work that writes files (a backup, a restore) tracked the same way: closing TITAN asks it to stop through
    /// the token and waits for it, so it can remove its own unfinished file instead of being cut off mid-write.
    /// </summary>
    public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        CancellationToken stop;
        lock (_gate)
        {
            if (_count++ == 0)
            {
                _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            stop = _stop.Token;
        }

        try
        {
            return await Task.Run(() => work(stop), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (--_count == 0)
                {
                    _idle.TrySetResult();
                }
            }
        }
    }

    /// <summary>
    /// TITAN goes on after all (a Windows sign-out that the user cancelled): new plans, backups and restores may run again.
    /// Those already stopped stay stopped (rolled back as their plan says).
    /// </summary>
    public void Resume()
    {
        lock (_gate)
        {
            if (_stop.IsCancellationRequested)
            {
                _stop = new CancellationTokenSource();
            }
        }
    }

    /// <summary>Asks every running plan to stop (each rolls back as its plan says) and waits up to <paramref name="limit"/>.</summary>
    public bool StopAndWait(TimeSpan limit)
    {
        Task idle;
        lock (_gate)
        {
            _stop.Cancel();
            idle = _idle.Task;
        }

        return idle.Wait(limit);
    }

    /// <inheritdoc cref="StopAndWait"/>
    public async Task<bool> StopAndWaitAsync(TimeSpan limit)
    {
        Task idle;
        lock (_gate)
        {
            _stop.Cancel();
            idle = _idle.Task;
        }

        return await Task.WhenAny(idle, Task.Delay(limit)).ConfigureAwait(false) == idle;
    }

    private static TaskCompletionSource Completed()
    {
        var t = new TaskCompletionSource();
        t.SetResult();
        return t;
    }
}

/// <summary>Starting official tools without blocking the window (a UAC prompt can wait for minutes).</summary>
public static class ToolLauncherExtensions
{
    /// <summary>Runs <see cref="VoltMachyne.Titan.Core.Utilities.IToolLauncher.Launch"/> on a background thread.</summary>
    public static Task<bool> LaunchOffUiAsync(this VoltMachyne.Titan.Core.Utilities.IToolLauncher tools, VoltMachyne.Titan.Core.Utilities.ToolCommand command)
    {
        ArgumentNullException.ThrowIfNull(tools);
        return Task.Run(() => tools.Launch(command));
    }
}
