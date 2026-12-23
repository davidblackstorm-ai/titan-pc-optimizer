# Notification-area mode with the real published app (not the test modes):
#   X (WM_SYSCOMMAND SC_CLOSE, like a click on X) hides TITAN in the tray, the process stays alive;
#   CPU while hidden for 2 minutes stays well under 1%; "--exit" really exits; a second start does not open a
#   second copy; a plain WM_CLOSE (what an uninstaller sends) exits instead of hiding; "--tray" starts hidden.
# If this session has no notification area (no Explorer taskbar), X must exit: that is checked instead.
param([string]$Exe = 'out\publish\PcOptimizerProTitan.exe', [int]$HiddenSeconds = 120)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..\..')
$art = if ($env:TITAN_ARTIFACTS) { $env:TITAN_ARTIFACTS } else { Join-Path (Get-Location) 'artifacts' }
New-Item -ItemType Directory -Force (Join-Path $art 'tray') | Out-Null
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class TrayProbe {
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string n);
}
'@
$r = [ordered]@{}; $fail = @()
function Check([string]$name, [bool]$ok, [string]$detail = '') {
  $script:r[$name] = [ordered]@{ ok = $ok; detail = $detail }
  Write-Host ("{0,-4} {1} {2}" -f ($(if ($ok) { 'OK' } else { 'FAIL' })), $name, $detail)
  if (-not $ok) { $script:fail += $name }
}
function Start-Titan([string[]]$a = @()) {
  $p = if ($a.Count) { Start-Process $Exe -ArgumentList $a -PassThru } else { Start-Process $Exe -PassThru }
  $sw = [Diagnostics.Stopwatch]::StartNew()
  while ($sw.ElapsedMilliseconds -lt 30000 -and $p.MainWindowHandle -eq 0 -and -not $p.HasExited) { Start-Sleep -Milliseconds 250; $p.Refresh() }
  return $p
}
function Wait-Exit($p, [int]$ms) { return $p.WaitForExit($ms) }
function Stop-All { Get-Process PcOptimizerProTitan -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 1 }

$taskbar = [TrayProbe]::FindWindow('Shell_TrayWnd', $null) -ne [IntPtr]::Zero
Write-Host "notification area (Shell_TrayWnd) present: $taskbar"
Stop-All

# 1. X hides (or exits when there is no notification area)
$p = Start-Titan
Start-Sleep 4
$h = $p.MainWindowHandle
Check 'window-opened' ($h -ne 0 -and [TrayProbe]::IsWindowVisible($h)) "hwnd=$h"
[TrayProbe]::PostMessage($h, 0x0112, [IntPtr]0xF060, [IntPtr]::Zero) | Out-Null   # WM_SYSCOMMAND SC_CLOSE = click on X
Start-Sleep 3
if ($taskbar) {
  Check 'x-hides-to-tray' (-not $p.HasExited -and -not [TrayProbe]::IsWindowVisible($h)) "alive=$(-not $p.HasExited)"
} else {
  Check 'x-exits-without-notification-area' ($p.HasExited) "alive=$(-not $p.HasExited)"
}

if (-not $p.HasExited) {
  # 2. CPU while hidden, sampled every second
  $samples = @(); $p.Refresh(); $prev = $p.TotalProcessorTime.TotalMilliseconds
  for ($t = 1; $t -le $HiddenSeconds; $t++) {
    Start-Sleep 1
    if ($p.HasExited) { break }
    $p.Refresh(); $cpu = $p.TotalProcessorTime.TotalMilliseconds
    $samples += [pscustomobject]@{ t = $t; cpuPctOfOneCore = [math]::Round(($cpu - $prev) / 10, 2); wsMb = [math]::Round($p.WorkingSet64 / 1MB, 1); handles = $p.HandleCount }
    $prev = $cpu
  }
  $samples | Export-Csv (Join-Path $art 'tray\hidden-cpu.csv') -NoTypeInformation
  $after = $samples | Where-Object t -gt 10
  $avg = [math]::Round(($after | Measure-Object cpuPctOfOneCore -Average).Average, 3)
  $max = ($after | Measure-Object cpuPctOfOneCore -Maximum).Maximum
  $machine = [math]::Round($avg / [Environment]::ProcessorCount, 3)
  Check 'hidden-cpu-under-1pct' ($avg -lt 1.0) "avg=$avg% of one core ($machine% of the PC, $([Environment]::ProcessorCount) cores) max=$max% over $($after.Count) s"
  Check 'hidden-no-handle-growth' (($samples[-1].handles - $samples[10].handles) -lt 50) "handles $($samples[10].handles) -> $($samples[-1].handles)"

  # 3. A second start shows the running copy instead of opening another
  $p2 = Start-Process $Exe -PassThru
  $second = $p2.WaitForExit(15000)
  Start-Sleep 2
  Check 'second-start-reuses-running-copy' ($second -and -not $p.HasExited -and [TrayProbe]::IsWindowVisible($h)) "secondExited=$second visible=$([TrayProbe]::IsWindowVisible($h))"

  # 4. Exit really exits
  $x = Start-Process $Exe -ArgumentList '--exit' -PassThru
  $x.WaitForExit(15000) | Out-Null
  $gone = Wait-Exit $p 15000
  Check 'exit-really-exits' $gone "exitCode=$(if ($gone) { $p.ExitCode })"
}
Stop-All

# 5. A plain WM_CLOSE (uninstaller, taskkill) always exits, even with "close to tray"
$p = Start-Titan
Start-Sleep 3
[TrayProbe]::PostMessage($p.MainWindowHandle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
Check 'plain-wm-close-exits' (Wait-Exit $p 15000)
Stop-All

# 6. --tray (Start with Windows) starts hidden in the notification area
if ($taskbar) {
  $p = Start-Process $Exe -ArgumentList '--tray' -PassThru
  Start-Sleep 6; $p.Refresh()
  $visible = $p.MainWindowHandle -ne 0 -and [TrayProbe]::IsWindowVisible($p.MainWindowHandle)
  Check 'tray-start-is-hidden' (-not $p.HasExited -and -not $visible) "alive=$(-not $p.HasExited) visible=$visible"
  Start-Process $Exe -ArgumentList '--exit' -Wait
  Check 'tray-start-exits' (Wait-Exit $p 15000)
}
Stop-All

# 7. The app never adds "Start with Windows" by itself
$run = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue
Check 'no-autostart-added-by-the-app' (-not ($run.PSObject.Properties.Name -contains 'PC OPTIMIZER PRO TITAN'))

$r | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $art 'tray\tray.json')
if ($fail.Count -gt 0) { throw "tray checks failed: $($fail -join ', ')" }
