# Real Windows input (SendInput clicks/keys) on the RELEASED v1.0.1, 2 cores / 1 GB, 3 runs; also identifies the
# path-like string found in the uninstaller data file (created on the PC at install time).
param([Parameter(Mandatory)][string]$Setup, [Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Out | Out-Null
Add-Type -Path (Join-Path $PSScriptRoot 'AuditJob.cs')
$p = Start-Process $Setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER' -PassThru -Wait
$dir = Join-Path $env:LOCALAPPDATA 'Programs\VOLT MACHYNE\PC OPTIMIZER PRO TITAN'
$exe = Join-Path $dir 'PcOptimizerProTitan.exe'
$b = [IO.File]::ReadAllBytes("$dir\unins000.dat")
$users = foreach ($t in [Text.Encoding]::ASCII.GetString($b), [Text.Encoding]::Unicode.GetString($b)) { [regex]::Matches($t, '[A-Za-z]:\\Users\\[^\\\x00"]{1,40}') | ForEach-Object Value }
Write-Host "unins000.dat user folders: $(($users | Sort-Object -Unique) -join ' | ')  (runner account: $env:USERNAME)"
# The real-input test (SendInput clicks and keys on the window and the tray panel) is part of --lowend-probe, normally run
# on 1 core. Here it runs on 2 cores / 1 GB, 3 times. The probe really cleans 2 000 fake 3-day-old files in the runner's
# temp folder (to the quarantine), with fresh settings, exactly as ci/windows/perf.ps1 does.
$fail = @()
$settings = Join-Path $env:LOCALAPPDATA 'VoltMachyne\TitanEdition\settings.json'
for ($run = 1; $run -le 3; $run++) {
  $low = Join-Path ([IO.Path]::GetTempPath()) "AuditLowEnd$run"
  $old = (Get-Date).AddDays(-3)
  for ($d = 0; $d -lt 20; $d++) { $dd = "$low\d$d"; New-Item -ItemType Directory -Force $dd | Out-Null; for ($i = 0; $i -lt 100; $i++) { $f = "$dd\t$i.tmp"; [IO.File]::WriteAllBytes($f, [byte[]]::new(2048)); [IO.File]::SetLastWriteTime($f, $old) } }
  Get-ChildItem $low -Directory | ForEach-Object { $_.LastWriteTime = $old }
  Remove-Item $settings -ErrorAction SilentlyContinue
  $job = [AuditJob]::Create(1GB, 3)
  $o = "$Out\lowend-2core-$run.json"
  $procId = [AuditJob]::StartInJob($job, $exe, "--lowend-probe `"$low`" `"$o`"")
  $pp = Get-Process -Id $procId
  if (-not $pp.WaitForExit(900000)) { $pp.Kill() }
  $raw = Get-Content $o -Raw
  $m = [regex]::Match($raw, '(?is)"realInput"\s*:\s*\{\s*"samples"\s*:\s*(\d+)\s*,\s*"p95Ms"\s*:\s*([\d.]+)\s*,\s*"maxMs"\s*:\s*([\d.]+)')
  $ok = [regex]::Match($raw, '"ok"\s*:\s*(true|false)').Groups[1].Value
  Write-Host "RUN $run (2 cores) ok=$ok realInput samples=$($m.Groups[1].Value) p95=$($m.Groups[2].Value) ms max=$($m.Groups[3].Value) ms jobPeak=$([AuditJob]::PeakProcessMb($job)) MB"
  Write-Host "----- lowend json run $run -----"; Write-Host $raw
  if (-not $m.Success -or [double]$m.Groups[2].Value -gt 100 -or [double]$m.Groups[3].Value -gt 250) { $fail += "run$run" }
}
$u = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F0B7C52-4E61-4C1B-9D7A-7A3C2E9B1F40}_is1').UninstallString.Trim('"')
Start-Process $u -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait
if ($fail.Count) { throw "real input over the limits: $($fail -join ', ')" }
