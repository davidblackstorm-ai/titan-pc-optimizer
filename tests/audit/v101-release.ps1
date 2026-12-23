# Audit of the RELEASED v1.0.1 setup (CI runner only, never a real PC): hash, upgrade from the released 1.0.0 with
# user data, network silence, perf probe with real Windows input on 2 cores / 1 GB (twice), hidden tray CPU on 2 cores
# while a disk is plugged in and out, uninstall keeping data.
# -ExpectedVersion: the version of -Setup (1.0.1 for the release; a candidate build passes its own).
param([Parameter(Mandatory)][string]$Setup, [string]$Setup100 = '', [Parameter(Mandatory)][string]$Out, [string]$ExpectedVersion = '1.0.1', [string]$ExpectedSha256 = '')
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$r = [ordered]@{}; $fail = @()
function Check([string]$name, [bool]$ok, $detail = $null) {
  $script:r[$name] = [ordered]@{ ok = $ok; detail = "$detail" }
  if ($ok) { Write-Host "OK   $name $detail" } else { Write-Host "FAIL $name $detail"; $script:fail += $name }
}
Add-Type -Path (Join-Path $PSScriptRoot 'AuditJob.cs')
$expected = 'DCDB4CF953A8AC6C010C7E336A93DEC16D47C32D25629716DE2C4269490A64D0'
$hash = (Get-FileHash $Setup -Algorithm SHA256).Hash
if ($ExpectedSha256) {
  # A candidate build is not published: it is checked against the hash its own build wrote next to it.
  Check 'sha256-matches-candidate-build' ($hash -eq $ExpectedSha256) $hash
} else {
  Check 'sha256-matches-published' ($hash -eq $expected) $hash
}
Check 'signature' $true (Get-AuthenticodeSignature $Setup).Status
Check 'size-mb' $true ([math]::Round((Get-Item $Setup).Length / 1MB, 1))
$appId = '{6F0B7C52-4E61-4C1B-9D7A-7A3C2E9B1F40}_is1'
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$appId"
$dir = Join-Path $env:LOCALAPPDATA 'Programs\VOLT MACHYNE\PC OPTIMIZER PRO TITAN'
$data = Join-Path $env:LOCALAPPDATA 'VoltMachyne\TitanEdition'
$exe = Join-Path $dir 'PcOptimizerProTitan.exe'
function Install($s, $log) { (Start-Process $s -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER', "/LOG=`"$Out\$log.log`"" -PassThru -Wait).ExitCode }
function RunKeys { foreach ($k in 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run', 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run') { if (Test-Path $k) { (Get-Item $k).Property | ForEach-Object { "$k|$_" } } } }
$runBefore = @(RunKeys); $svcBefore = @(Get-Service | ForEach-Object Name); $taskBefore = @(Get-ScheduledTask | ForEach-Object { $_.TaskPath + $_.TaskName })

# ---- upgrade from the released 1.0.0, with user data (a quarantined file with its index, settings).
# Without a published 1.0.0 (releases removed in the project clean-up) this part is SKIPPED, never reported as passed:
# the setup is installed fresh instead. The upgrade from an older build stays covered by ci/windows/installer.ps1.
if (-not $Setup100 -or -not (Test-Path $Setup100)) {
  Write-Host "SKIP upgrade-from-1.0.0 (no published 1.0.0 setup)"
  $r['upgrade-from-1.0.0'] = [ordered]@{ ok = $null; detail = 'skipped: no published 1.0.0 setup' }
  $e1 = Install $Setup 'upgrade-101'
  $reg = Get-ItemProperty $key
  $entries = @(Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' | Where-Object { (Get-ItemProperty $_.PSPath).DisplayName -like '*TITAN*' })
  Check 'fresh-install-exit-0' ($e1 -eq 0) $e1
  Check "fresh-install-version-$ExpectedVersion" ($reg.DisplayVersion -eq $ExpectedVersion) $reg.DisplayVersion
  Check 'fresh-install-single-entry' ($entries.Count -eq 1) $entries.Count
  # the same user data the upgrade path creates, so «uninstall keeps the quarantine» is checked for real
  New-Item -ItemType Directory -Force "$data\Quarantine\audit-item" | Out-Null
  'quarantined before the uninstall' | Set-Content "$data\Quarantine\audit-item\data.bin"
} else {
$e0 = Install $Setup100 'install-100'
Check 'v100-installed' ($e0 -eq 0 -and (Get-ItemProperty $key).DisplayVersion -eq '1.0.0') "exit=$e0"
$sp = Start-Process $exe -ArgumentList '--smoke-test', "`"$Out\smoke-100.json`"" -PassThru; if (-not $sp.WaitForExit(240000)) { $sp.Kill() }
New-Item -ItemType Directory -Force "$data\Quarantine\audit-item" | Out-Null
'quarantined by 1.0.0' | Set-Content "$data\Quarantine\audit-item\data.bin"
$dataBefore = @(Get-ChildItem $data -Recurse -File | ForEach-Object { $_.FullName + '|' + (Get-FileHash $_.FullName).Hash })
$e1 = Install $Setup 'upgrade-101'
$reg = Get-ItemProperty $key
$entries = @(Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' | Where-Object { (Get-ItemProperty $_.PSPath).DisplayName -like '*TITAN*' })
Check 'upgrade-exit-0' ($e1 -eq 0) $e1
Check "upgrade-version-$ExpectedVersion" ($reg.DisplayVersion -eq $ExpectedVersion) $reg.DisplayVersion
Check 'upgrade-single-entry' ($entries.Count -eq 1) $entries.Count
$dataAfter = @(Get-ChildItem $data -Recurse -File | ForEach-Object { $_.FullName + '|' + (Get-FileHash $_.FullName).Hash })
$lost = @($dataBefore | Where-Object { $dataAfter -notcontains $_ })
Check 'upgrade-keeps-every-user-file-unchanged' ($lost.Count -eq 0) ("lost/changed: " + ($lost -join ', '))
}
$log = Get-Content "$Out\upgrade-101.log" -Raw
Check 'install-log-arch' $true (([regex]::Matches($log, '(?im)^.*(64-bit mode|Architecture|processor).*$') | Select-Object -First 3 | ForEach-Object { $_.Value.Trim() }) -join ' / ')
$pe = [IO.File]::ReadAllBytes($exe); $o = [BitConverter]::ToInt32($pe, 0x3C); $m = [BitConverter]::ToUInt16($pe, $o + 4)
Check 'installed-exe-is-x64-on-x64' ($m -eq 0x8664) ('machine=0x{0:X4}' -f $m)
$sp = Start-Process $exe -ArgumentList '--smoke-test', "`"$Out\smoke-101.json`"" -PassThru; if (-not $sp.WaitForExit(240000)) { $sp.Kill() }
$sj = Get-Content "$Out\smoke-101.json" -Raw -ErrorAction SilentlyContinue | ConvertFrom-Json
Check 'smoke-101-ok' ($sp.ExitCode -eq 0 -and $sj.ok) "exit=$($sp.ExitCode) simple=$($sj.simpleMode) modify=$($sj.modificationsAllowed) startupMs=$($sj.startupMs) ws=$($sj.workingSetMb)"

# ---- privacy: personal e-mail addresses or real user folders inside the installed files (ASCII and UTF-16)
# The allowlisted demo names end where a path character ends (not at \b): in a .NET string heap the next string's
# length byte, read as UTF-16, is a letter-like character glued to «Demo», which \b would not count as an end.
$pat = '[A-Za-z0-9._%+-]{2,}@(gmail|googlemail|hotmail|outlook|live|yahoo|libero|icloud|tiscali|alice|virgilio)\.[a-z]{2,3}|[A-Za-z]:\\Users\\(?!(runneradmin|Public|Default|mario|luigi|Demo)(?![A-Za-z0-9._-])|\.\.\.|<)[A-Za-z0-9._ -]{2,}'
$hits = @{}
$allowed = 0
# The installing user's own profile, long and 8.3 short form (see the allowlist below).
$ownProfiles = @($env:USERPROFILE, (New-Object -ComObject Scripting.FileSystemObject).GetFolder($env:USERPROFILE).ShortPath) | Where-Object { $_ } | Select-Object -Unique
foreach ($f in Get-ChildItem $dir -Recurse -File) {
  $b = [IO.File]::ReadAllBytes($f.FullName)
  foreach ($t in [Text.Encoding]::ASCII.GetString($b), [Text.Encoding]::Unicode.GetString($b)) {
    foreach ($m in [regex]::Matches($t, $pat, 'IgnoreCase')) {
      $v = $m.Value
      # Allowlisted, with the reason: unins000.dat is Inno Setup's uninstall log. Inno writes it ON THE PC WHERE
      # TITAN IS INSTALLED, at install time, and it must list the paths it created there — so it holds the
      # installing user's own profile folder (here the runner's, long or 8.3 short form; the pattern stops at the
      # "~" of a short name, so the match can be the start of it). It is not shipped in
      # the setup and never leaves that PC. Any OTHER user folder, or any e-mail, in it is still a failure.
      if ($f.Name -ieq 'unins000.dat' -and $v -notmatch '@' -and ($ownProfiles | Where-Object { $v.StartsWith($_, [StringComparison]::OrdinalIgnoreCase) -or ($v.Length -gt 11 -and $_.StartsWith($v.TrimEnd(), [StringComparison]::OrdinalIgnoreCase)) })) { $allowed++; continue }
      $hits["$($f.Name): $($v.Substring(0,[Math]::Min(3,$v.Length)))***"] = 1
    }
  }
}
Check 'installed-files-no-personal-email-or-user-folder' ($hits.Count -eq 0) ((@($hits.Keys | Select-Object -First 15) + "allowlisted own-profile paths in unins000.dat: $allowed") -join ', ')

# ---- network silence, 30 s normal start
$np = Start-Process $exe -PassThru
$tcp = @(); $udp = @()
for ($i = 0; $i -lt 30; $i++) { Start-Sleep 1; $tcp += @(Get-NetTCPConnection -OwningProcess $np.Id -ErrorAction SilentlyContinue | ForEach-Object { "$($_.RemoteAddress):$($_.RemotePort)" }); $udp += @(Get-NetUDPEndpoint -OwningProcess $np.Id -ErrorAction SilentlyContinue | ForEach-Object { "$($_.LocalAddress):$($_.LocalPort)" }) }
Check 'no-network-30s' ($tcp.Count -eq 0 -and $udp.Count -eq 0) ((@($tcp) + @($udp) | Sort-Object -Unique) -join ', ')
Start-Process $exe -ArgumentList '--exit' -Wait -ErrorAction SilentlyContinue
Start-Sleep 3; if (-not $np.HasExited) { Stop-Process -Id $np.Id -Force }

# ---- real Windows input (SendInput clicks and keys), 2 cores / 1 GB, twice. The real-input measurement is part of
# --lowend-probe (not --perf-probe, which this script first read by mistake: see docs/AUDIT-v1.0.1.md and
# tests/audit/probe-only.ps1, whose method this now follows). Same limits: p95 <= 100 ms, max <= 250 ms.
$settings = Join-Path $env:LOCALAPPDATA 'VoltMachyne\TitanEdition\settings.json'
$settingsBak = "$settings.auditbak"
if (Test-Path $settings) { Copy-Item $settings $settingsBak -Force }
for ($run = 1; $run -le 2; $run++) {
  $low = Join-Path ([IO.Path]::GetTempPath()) "AuditV101LowEnd$run"
  $old = (Get-Date).AddDays(-3)
  for ($d = 0; $d -lt 20; $d++) { $dd = "$low\d$d"; New-Item -ItemType Directory -Force $dd | Out-Null; for ($i = 0; $i -lt 100; $i++) { $f = "$dd\t$i.tmp"; [IO.File]::WriteAllBytes($f, [byte[]]::new(2048)); [IO.File]::SetLastWriteTime($f, $old) } }
  Get-ChildItem $low -Directory | ForEach-Object { $_.LastWriteTime = $old }
  Remove-Item $settings -ErrorAction SilentlyContinue
  $job = [AuditJob]::Create(1GB, 3)
  $o = "$Out\lowend-2core-$run.json"
  $procId = [AuditJob]::StartInJob($job, $exe, "--lowend-probe `"$low`" `"$o`"")
  $p = Get-Process -Id $procId
  if (-not $p.WaitForExit(900000)) { $p.Kill() }
  $rawJ = Get-Content $o -Raw -ErrorAction SilentlyContinue
  $m = [regex]::Match([string]$rawJ, '(?is)"realInput"\s*:\s*\{\s*"samples"\s*:\s*(\d+)\s*,\s*"p95Ms"\s*:\s*([\d.]+)\s*,\s*"maxMs"\s*:\s*([\d.]+)')
  $n = $m.Groups[1].Value; $p95 = $m.Groups[2].Value; $max = $m.Groups[3].Value
  Write-Host "lowend-probe $run (2 cores): realInput samples=$n p95=$p95 ms max=$max ms"
  Check "real-input-2core-run$run-p95<=100-max<=250" ($m.Success -and [int]$n -ge 20 -and [double]$p95 -le 100 -and [double]$max -le 250) "n=$n p95=$p95 max=$max jobPeak=$([AuditJob]::PeakProcessMb($job))MB"
}
Remove-Item $settings -ErrorAction SilentlyContinue
if (Test-Path $settingsBak) { Move-Item $settingsBak $settings -Force }

# ---- hidden in the notification area, 2 cores: CPU over 60 s while a 16 MB virtual disk is plugged in and out
$job = [AuditJob]::Create(1GB, 3)
$procId = [AuditJob]::StartInJob($job, $exe, '--tray')
$tp = Get-Process -Id $procId
Start-Sleep 10
$tp.Refresh(); $c0 = $tp.TotalProcessorTime.TotalMilliseconds; $sw = [Diagnostics.Stopwatch]::StartNew()
$vhd = "$env:RUNNER_TEMP\plug.vhdx"
"create vdisk file=`"$vhd`" maximum=16 type=expandable`nselect vdisk file=`"$vhd`"`nattach vdisk`ncreate partition primary`nformat fs=ntfs quick label=PLUG`nassign letter=P" | Set-Content "$env:RUNNER_TEMP\plug.txt" -Encoding ascii
"select vdisk file=`"$vhd`"`ndetach vdisk" | Set-Content "$env:RUNNER_TEMP\unplug.txt" -Encoding ascii
Start-Sleep 15; diskpart /s "$env:RUNNER_TEMP\plug.txt" | Out-Null; $plugged = Test-Path 'P:\'
Start-Sleep 15; diskpart /s "$env:RUNNER_TEMP\unplug.txt" | Out-Null
"select vdisk file=`"$vhd`"`nattach vdisk" | Set-Content "$env:RUNNER_TEMP\replug.txt" -Encoding ascii
Start-Sleep 15; diskpart /s "$env:RUNNER_TEMP\replug.txt" | Out-Null
Start-Sleep 15
$tp.Refresh(); $alive = -not $tp.HasExited
$cpu = if ($alive) { [math]::Round(($tp.TotalProcessorTime.TotalMilliseconds - $c0) / $sw.Elapsed.TotalMilliseconds / 2 * 100, 3) } else { -1 }
Check 'tray-hidden-alive-during-plug-unplug' $alive "vhdPlugged=$plugged"
Check 'tray-hidden-cpu-under-1pct-of-2-cores' ($cpu -ge 0 -and $cpu -lt 1) "cpu=$cpu% over $([int]$sw.Elapsed.TotalSeconds)s ws=$([math]::Round($tp.WorkingSet64/1MB,1))MB handles=$($tp.HandleCount) threads=$($tp.Threads.Count)"
Start-Process $exe -ArgumentList '--exit' -Wait -ErrorAction SilentlyContinue
Start-Sleep 3; if (-not $tp.HasExited) { Stop-Process -Id $tp.Id -Force }

# ---- autostart/services/tasks unchanged, uninstall keeps data
Check 'no-autostart-added' ((Compare-Object $runBefore @(RunKeys)) -eq $null) ((Compare-Object $runBefore @(RunKeys) | ForEach-Object InputObject) -join ', ')
Check 'no-service-added' ((Compare-Object $svcBefore @(Get-Service | ForEach-Object Name)) -eq $null)
Check 'no-task-added' ((Compare-Object $taskBefore @(Get-ScheduledTask | ForEach-Object { $_.TaskPath + $_.TaskName })) -eq $null)
$u = (Get-ItemProperty $key).UninstallString.Trim('"')
$ue = (Start-Process $u -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -PassThru -Wait).ExitCode
for ($i = 0; $i -lt 60 -and (Test-Path $key); $i++) { Start-Sleep 1 }
for ($i = 0; $i -lt 30 -and (Test-Path $exe); $i++) { Start-Sleep 1 }
Check 'uninstall-ok' ($ue -eq 0 -and -not (Test-Path $key) -and -not (Test-Path $exe)) "exit=$ue"
Check 'uninstall-keeps-quarantine' (Test-Path "$data\Quarantine\audit-item\data.bin")
Check 'uninstall-removes-autostart' ((Compare-Object $runBefore @(RunKeys)) -eq $null)
$r | ConvertTo-Json -Depth 4 | Set-Content "$Out\v101-release.json"
if ($fail.Count -gt 0) { throw "v1.0.1 release checks failed: $($fail -join ', ')" }
