using System.Collections.Concurrent;
using VoltMachyne.Titan.Core.SystemInfo;

namespace VoltMachyne.Titan.Platform.Windows.Providers;

/// <summary>
/// Every drive letter for the tray selector. Each drive is read with its own time limit: a sleeping network
/// share or a dying USB stick is listed as "not available" instead of freezing the panel.
/// A drive that does not answer keeps at most ONE waiting read: while it is still stuck, later refreshes do not
/// start another one (so threads never pile up every 10 seconds), and the read is released as soon as Windows
/// gives up or the drive answers.
/// </summary>
public sealed class WindowsDriveSource : IDriveSource
{
    /// <summary>At most this many drives may be waiting on a stuck read at the same time.</summary>
    public const int MaxStuckReads = 8;

    private readonly TimeSpan _perDrive;
    private readonly Func<bool, IReadOnlyList<(string Name, string Kind, Func<(string Label, long Total, long Free)?> Read)>> _source;
    private readonly ConcurrentDictionary<string, Task<(string Label, long Total, long Free)?>> _inFlight = new(StringComparer.OrdinalIgnoreCase);

    public WindowsDriveSource(TimeSpan? perDrive = null)
        : this(perDrive, null)
    {
    }

    /// <summary>For tests: the drives and how each is read.</summary>
    internal WindowsDriveSource(TimeSpan? perDrive, Func<bool, IReadOnlyList<(string Name, string Kind, Func<(string Label, long Total, long Free)?> Read)>>? source)
    {
        _perDrive = perDrive ?? TimeSpan.FromSeconds(2);
        _source = source ?? SystemDrives;
    }

    /// <summary>Reads still waiting on a drive that did not answer (for tests and diagnostics).</summary>
    public int StuckReads => _inFlight.Count;

    public IReadOnlyList<DriveEntry> List(bool includeNetwork)
    {
        var list = new List<DriveEntry>();
        IReadOnlyList<(string Name, string Kind, Func<(string Label, long Total, long Free)?> Read)> drives;
        try
        {
            drives = _source(includeNetwork);
        }
        catch (IOException)
        {
            return list;
        }
        catch (UnauthorizedAccessException)
        {
            return list;
        }

        // Every drive is read at the same time, each on its own short-lived thread (never the shared pool, which can
        // be busy), with one deadline. A drive whose previous read is still stuck is not read again.
        var reads = new List<(string Name, string Kind, Task<(string Label, long Total, long Free)?>? Read)>();
        foreach (var (name, kind, read) in drives)
        {
            // A read that has just ended may still be listed for a moment: it is not stuck.
            foreach (var done in _inFlight.Where(kv => kv.Value.IsCompleted).ToList())
            {
                _inFlight.TryRemove(done);
            }

            if (_inFlight.ContainsKey(name) || _inFlight.Count >= MaxStuckReads)
            {
                reads.Add((name, kind, null));
                continue;
            }

            var task = Task.Factory.StartNew(read, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            _inFlight[name] = task;
            var key = name;
            // Released when the read ends, however it ends (answer, error, Windows giving up).
            _ = task.ContinueWith(t => _inFlight.TryRemove(new KeyValuePair<string, Task<(string Label, long Total, long Free)?>>(key, t)), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            reads.Add((name, kind, task));
        }

        var deadline = DateTime.UtcNow + _perDrive;
        foreach (var (name, kind, read) in reads)
        {
            if (read is not null)
            {
                try
                {
                    var left = deadline - DateTime.UtcNow;
                    if (read.Wait(left > TimeSpan.Zero ? left : TimeSpan.Zero) && read.Result is { } v)
                    {
                        list.Add(new DriveEntry(name, v.Label, kind, v.Total, v.Free, true));
                        continue;
                    }
                }
                catch (AggregateException)
                {
                    // unreadable: listed as not available below
                }
            }

            list.Add(new DriveEntry(name, string.Empty, kind, 0, 0, false));
        }

        return list;
    }

    private static IReadOnlyList<(string Name, string Kind, Func<(string Label, long Total, long Free)?> Read)> SystemDrives(bool includeNetwork)
    {
        var result = new List<(string, string, Func<(string Label, long Total, long Free)?>)>();
        foreach (var d in DriveInfo.GetDrives())
        {
            var type = d.DriveType;
            if (type is DriveType.NoRootDirectory or DriveType.Unknown || (type == DriveType.Network && !includeNetwork))
            {
                continue;
            }

            var kind = type switch
            {
                DriveType.Fixed => "fixed",
                DriveType.Removable => "removable",
                DriveType.Network => "network",
                DriveType.CDRom => "optical",
                DriveType.Ram => "ram",
                _ => "other",
            };
            var drive = d;
            result.Add((d.Name, kind, () => drive.IsReady ? (drive.VolumeLabel, drive.TotalSize, drive.AvailableFreeSpace) : null));
        }

        return result;
    }
}
