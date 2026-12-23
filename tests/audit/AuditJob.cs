using System; using System.Runtime.InteropServices;
public static class AuditJob {
  [StructLayout(LayoutKind.Sequential)] struct BASIC { public long a; public long b; public uint LimitFlags; public UIntPtr MinWS; public UIntPtr MaxWS; public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass; public uint SchedulingClass; }
  [StructLayout(LayoutKind.Sequential)] struct IOC { public ulong a, b, c, d, e, f; }
  [StructLayout(LayoutKind.Sequential)] struct EXT { public BASIC Basic; public IOC Io; public UIntPtr ProcessMemoryLimit; public UIntPtr JobMemoryLimit; public UIntPtr PeakProcessMemoryUsed; public UIntPtr PeakJobMemoryUsed; }
  [DllImport("kernel32", SetLastError = true)] static extern IntPtr CreateJobObject(IntPtr a, string n);
  [DllImport("kernel32", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr j, int c, ref EXT i, int l);
  [DllImport("kernel32", SetLastError = true)] static extern bool QueryInformationJobObject(IntPtr j, int c, ref EXT i, int l, IntPtr r);
  [DllImport("kernel32", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr j, IntPtr p);
  public static IntPtr Create(long memBytes, ulong affinity) {
    var j = CreateJobObject(IntPtr.Zero, null);
    var e = new EXT(); e.Basic.LimitFlags = 0x100 | 0x10; // PROCESS_MEMORY | AFFINITY
    e.ProcessMemoryLimit = (UIntPtr)(ulong)memBytes; e.Basic.Affinity = (UIntPtr)affinity;
    if (!SetInformationJobObject(j, 9, ref e, Marshal.SizeOf(e))) throw new Exception("SetInformationJobObject " + Marshal.GetLastWin32Error());
    return j;
  }
  public static void Assign(IntPtr j, IntPtr p) { if (!AssignProcessToJobObject(j, p)) throw new Exception("Assign " + Marshal.GetLastWin32Error()); }
  public static long PeakProcessMb(IntPtr j) { var e = new EXT(); QueryInformationJobObject(j, 9, ref e, Marshal.SizeOf(e), IntPtr.Zero); return (long)(ulong)e.PeakProcessMemoryUsed / 1048576; }
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct SI { public int cb; public string r, d, t; public int x, y, w, h, cx, cy, fa, fl; public short sw, cb2; public IntPtr r2, i, o, e; }
  [StructLayout(LayoutKind.Sequential)] struct PI { public IntPtr hp, ht; public int pid, tid; }
  [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateProcess(string app, string cmd, IntPtr pa, IntPtr ta, bool inh, uint fl, IntPtr env, string dir, ref SI si, out PI pi);
  [DllImport("kernel32")] static extern uint ResumeThread(IntPtr h);
  [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
  /// <summary>Starts a process suspended, puts it in the job, then lets it run (no instant outside the limits).</summary>
  public static int StartInJob(IntPtr j, string exe, string args) {
    var si = new SI(); si.cb = Marshal.SizeOf(typeof(SI)); PI pi;
    if (!CreateProcess(exe, "\"" + exe + "\" " + args, IntPtr.Zero, IntPtr.Zero, false, 0x4, IntPtr.Zero, null, ref si, out pi)) throw new Exception("create " + Marshal.GetLastWin32Error());
    Assign(j, pi.hp); ResumeThread(pi.ht); CloseHandle(pi.ht); CloseHandle(pi.hp); return pi.pid;
  }
}
