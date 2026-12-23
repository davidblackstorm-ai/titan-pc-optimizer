# Audit of the RELEASED installer (v1.0.0 asset, not a rebuild): hash, signature, clean install, launch,
# network activity, autostart/services/tasks, uninstall, user data kept. Runs only on the CI runner.
param([Parameter(Mandatory)][string]$Setup, [Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$r = [ordered]@{}
$fail = @()
function Check([string]$name, [bool]$ok, $detail = $null) {
  $script:r[$name] = [ordered]@{ ok = $ok; detail = $detail }
  if ($ok) { Write-Host "OK   $name $detail" } else { Write-Host "FAIL $name $detail"; $script:fail += $name }
}

$expected = 'B4E31087475EAA2FD9B2CA96EA52CF950703B88E55161FF831F35BD510807594'
$hash = (Get-FileHash $Setup -Algorithm SHA256).Hash
Check 'sha256-matches-published' ($hash -eq $expected) $hash
$sig = Get-AuthenticodeSignature $Setup
Check 'signature-status-recorded' $true "$($sig.Status)"
Check 'size-mb' $true ([math]::Round((Get-Item $Setup).Length / 1MB, 1))

$appId = '{6F0B7C52-4E61-4C1B-9D7A-7A3C2E9B1F40}_is1'
$uninstKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$appId"
$dir = Join-Path $env:LOCALAPPDATA 'Programs\VOLT MACHYNE\PC OPTIMIZER PRO TITAN'
$data = Join-Path $env:LOCALAPPDATA 'VoltMachyne\TitanEdition'
$exe = Join-Path $dir 'PcOptimizerProTitan.exe'

function Snapshot {
  $keys = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run', 'HKCU:\Software\Microsoft\Windows\CurrentVersion\RunOnce',
          'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run', 'HKLM:\Software\Microsoft\Windows\CurrentVersion\RunOnce',
          'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run'
  $run = foreach ($k in $keys) { if (Test-Path $k) { (Get-Item $k).Property | ForEach-Object { "$k|$_" } } }
  $startup = @([Environment]::GetFolderPath('Startup'), [Environment]::GetFolderPath('CommonStartup')) | ForEach-Object { Get-ChildItem $_ -ErrorAction SilentlyContinue | ForEach-Object FullName }
  $tasks = Get-ScheduledTask -ErrorAction SilentlyContinue | ForEach-Object { $_.TaskPath + $_.TaskName }
  $fw = Get-NetFirewallRule -ErrorAction SilentlyContinue | ForEach-Object Name
  [pscustomobject]@{ Run = @($run) + @($startup); Services = @(Get-Service | ForEach-Object Name); Tasks = @($tasks); Firewall = @($fw) }
}
function Diff($a, $b) { @(Compare-Object @($a) @($b) | ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" }) }

Check 'not-installed-before' (-not (Test-Path $uninstKey))
$before = Snapshot
$p = Start-Process $Setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER', "/LOG=`"$Out\install.log`"" -PassThru -Wait
Check 'install-exit-0' ($p.ExitCode -eq 0) $p.ExitCode
Check 'installed-per-user-in-localappdata' (Test-Path $exe) $exe
$reg = Get-ItemProperty $uninstKey -ErrorAction SilentlyContinue
Check 'registered-version-1.0.0' ($reg.DisplayVersion -eq '1.0.0') $reg.DisplayVersion
$exeSig = Get-AuthenticodeSignature $exe
Check 'app-exe-signature-recorded' $true "$($exeSig.Status)"

# Read-only smoke test of the installed app (opens every page, Simple mode)
$smoke = Join-Path $Out 'smoke-released.json'
$sp = Start-Process $exe -ArgumentList '--smoke-test', "`"$smoke`"" -PassThru
if (-not $sp.WaitForExit(240000)) { $sp.Kill() }
$sj = if (Test-Path $smoke) { Get-Content $smoke -Raw | ConvertFrom-Json } else { $null }
Check 'smoke-test-ok' ($sp.ExitCode -eq 0 -and $sj.ok) "exit=$($sp.ExitCode)"
# 1.0.x reported simpleMode; from 1.1 there is one interface and the check is «nothing was changed at the first start».
Check 'first-start-changes-nothing' (($sj.simpleMode -and -not $sj.modificationsAllowed) -or ($null -ne $sj.operationsRun -and $sj.operationsRun -eq 0 -and -not $sj.safeMode)) "simple=$($sj.simpleMode) modify=$($sj.modificationsAllowed) ops=$($sj.operationsRun)"
if ($sj) { Check 'smoke-metrics' $true "startupMs=$($sj.startupMs) workingSetMb=$($sj.workingSetMb) os=$($sj.os)" }

# Normal launch for 25 s: record every TCP connection / UDP endpoint owned by the app (telemetry check)
$np = Start-Process $exe -PassThru
$tcp = @(); $udp = @()
for ($i = 0; $i -lt 25; $i++) {
  Start-Sleep -Seconds 1
  $tcp += @(Get-NetTCPConnection -OwningProcess $np.Id -ErrorAction SilentlyContinue | ForEach-Object { "$($_.RemoteAddress):$($_.RemotePort) $($_.State)" })
  $udp += @(Get-NetUDPEndpoint -OwningProcess $np.Id -ErrorAction SilentlyContinue | ForEach-Object { "$($_.LocalAddress):$($_.LocalPort)" })
}
$alive = -not $np.HasExited
Check 'app-stays-running-25s' $alive
Stop-Process -Id $np.Id -Force -ErrorAction SilentlyContinue
Check 'no-tcp-connections' ($tcp.Count -eq 0) (($tcp | Sort-Object -Unique) -join ', ')
Check 'no-udp-endpoints' ($udp.Count -eq 0) (($udp | Sort-Object -Unique) -join ', ')

$after = Snapshot
Check 'no-autostart-added' ((Diff $before.Run $after.Run).Count -eq 0) ((Diff $before.Run $after.Run) -join '; ')
Check 'no-service-added' ((Diff $before.Services $after.Services).Count -eq 0) ((Diff $before.Services $after.Services) -join '; ')
Check 'no-scheduled-task-added' ((Diff $before.Tasks $after.Tasks).Count -eq 0) ((Diff $before.Tasks $after.Tasks) -join '; ')
Check 'no-firewall-rule-added' ((Diff $before.Firewall $after.Firewall).Count -eq 0) ((Diff $before.Firewall $after.Firewall) -join '; ')
Check 'user-data-folder-created' (Test-Path $data)

# simulate user data: a quarantined item and a settings file must survive uninstall
New-Item -ItemType Directory -Force (Join-Path $data 'Quarantine\audit-item') | Out-Null
'quarantined' | Set-Content (Join-Path $data 'Quarantine\audit-item\data.bin')
$dataBefore = @(Get-ChildItem $data -Recurse -File | ForEach-Object FullName)

$un = $reg.UninstallString.Trim('"')
Start-Process $un -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait
for ($i = 0; $i -lt 60 -and (Test-Path $uninstKey); $i++) { Start-Sleep -Seconds 1 }
for ($i = 0; $i -lt 30 -and (Test-Path $dir); $i++) { Start-Sleep -Seconds 1 }
Check 'uninstall-entry-removed' (-not (Test-Path $uninstKey))
Check 'program-folder-removed' (-not (Test-Path $dir))
$dataAfter = @(Get-ChildItem $data -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object FullName)
Check 'user-data-kept-after-uninstall' ((Diff $dataBefore $dataAfter).Count -eq 0) "$($dataAfter.Count) files kept in $data"
$final = Snapshot
Check 'no-autostart-after-uninstall' ((Diff $before.Run $final.Run).Count -eq 0)

$r | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $Out 'released-installer.json')
if ($fail.Count -gt 0) { throw "released installer checks failed: $($fail -join ', ')" }
