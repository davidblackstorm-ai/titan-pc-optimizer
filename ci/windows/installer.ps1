# Builds the Inno Setup installer and tests it on the runner: upgrade from an older build, install,
# smoke test of the installed app, uninstall. Verifies: no autostart entries, no services, clean removal,
# user data preserved. Requires out\publish from build-test.ps1.
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..\..')
$art = if ($env:TITAN_ARTIFACTS) { $env:TITAN_ARTIFACTS } else { Join-Path (Get-Location) 'artifacts' }
New-Item -ItemType Directory -Force -Path $art | Out-Null
$report = [ordered]@{}
function Check([string]$name, [bool]$ok) {
  $report[$name] = $ok
  if ($ok) { Write-Host "OK   $name" } else { Write-Host "FAIL $name"; $report | ConvertTo-Json | Set-Content (Join-Path $art 'installer-test.json'); throw "installer check failed: $name" }
}

$iscc = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
if (-not (Test-Path $iscc)) {
  choco install innosetup -y --no-progress | Out-Host
}
if (-not (Test-Path $iscc)) { throw 'Inno Setup not available' }
$version = (Select-String -Path 'Directory.Build.props' -Pattern '<Version>([^<]+)</Version>').Matches[0].Groups[1].Value

# The other two architectures for the single setup (x64 comes from build-test.ps1). Cross-published on the x64 runner.
Write-Host '::group::publish ARM64 and x86 builds'
foreach ($rid in 'win-arm64', 'win-x86') {
  $out = 'out\publish-' + $rid.Substring(4)
  dotnet publish src\Titan.App -c Release -r $rid --self-contained true -o $out | Out-Host
  if ($LASTEXITCODE -ne 0) { throw "publish $rid failed" }
}
python ci\guide-html.py docs\GUIDA.md out\GUIDA.html
if ($LASTEXITCODE -ne 0) { throw 'guide html failed' }
python ci\guide-html.py docs\GUIDE.md out\GUIDE.html en
if ($LASTEXITCODE -ne 0) { throw 'guide html (en) failed' }
# Installed size of each build, so the wizard shows and checks the real space needed (Inno cannot count files
# picked by architecture).
function DirBytes([string]$d) { (Get-ChildItem $d -Recurse -File | Measure-Object Length -Sum).Sum }
$sizes = @{ x64 = DirBytes 'out\publish'; arm64 = DirBytes 'out\publish-arm64'; x86 = DirBytes 'out\publish-x86' }
Write-Host "installed sizes (bytes): x64=$($sizes.x64) arm64=$($sizes.arm64) x86=$($sizes.x86)"
if (@($sizes.Values | Where-Object { -not $_ -or $_ -lt 20MB }).Count -gt 0) { throw "installed size not measured: $($sizes | Out-String)" }
$sizeDefs = @("/DSizeX64=$($sizes.x64)", "/DSizeArm64=$($sizes.arm64)", "/DSizeX86=$($sizes.x86)")
Write-Host '::endgroup::'

