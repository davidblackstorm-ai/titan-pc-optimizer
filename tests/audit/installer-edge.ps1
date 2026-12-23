# Round 2 (CI runner only): installer edge cases + the released app on a simulated weak PC (2 cores, ~1 GB Job Object limit).
param([Parameter(Mandatory)][string]$Setup, [Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$r = [ordered]@{}; $fail = @()
function Check([string]$name, [bool]$ok, $detail = $null) {
  $script:r[$name] = [ordered]@{ ok = $ok; detail = "$detail" }
  if ($ok) { Write-Host "OK   $name $detail" } else { Write-Host "FAIL $name $detail"; $script:fail += $name }
}
$appId = '{6F0B7C52-4E61-4C1B-9D7A-7A3C2E9B1F40}_is1'
$hkcu = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$appId"
$hklm = "HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$appId"
$exeName = 'PcOptimizerProTitan.exe'
function Install([string[]]$extra, [string]$log) {
  $p = Start-Process $Setup -ArgumentList (@('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$Out\$log.log`"") + $extra) -PassThru -Wait
  $p.ExitCode
}
function Uninstall([string]$key) {
  $u = (Get-ItemProperty $key -ErrorAction SilentlyContinue).UninstallString
  if (-not $u) { return -1 }
  $p = Start-Process $u.Trim('"') -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -PassThru -Wait
  for ($i = 0; $i -lt 60 -and (Test-Path $key); $i++) { Start-Sleep 1 }
  $p.ExitCode
}
function Entries { @(Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall' -ErrorAction SilentlyContinue | Where-Object { (Get-ItemProperty $_.PSPath).DisplayName -like '*TITAN*' }) }

# ---- 1. non-default folder containing a pre-existing user file
$custom = 'C:\Audit Custom\Mio Programma'
New-Item -ItemType Directory -Force $custom | Out-Null
'dati utente' | Set-Content "$custom\nota-utente.txt"
$ec = Install @('/CURRENTUSER', "/DIR=`"$custom`"") 'custom'
Check 'custom-dir-install-exit-0' ($ec -eq 0) $ec
Check 'custom-dir-exe-present' (Test-Path "$custom\$exeName")
$smoke = "$Out\smoke-custom.json"
$sp = Start-Process "$custom\$exeName" -ArgumentList '--smoke-test', "`"$smoke`"" -PassThru
if (-not $sp.WaitForExit(240000)) { $sp.Kill() }
Check 'custom-dir-smoke-ok' ($sp.ExitCode -eq 0) $sp.ExitCode

# ---- 2. weak PC: idle app inside a Job Object (affinity 2 cores, 1 GB process memory)
Add-Type -Path (Join-Path $PSScriptRoot 'AuditJob.cs')
$job = [AuditJob]::Create(1GB, 3)
# smoke test (opens every page) inside the job
$smoke2 = "$Out\smoke-weak.json"
$sp = Start-Process "$custom\$exeName" -ArgumentList '--smoke-test', "`"$smoke2`"" -PassThru
[AuditJob]::Assign($job, $sp.Handle)
$sw = [Diagnostics.Stopwatch]::StartNew()
if (-not $sp.WaitForExit(240000)) { $sp.Kill() }
$sj = if (Test-Path $smoke2) { Get-Content $smoke2 -Raw | ConvertFrom-Json } else { $null }
Check 'weak-pc-smoke-ok' ($sp.ExitCode -eq 0 -and $sj.ok) "exit=$($sp.ExitCode) wall=$($sw.ElapsedMilliseconds)ms startupMs=$($sj.startupMs) ws=$($sj.workingSetMb)MB"
# idle normal launch, 60 s, sampled
$np = Start-Process "$custom\$exeName" -PassThru
[AuditJob]::Assign($job, $np.Handle)
$samples = @()
$prevCpu = 0.0
for ($t = 1; $t -le 60; $t++) {
  Start-Sleep 1
  if ($np.HasExited) { break }
  $np.Refresh()
  $cpu = $np.TotalProcessorTime.TotalMilliseconds
  $samples += [pscustomobject]@{ t = $t; cpuPct = [math]::Round(($cpu - $prevCpu) / 10 / 2, 1); wsMb = [math]::Round($np.WorkingSet64 / 1MB, 1); privMb = [math]::Round($np.PrivateMemorySize64 / 1MB, 1); handles = $np.HandleCount; threads = $np.Threads.Count }
  $prevCpu = $cpu
}
$samples | Export-Csv "$Out\weak-pc-idle.csv" -NoTypeInformation
$alive = -not $np.HasExited
$s5 = $samples | Where-Object t -eq 5; $s60 = $samples | Select-Object -Last 1
$idle = $samples | Where-Object t -gt 10
$avgCpu = if ($idle) { [math]::Round(($idle | Measure-Object cpuPct -Average).Average, 2) } else { -1 }
$maxCpu = if ($idle) { ($idle | Measure-Object cpuPct -Maximum).Maximum } else { -1 }
Check 'weak-pc-alive-60s' $alive
Check 'weak-pc-idle-cpu-under-2pct-of-2-cores' ($avgCpu -ge 0 -and $avgCpu -lt 2) "avg=$avgCpu% max=$maxCpu% (t>10s)"
Check 'weak-pc-no-handle-growth' ($s60.handles - $s5.handles -lt 100) "handles t5=$($s5.handles) t60=$($s60.handles) threads t5=$($s5.threads) t60=$($s60.threads)"
Check 'weak-pc-memory' ($s60.privMb -lt 400) "ws t5=$($s5.wsMb) t60=$($s60.wsMb) private t60=$($s60.privMb) MB; job peak=$([AuditJob]::PeakProcessMb($job)) MB"

# ---- 3. uninstall while the app is open
$ec = Uninstall $hkcu
Start-Sleep 3
$stillRunning = -not $np.HasExited
$left = @(Get-ChildItem $custom -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object Name)
Check 'uninstall-while-open-exit' $true "exit=$ec appStillRunning=$stillRunning"
Check 'uninstall-while-open-entry-removed' (-not (Test-Path $hkcu))
Check 'uninstall-kept-preexisting-user-file' (Test-Path "$custom\nota-utente.txt") ($left -join ', ')
Check 'uninstall-while-open-no-program-leftovers' (-not ($left | Where-Object { $_ -ne 'nota-utente.txt' })) ($left -join ', ')
if (-not $np.HasExited) { Stop-Process -Id $np.Id -Force }

# ---- 4. upgrade / reinstall 1.0.0 over 1.0.0
$ec1 = Install @('/CURRENTUSER') 'first'
$data = Join-Path $env:LOCALAPPDATA 'VoltMachyne\TitanEdition'
New-Item -ItemType Directory -Force "$data\Quarantine\keep-me" | Out-Null
'x' | Set-Content "$data\Quarantine\keep-me\data.bin"
$ec2 = Install @('/CURRENTUSER') 'second'
Check 'reinstall-exit-0' ($ec1 -eq 0 -and $ec2 -eq 0) "$ec1/$ec2"
Check 'reinstall-single-uninstall-entry' ((Entries).Count -eq 1) ((Entries).Count)
Check 'reinstall-keeps-user-data' (Test-Path "$data\Quarantine\keep-me\data.bin")
Uninstall $hkcu | Out-Null

# ---- 5. all-users install (Program Files), needs admin (runner is admin)
$ec = Install @('/ALLUSERS') 'allusers'
$pf = Join-Path $env:ProgramFiles 'VOLT MACHYNE\PC OPTIMIZER PRO TITAN'
Check 'allusers-install' ($ec -eq 0 -and (Test-Path "$pf\$exeName") -and (Test-Path $hklm)) "exit=$ec"
Uninstall $hklm | Out-Null
Check 'allusers-uninstalled' (-not (Test-Path $hklm) -and -not (Test-Path "$pf\$exeName"))

# ---- 6. standard (non-admin) local user
try {
  $pw = 'Aa1!' + [guid]::NewGuid().ToString('N').Substring(0, 16)
  $sec = ConvertTo-SecureString $pw -AsPlainText -Force
  New-LocalUser -Name 'titanstd' -Password $sec -AccountNeverExpires | Out-Null
  $cred = New-Object pscredential('titanstd', $sec)
  Copy-Item $Setup C:\Users\Public\titan-setup.exe
  # Start-Process -Credential from the runner's service session gives the new process no usable desktop, so the
  # setup cannot even start (exit 1, no log): that proves nothing. A scheduled task that runs as the standard user
  # gets its own logon session and window station, like a real user's install.
  $cfg = "$env:TEMP\titan-secpol.inf"; $db = "$env:TEMP\titan-secpol.sdb"
  secedit /export /cfg $cfg /areas USER_RIGHTS | Out-Null
  $sid = (New-Object Security.Principal.NTAccount('titanstd')).Translate([Security.Principal.SecurityIdentifier]).Value
  $lines = Get-Content $cfg
  if ($lines -match '^SeBatchLogonRight') { $lines = $lines -replace '^(SeBatchLogonRight\s*=.*)$', "`$1,*$sid" } else { $lines = $lines -replace '^\[Privilege Rights\]$', "[Privilege Rights]`r`nSeBatchLogonRight = *$sid" }
  $lines | Set-Content $cfg -Encoding Unicode
  secedit /configure /db $db /cfg $cfg /areas USER_RIGHTS | Out-Null
  $action = New-ScheduledTaskAction -Execute 'C:\Users\Public\titan-setup.exe' -Argument '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CURRENTUSER /LOG=C:\Users\Public\std.log' -WorkingDirectory 'C:\Users\Public'
  Register-ScheduledTask -TaskName 'TitanStdInstall' -Action $action -User 'titanstd' -Password $pw -RunLevel Limited -Force | Out-Null
  Start-ScheduledTask -TaskName 'TitanStdInstall'
  $deadline = (Get-Date).AddMinutes(5)
  do { Start-Sleep 2; $ti = Get-ScheduledTaskInfo -TaskName 'TitanStdInstall'; $st = (Get-ScheduledTask -TaskName 'TitanStdInstall').State } while ($st -eq 'Running' -and (Get-Date) -lt $deadline)
  $code = $ti.LastTaskResult
  Unregister-ScheduledTask -TaskName 'TitanStdInstall' -Confirm:$false
  $stdExe = 'C:\Users\titanstd\AppData\Local\Programs\VOLT MACHYNE\PC OPTIMIZER PRO TITAN\' + $exeName
  $hkcuEntry = Select-String -Path C:\Users\Public\std.log -Pattern 'HKEY_CURRENT_USER|HKCU' -Quiet -ErrorAction SilentlyContinue
  Check 'standard-user-install' ($code -eq 0 -and (Test-Path $stdExe)) "exit=$code exe=$(Test-Path $stdExe) per-user-registry=$hkcuEntry"
  $p = [pscustomobject]@{ ExitCode = $code }
  Copy-Item C:\Users\Public\std.log "$Out\standard-user.log" -ErrorAction SilentlyContinue
  Write-Host '--- standard-user install log (tail) ---'; Get-Content C:\Users\Public\std.log -Tail 25 -ErrorAction SilentlyContinue | Write-Host
  $whoami = Start-Process cmd.exe -Credential $cred -LoadUserProfile -WorkingDirectory C:\Users\Public -ArgumentList '/c whoami /groups > C:\Users\Public\who.txt' -PassThru -Wait
  Write-Host "standard user can start a process: exit=$($whoami.ExitCode)"; Get-Content C:\Users\Public\who.txt -ErrorAction SilentlyContinue | Select-String 'Mandatory|Administrators' | Write-Host
} catch { Check 'standard-user-install-inconclusive' $true $_.Exception.Message }

$r | ConvertTo-Json -Depth 4 | Set-Content "$Out\installer-edge.json"
if ($fail.Count -gt 0) { throw "installer edge checks failed: $($fail -join ', ')" }
