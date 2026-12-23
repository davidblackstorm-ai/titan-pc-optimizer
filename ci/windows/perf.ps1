# Performance proof on the CI runner only (never on a user's PC).
# Simulates a weak PC: the published app is started SUSPENDED, put into a Job Object limited to 2 cores and 1 GB of
# memory, then resumed, so .NET itself sees 2 processors. Then:
#   1. --perf-probe: UI latency during a large analysis and a duplicate search, CPU share, cancellation time.
#   2. --soak (optional, -SoakSeconds > 0): the same work repeated, memory/handles/threads sampled for leaks.
param([int]$SoakSeconds = 0)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..\..')
$art = if ($env:TITAN_ARTIFACTS) { $env:TITAN_ARTIFACTS } else { Join-Path (Get-Location) 'artifacts' }
New-Item -ItemType Directory -Force $art | Out-Null
$exe = (Resolve-Path 'out\publish\PcOptimizerProTitan.exe').Path

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class WeakPc {
  [StructLayout(LayoutKind.Sequential)] struct BASIC { public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags; public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize; public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass, SchedulingClass; }
  [StructLayout(LayoutKind.Sequential)] struct IO { public ulong a, b, c, d, e, f; }
  [StructLayout(LayoutKind.Sequential)] struct EXT { public BASIC Basic; public IO Io; public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed; }
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct STARTUPINFO { public int cb; public string r, d, t; public int x, y, w, h, cx, cy, fill, flags; public short show, cb2; public IntPtr r2, i, o, e; }
  [StructLayout(LayoutKind.Sequential)] struct PI { public IntPtr hProcess, hThread; public int pid, tid; }
  [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a, string n);
  [DllImport("kernel32", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr j, int c, ref EXT i, int l);
  [DllImport("kernel32", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr j, IntPtr p);
  [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateProcess(string app, string cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PI pi);
  [DllImport("kernel32", SetLastError = true)] static extern uint ResumeThread(IntPtr t);
  [DllImport("kernel32", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
  public static IntPtr Job;
  public static int Start(string exe, string args, int cores, long memoryBytes) {
    Job = CreateJobObject(IntPtr.Zero, null);
    var ext = new EXT();
    ext.Basic.LimitFlags = 0x10 | 0x100; // JOB_OBJECT_LIMIT_AFFINITY | JOB_OBJECT_LIMIT_PROCESS_MEMORY
    ext.Basic.Affinity = new UIntPtr((1UL << cores) - 1);
    ext.ProcessMemoryLimit = new UIntPtr((ulong)memoryBytes);
    if (!SetInformationJobObject(Job, 9, ref ext, Marshal.SizeOf(typeof(EXT)))) throw new Exception("job limits " + Marshal.GetLastWin32Error());
    var si = new STARTUPINFO(); si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
    PI pi;
    if (!CreateProcess(exe, "\"" + exe + "\" " + args, IntPtr.Zero, IntPtr.Zero, false, 0x4, IntPtr.Zero, null, ref si, out pi)) throw new Exception("create " + Marshal.GetLastWin32Error());
    if (!AssignProcessToJobObject(Job, pi.hProcess)) throw new Exception("assign " + Marshal.GetLastWin32Error());
    ResumeThread(pi.hThread);
    CloseHandle(pi.hThread); CloseHandle(pi.hProcess);
    return pi.pid;
  }
}
'@

# Fixture: 6 000 small files (half are copies) in 60 folders + 40 files of 16 MB (20 identical pairs).
$fx = Join-Path $env:USERPROFILE 'Documents\TitanPerf'
if (-not (Test-Path $fx)) {
  $rnd = [Random]::new(42)
  for ($d = 0; $d -lt 60; $d++) {
    $dir = Join-Path $fx ("dir{0:D2}" -f $d); New-Item -ItemType Directory -Force $dir | Out-Null
    for ($i = 0; $i -lt 100; $i++) {
      $size = 4096 + $rnd.Next(0, 60000)
      $buf = [byte[]]::new($size); $rnd.NextBytes($buf)
      [IO.File]::WriteAllBytes((Join-Path $dir "f$i.bin"), $buf)
      if ($i % 2 -eq 0) { [IO.File]::WriteAllBytes((Join-Path $dir "f$i-copy.bin"), $buf) }
    }
  }
  $big = Join-Path $fx 'big'; New-Item -ItemType Directory -Force $big | Out-Null
  for ($i = 0; $i -lt 20; $i++) {
    $buf = [byte[]]::new(16MB); $rnd.NextBytes($buf)
    [IO.File]::WriteAllBytes((Join-Path $big "b$i-a.bin"), $buf)
    [IO.File]::WriteAllBytes((Join-Path $big "b$i-b.bin"), $buf)
  }
}
Write-Host "fixture: $((Get-ChildItem $fx -Recurse -File).Count) files"

# Audio plugin library: 5 000 synthetic plugins = copies of a small Windows DLL renamed .vst3 (they are only read, never loaded).
$px = Join-Path $env:USERPROFILE 'Documents\TitanPlugins'
if (-not (Test-Path $px)) {
  New-Item -ItemType Directory -Force $px | Out-Null
  $src = Join-Path $env:WINDIR 'System32\version.dll'
  for ($i = 0; $i -lt 5000; $i++) { Copy-Item $src (Join-Path $px ("P{0:D4}.vst3" -f $i)) }
}
Write-Host "plugin library: $((Get-ChildItem $px -File).Count) files"
Write-Host "runner: $([Environment]::ProcessorCount) logical processors, $([math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB, 1)) GB RAM, $((Get-CimInstance Win32_Processor | Select-Object -First 1).Name)"

function Invoke-Weak([string]$name, [string]$appArgs, [int]$timeoutSec) {
  $out = Join-Path $art "$name.json"
  Remove-Item $out -ErrorAction SilentlyContinue
  $procId = [WeakPc]::Start($exe, "$appArgs `"$out`"", 2, 1GB)
  $p = Get-Process -Id $procId
  if (-not $p.WaitForExit($timeoutSec * 1000)) { $p.Kill(); throw "${name}: timeout" }
  if (-not (Test-Path $out)) { throw "${name}: no result (exit $($p.ExitCode))" }
  Get-Content $out | Write-Host
  $r = Get-Content $out -Raw | ConvertFrom-Json
  if (-not $r.ok) { throw "${name}: $($r.problems -join '; ')" }
  if ($r.cores -ne 2) { throw "${name}: the app saw $($r.cores) cores instead of 2" }
  return $r
}

# "Very low" PC: 1 core and 1.5 GB. Fresh settings (so the automatic profile is chosen from this hardware), real start,
# 20 s idle, then a real cleanup of 2 000 synthetic files 3 days old in the runner's temp folder (to the quarantine).
Write-Host '::group::very low PC (1 core, 1.5 GB)'
$lowFx = Join-Path ([IO.Path]::GetTempPath()) 'TitanLowEnd'
Remove-Item $lowFx -Recurse -Force -ErrorAction SilentlyContinue
$old = (Get-Date).AddDays(-3)
for ($d = 0; $d -lt 20; $d++) {
  $dir = Join-Path $lowFx ("d{0:D2}" -f $d); New-Item -ItemType Directory -Force $dir | Out-Null
  for ($i = 0; $i -lt 100; $i++) { $f = Join-Path $dir "t$i.tmp"; [IO.File]::WriteAllBytes($f, [byte[]]::new(2048)); [IO.File]::SetLastWriteTime($f, $old) }
}
Get-ChildItem $lowFx -Directory | ForEach-Object { $_.LastWriteTime = $old }
$settingsFile = Join-Path $env:LOCALAPPDATA 'VoltMachyne\TitanEdition\settings.json'
if (Test-Path $settingsFile) { Move-Item $settingsFile "$settingsFile.perf-backup" -Force }
$lowOut = Join-Path $art 'lowend-probe.json'
Remove-Item $lowOut -ErrorAction SilentlyContinue
$lowId = [WeakPc]::Start($exe, "--lowend-probe `"$lowFx`" `"$lowOut`"", 1, 1536MB)
$lp = Get-Process -Id $lowId
if (-not $lp.WaitForExit(900000)) { $lp.Kill(); throw 'lowend: timeout' }
Remove-Item $settingsFile -ErrorAction SilentlyContinue
if (Test-Path "$settingsFile.perf-backup") { Move-Item "$settingsFile.perf-backup" $settingsFile -Force }
if (-not (Test-Path $lowOut)) { throw "lowend: no result (exit $($lp.ExitCode))" }
Get-Content $lowOut | Write-Host
$low = Get-Content $lowOut -Raw | ConvertFrom-Json
if (-not $low.ok) { throw "lowend: $($low.problems -join '; ')" }
if ($low.profile -ne 'VeryLow') { throw "lowend: automatic profile $($low.profile) instead of VeryLow on 1 core" }
Write-Host '::endgroup::'

Write-Host '::group::perf probe (2 cores, 1 GB)'
$probe = Invoke-Weak 'perf-probe' "--perf-probe `"$fx`"" 900
if ($probe.cpuSharePercent -gt 26) { throw "probe: CPU share $($probe.cpuSharePercent)% over the Balanced budget (25% + 1% measuring tolerance)" }
if ($probe.priority -ne 'BelowNormal') { throw "probe: process priority $($probe.priority)" }
Write-Host '::endgroup::'

if ($SoakSeconds -gt 0) {
  Write-Host "::group::soak $SoakSeconds s (2 cores, 1 GB)"
  $soak = Invoke-Weak 'soak' "--soak $SoakSeconds `"$fx`"" ($SoakSeconds + 600)
  if ($soak.cpuSharePercent -gt 25) { throw "soak: average CPU $($soak.cpuSharePercent)% over 25%" }
  Write-Host '::endgroup::'
}