# PE machine type of each build (x64 8664, ARM64 AA64, x86 14C) and the x86 build really running on this x64 PC.
function PeMachine([string]$f) { $b = [IO.File]::ReadAllBytes($f); $pe = [BitConverter]::ToInt32($b, 0x3C); '{0:X}' -f [BitConverter]::ToUInt16($b, $pe + 4) }
$machines = @{ x64 = PeMachine 'out\publish\PcOptimizerProTitan.exe'; arm64 = PeMachine 'out\publish-arm64\PcOptimizerProTitan.exe'; x86 = PeMachine 'out\publish-x86\PcOptimizerProTitan.exe' }
Write-Host "PE machines: x64=$($machines.x64) arm64=$($machines.arm64) x86=$($machines.x86)"
$smoke86 = Join-Path $art 'smoke-x86.json'
$p86 = Start-Process 'out\publish-x86\PcOptimizerProTitan.exe' -ArgumentList '--smoke-test', "`"$smoke86`"" -PassThru
if (-not $p86.WaitForExit(240000)) { $p86.Kill() }
if (Test-Path $smoke86) { Get-Content $smoke86 | Write-Host }

Write-Host "::group::compile installers ($version and test-only 0.9.0)"
& $iscc /Qp "/DAppVersion=$version" @sizeDefs installer\titan.iss
if ($LASTEXITCODE -ne 0) { throw 'ISCC failed' }
& $iscc /Qp '/DAppVersion=0.9.0' '/DOutputDir=..\out\installer-old' @sizeDefs installer\titan.iss
if ($LASTEXITCODE -ne 0) { throw 'ISCC (old) failed' }
Write-Host '::endgroup::'

$setup = 'out\installer\PC_OPTIMIZER_PRO_TITAN_SETUP.exe'
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash
"$hash  PC_OPTIMIZER_PRO_TITAN_SETUP.exe" | Set-Content 'out\installer\PC_OPTIMIZER_PRO_TITAN_SETUP.exe.sha256' -Encoding ascii
$report['sha256'] = $hash
$report['sizeMb'] = [math]::Round((Get-Item $setup).Length / 1MB, 1)
$report['version'] = $version
Write-Host "setup size: $($report['sizeMb']) MB"
Check 'builds-x64-arm64-x86' ($machines.x64 -eq '8664' -and $machines.arm64 -eq 'AA64' -and $machines.x86 -eq '14C')
Check 'x86-build-runs-on-x64' ($p86.ExitCode -eq 0 -and (Get-Content $smoke86 -Raw | ConvertFrom-Json).ok)

$appId = '{6F0B7C52-4E61-4C1B-9D7A-7A3C2E9B1F40}_is1'
$uninstKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$appId"
$dir = Join-Path $env:LOCALAPPDATA 'Programs\VOLT MACHYNE\PC OPTIMIZER PRO TITAN'
$data = Join-Path $env:LOCALAPPDATA 'VoltMachyne\TitanEdition'
$startMenu = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\VOLT MACHYNE'
$desktop = Join-Path ([Environment]::GetFolderPath('Desktop')) 'PC OPTIMIZER PRO TITAN.lnk'

function Snapshot {
  $keys = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run', 'HKCU:\Software\Microsoft\Windows\CurrentVersion\RunOnce',
          'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run', 'HKLM:\Software\Microsoft\Windows\CurrentVersion\RunOnce'
  $run = foreach ($k in $keys) { if (Test-Path $k) { (Get-Item $k).Property | ForEach-Object { "$k|$_" } } }
  $startup = Get-ChildItem ([Environment]::GetFolderPath('Startup')) -ErrorAction SilentlyContinue | ForEach-Object Name
  $tasks = Get-ScheduledTask -ErrorAction SilentlyContinue | ForEach-Object { $_.TaskPath + $_.TaskName }
  [pscustomobject]@{ Run = @($run) + @($startup); Services = @(Get-Service | ForEach-Object Name); Tasks = @($tasks) }
}
function Same($a, $b) { -not (Compare-Object @($a) @($b)) }

function Install([string]$exe, [string]$log) {
  $p = Start-Process $exe -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER', "/LOG=`"$log`"" -PassThru -Wait
  Copy-Item $log $art -ErrorAction SilentlyContinue
  return $p.ExitCode
}

$before = Snapshot

