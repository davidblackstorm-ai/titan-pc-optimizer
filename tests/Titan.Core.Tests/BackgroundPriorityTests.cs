using VoltMachyne.Titan.Core.Resources;
using Xunit;

namespace VoltMachyne.Titan.Core.Tests;

public sealed class BackgroundPriorityTests
{
    [Fact]
    public void A_thread_with_a_synchronization_context_is_never_lowered()
    {
        // The window's thread has a synchronization context: it must keep its priority.
        var priority = ThreadPriority.Lowest;
        var t = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
            ResourceGovernor.MarkBackgroundThread();
            priority = Thread.CurrentThread.Priority;
        });
        t.Start();
        t.Join();
        Assert.Equal(ThreadPriority.Normal, priority);
    }

    [Fact]
    public void A_work_thread_is_lowered_where_the_platform_allows_it()
    {
        var priority = ThreadPriority.Highest;
        var t = new Thread(() =>
        {
            ResourceGovernor.MarkBackgroundThread();
            ResourceGovernor.MarkBackgroundThread();
            priority = Thread.CurrentThread.Priority;
        });
        t.Start();
        t.Join();
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(ThreadPriority.BelowNormal, priority);
        }
        else
        {
            Assert.True(priority is ThreadPriority.BelowNormal or ThreadPriority.Normal);
        }
    }
}
