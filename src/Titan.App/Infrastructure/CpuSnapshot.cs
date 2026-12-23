using System.Runtime.InteropServices;
using System.Text;

namespace VoltMachyne.Titan.App.Infrastructure;

/// <summary>
/// CI diagnostics only: one read of every process's and thread's CPU time (NtQuerySystemInformation, the data Task
/// Manager shows), so a late answer of the window can be explained: which program had the processor, and what the
/// window's thread was waiting for. Read-only; used only by the performance probe while the window is late.
/// </summary>
internal static class CpuSnapshot
{
    private const int SystemProcessInformation = 5;
    private const int ProcessEntrySize = 256; // SYSTEM_PROCESS_INFORMATION, 64-bit
    private const int ThreadEntrySize = 80;   // SYSTEM_THREAD_INFORMATION, 64-bit

    internal sealed record ThreadTimes(long Cpu, int Priority, int State, int WaitReason);

    internal sealed record Snap(Dictionary<long, (string Name, long Cpu)> Processes, Dictionary<long, ThreadTimes> OwnThreads);

    public static Snap? Take()
    {
        if (IntPtr.Size != 8)
        {
            return null;
        }

        var size = 1 << 20;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                var st = NtQuerySystemInformation(SystemProcessInformation, buf, size, out var needed);
                if (st == unchecked((int)0xC0000004))
                {
                    size = Math.Max(size * 2, needed + 65536);
                    continue;
                }

                return st != 0 ? null : Parse(buf);
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        return null;
    }

    private static Snap Parse(IntPtr buf)
    {
        var own = Environment.ProcessId;
        var procs = new Dictionary<long, (string, long)>();
        var threads = new Dictionary<long, ThreadTimes>();
        var p = buf;
        while (true)
        {
            var next = Marshal.ReadInt32(p, 0);
            var count = Marshal.ReadInt32(p, 4);
            var user = Marshal.ReadInt64(p, 40);
            var kernel = Marshal.ReadInt64(p, 48);
            var nameLen = (ushort)Marshal.ReadInt16(p, 56);
            var namePtr = Marshal.ReadIntPtr(p, 64);
            var pid = Marshal.ReadIntPtr(p, 80).ToInt64();
            var name = pid == 0 ? "Idle" : namePtr == IntPtr.Zero ? "System" : Marshal.PtrToStringUni(namePtr, nameLen / 2) ?? "?";
            procs[pid] = (name, user + kernel);
            if (pid == own)
            {
                for (var i = 0; i < count; i++)
                {
                    var t = p + ProcessEntrySize + (i * ThreadEntrySize);
                    var tid = Marshal.ReadIntPtr(t, 48).ToInt64();
                    threads[tid] = new ThreadTimes(Marshal.ReadInt64(t, 0) + Marshal.ReadInt64(t, 8), Marshal.ReadInt32(t, 56), Marshal.ReadInt32(t, 68), Marshal.ReadInt32(t, 72));
                }
            }

            if (next == 0)
            {
                break;
            }

            p += next;
        }

        return new Snap(procs, threads);
    }

    /// <summary>A short text: the programs that used the most CPU between the two reads, then TITAN's busy threads.</summary>
    public static string Explain(Snap? a, Snap? b, long uiThreadId)
    {
        if (a is null || b is null)
        {
            return "no snapshot";
        }

        var sb = new StringBuilder();
        var top = b.Processes.Select(kv => (kv.Value.Name, Ms: (kv.Value.Cpu - (a.Processes.TryGetValue(kv.Key, out var o) ? o.Cpu : kv.Value.Cpu)) / 10_000.0))
            .Where(x => x.Ms > 0).OrderByDescending(x => x.Ms).Take(6);
        sb.Append("cpu: ").Append(string.Join(", ", top.Select(x => $"{x.Name} {x.Ms:0}"))).Append(" | titan threads: ");
        var busy = b.OwnThreads.Select(kv => (Id: kv.Key, T: kv.Value, Ms: (kv.Value.Cpu - (a.OwnThreads.TryGetValue(kv.Key, out var o) ? o.Cpu : kv.Value.Cpu)) / 10_000.0))
            .Where(x => x.Ms > 0).OrderByDescending(x => x.Ms).Take(6);
        sb.Append(string.Join(", ", busy.Select(x => $"{(x.Id == uiThreadId ? "ui" : x.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))} {x.Ms:0} p{x.T.Priority}")));
        if (a.OwnThreads.TryGetValue(uiThreadId, out var ua))
        {
            sb.Append($" | ui at start: state {ua.State} wait {ua.WaitReason} p{ua.Priority}");
        }

        return sb.ToString();
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returnLength);
}
