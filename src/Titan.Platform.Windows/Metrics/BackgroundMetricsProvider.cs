using System.Runtime.Versioning;
using VoltMachyne.Titan.Core.SystemInfo;

namespace VoltMachyne.Titan.Platform.Windows.Metrics;

/// <summary>
/// Builds the real metrics provider on a background thread (WMI and performance counters can take a second or more)
/// and answers with an empty, honest sample — every value "not available" — until it is ready. Nothing is invented.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class BackgroundMetricsProvider : ISystemMetricsProvider, IDisposable
{
    private readonly Task<WindowsSystemMetricsProvider> _inner = Task.Run(() => new WindowsSystemMetricsProvider());

    public bool IsReady => _inner.IsCompletedSuccessfully;

    public SystemSnapshot Sample() =>
        _inner.IsCompletedSuccessfully ? _inner.Result.Sample() : new SystemSnapshot { TimestampUtc = DateTimeOffset.UtcNow, LogicalCores = Environment.ProcessorCount };

    public void Dispose()
    {
        if (_inner.IsCompletedSuccessfully)
        {
            _inner.Result.Dispose();
        }
    }
}