# 1) old version, 2) upgrade in place to the release build
Check 'install-old-exit-0' ((Install 'out\installer-old\PC_OPTIMIZER_PRO_TITAN_SETUP.exe' (Join-Path $env:TEMP 'titan-install-old.log')) -eq 0)
Check 'old-version-registered' ((Get-ItemProperty $uninstKey).DisplayVersion -eq '0.9.0')
Check 'upgrade-exit-0' ((Install $setup (Join-Path $env:TEMP 'titan-upgrade.log')) -eq 0)
Check 'upgrade-version-registered' ((Get-ItemProperty $uninstKey).DisplayVersion -eq $version)
$entries = @(Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' | Where-Object { $_.PSChildName -like '*6F0B7C52*' })
Check 'single-uninstall-entry' ($entries.Count -eq 1)
Check 'publisher-volt-machyne' ((Get-ItemProperty $uninstKey).Publisher -eq 'VOLT MACHYNE')
Check 'installed-exe-present' (Test-Path (Join-Path $dir 'PcOptimizerProTitan.exe'))
Check 'installed-build-matches-this-pc-x64' ((PeMachine (Join-Path $dir 'PcOptimizerProTitan.exe')) -eq '8664')
Check 'guide-html-installed' (Test-Path (Join-Path $dir 'docs\GUIDA.html'))
Check 'guide-installed' (Test-Path (Join-Path $dir 'docs\GUIDA.md'))
Check 'start-menu-shortcut' (Test-Path (Join-Path $startMenu 'PC OPTIMIZER PRO TITAN.lnk'))
Check 'no-desktop-shortcut-by-default' (-not (Test-Path $desktop))

# 3) the installed app starts and passes its read-only smoke test
$smoke = Join-Path $art 'smoke-installed.json'
$p = Start-Process (Join-Path $dir 'PcOptimizerProTitan.exe') -ArgumentList '--smoke-test', "`"$smoke`"" -PassThru
if (-not $p.WaitForExit(240000)) { $p.Kill() }
Check 'installed-app-smoke-ok' ($p.ExitCode -eq 0 -and (Get-Content $smoke -Raw | ConvertFrom-Json).ok)
Check 'user-data-created' (Test-Path $data)
'marker' | Set-Content (Join-Path $data 'keep-me.txt')

$afterInstall = Snapshot
Check 'no-autostart-entry-added' (Same $before.Run $afterInstall.Run)
Check 'no-service-added' (Same $before.Services $afterInstall.Services)
Check 'no-scheduled-task-added' (Same $before.Tasks $afterInstall.Tasks)

$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

# An upgrade never turns "Start with Windows" back on: chosen in setup, switched off later in TITAN, then a silent upgrade.
$log = Join-Path $env:TEMP 'titan-install-autostart.log'
$p = Start-Process $setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER', '/TASKS="autostart"', "/LOG=`"$log`"" -PassThru -Wait
Check 'install-with-autostart-exit-0' ($p.ExitCode -eq 0)
Check 'autostart-chosen-is-written' ($null -ne (Get-ItemProperty $runKey -Name 'PC OPTIMIZER PRO TITAN' -ErrorAction SilentlyContinue))
Remove-ItemProperty -Path $runKey -Name 'PC OPTIMIZER PRO TITAN' -ErrorAction SilentlyContinue # switched off in TITAN
Check 'silent-reinstall-exit-0' ((Install $setup (Join-Path $env:TEMP 'titan-reinstall.log')) -eq 0)
Check 'upgrade-does-not-turn-autostart-back-on' ($null -eq (Get-ItemProperty $runKey -Name 'PC OPTIMIZER PRO TITAN' -ErrorAction SilentlyContinue))
Check 'user-data-kept-over-reinstall' (Test-Path (Join-Path $data 'keep-me.txt'))

# The user turns on "Start with Windows" in TITAN (exactly the value the app writes): the uninstaller must remove it.
New-ItemProperty -Path $runKey -Name 'PC OPTIMIZER PRO TITAN' -Value ('"' + (Join-Path $dir 'PcOptimizerProTitan.exe') + '" --tray') -PropertyType String -Force | Out-Null

# 4) uninstall (as from Windows Settings > Apps)
$un = (Get-ItemProperty $uninstKey).UninstallString.Trim('"')
Start-Process $un -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait
for ($i = 0; $i -lt 60 -and (Test-Path $uninstKey); $i++) { Start-Sleep -Seconds 1 }
for ($i = 0; $i -lt 30 -and (Test-Path $dir); $i++) { Start-Sleep -Seconds 1 }
Check 'uninstall-entry-removed' (-not (Test-Path $uninstKey))
Check 'program-folder-removed' (-not (Test-Path $dir))
Check 'start-menu-removed' (-not (Test-Path $startMenu))
Check 'user-data-preserved' (Test-Path (Join-Path $data 'keep-me.txt'))
$afterUninstall = Snapshot
Check 'no-autostart-after-uninstall' (Same $before.Run $afterUninstall.Run)
Check 'uninstall-removes-start-with-windows' (-not ((Get-ItemProperty $runKey -ErrorAction SilentlyContinue).PSObject.Properties.Name -contains 'PC OPTIMIZER PRO TITAN'))

# 5) "Rimuovi anche i dati e la quarantena": only when asked (silent: /REMOVEDATA=1), never by default (step 4).
Check 'reinstall-for-data-removal' ((Install $setup (Join-Path $env:TEMP 'titan-install-3.log')) -eq 0)
$un = (Get-ItemProperty $uninstKey).UninstallString.Trim('"')
Start-Process $un -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/REMOVEDATA=1' -Wait
for ($i = 0; $i -lt 60 -and (Test-Path $uninstKey); $i++) { Start-Sleep -Seconds 1 }
for ($i = 0; $i -lt 30 -and (Test-Path $data); $i++) { Start-Sleep -Seconds 1 }
Check 'uninstall-removedata-removes-data-and-quarantine' (-not (Test-Path $data))

$report | ConvertTo-Json | Set-Content (Join-Path $art 'installer-test.json')
Copy-Item 'out\installer\PC_OPTIMIZER_PRO_TITAN_SETUP.exe.sha256' $art
Write-Host "SHA-256: $hash"
