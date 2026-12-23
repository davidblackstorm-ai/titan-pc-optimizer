# Builds and tests everything that needs Windows. Fails on the first error.
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..\..')
$art = if ($env:TITAN_ARTIFACTS) { $env:TITAN_ARTIFACTS } else { Join-Path (Get-Location) 'artifacts' }
New-Item -ItemType Directory -Force -Path (Join-Path $art 'test-results') | Out-Null

function Invoke-Step([string]$name, [scriptblock]$block) {
  Write-Host "::group::$name"
  & $block
  if ($LASTEXITCODE -ne 0) { throw "$name failed ($LASTEXITCODE)" }
  Write-Host "::endgroup::"
}

$tests = @('tests\Titan.Platform.Windows.Tests', 'tests\Titan.App.UiTests') | Where-Object { Test-Path $_ }
foreach ($t in $tests) {
  $n = Split-Path $t -Leaf
  Invoke-Step "test $n" { dotnet test $t -c Release --logger "trx;LogFileName=$n.trx" --results-directory (Join-Path $art 'test-results') }
}

# Independent audit tests on real NTFS (full disk, network drive, junctions, locks...), then the Recycle Bin ones again
# with the Recycle Bin disabled by policy in HKCU of the runner (restored afterwards).
if (Test-Path 'tests\Titan.Audit.Windows.Tests') {
  Invoke-Step 'test Titan.Audit.Windows.Tests' { dotnet test tests\Titan.Audit.Windows.Tests -c Release --logger "trx;LogFileName=audit-windows.trx" --logger "console;verbosity=normal" --results-directory (Join-Path $art 'test-results') }
  $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'
  New-Item -Force $key | Out-Null
  New-ItemProperty -Path $key -Name NoRecycleFiles -PropertyType DWord -Value 1 -Force | Out-Null
  $env:TITAN_AUDIT_NORECYCLE = '1'
  try {
    Invoke-Step 'test audit without Recycle Bin' { dotnet test tests\Titan.Audit.Windows.Tests -c Release --no-build --filter "FullyQualifiedName~Recycle" --logger "trx;LogFileName=audit-norecycle.trx" --logger "console;verbosity=normal" --results-directory (Join-Path $art 'test-results') }
  } finally {
    Remove-ItemProperty -Path $key -Name NoRecycleFiles -ErrorAction SilentlyContinue
    Remove-Item Env:TITAN_AUDIT_NORECYCLE
  }
  # Round-2 audit tests again inside a simulated weak PC (2 cores, 1 GB Job Object), in a child shell so that only
  # that shell and its test host are limited.
  Invoke-Step 'test audit on a weak PC' { pwsh -NoProfile -File tests\audit\weakpc-tests.ps1 -Out (Join-Path $art 'test-results') }
}

if (Test-Path 'src\Titan.App') {
  # Published outside the artifacts folder: the app itself is not uploaded on every run (artifact storage is limited).
  Invoke-Step 'publish app' { dotnet publish src\Titan.App -c Release -r win-x64 --self-contained true -o out\publish }

  # Smoke test of the real executable: opens every page read-only (Simple mode) and records a performance baseline.
  function Invoke-Smoke([string]$name, [string[]]$appArgs) {
    $file = Join-Path $art "smoke-$name.json"
    $p = Start-Process -FilePath 'out\publish\PcOptimizerProTitan.exe' -ArgumentList ($appArgs + @('--smoke-test', "`"$file`"")) -PassThru
    if (-not $p.WaitForExit(240000)) { $p.Kill(); throw "smoke ${name}: timeout" }
    if (Test-Path $file) { Get-Content $file | Write-Host }
    if ($p.ExitCode -ne 0) { throw "smoke $name failed (exit $($p.ExitCode))" }
    $r = Get-Content $file -Raw | ConvertFrom-Json
    if (-not $r.ok) { throw "smoke $name reported problems" }
    if ($r.workingSetMb -gt 400) { throw "smoke ${name}: memory $($r.workingSetMb) MB over the 400 MB budget (4 GB PCs)" }
    if ($r.metricsTickMs -gt 250) { throw "smoke ${name}: metrics sampling $($r.metricsTickMs) ms over 250 ms" }
    return $r
  }
  Write-Host '::group::smoke tests'
  $real = Invoke-Smoke 'real' @()
  # One interface (no Simple/Advanced): the first start is not in safe mode and has changed nothing (no operation run).
  if ($real.safeMode -or $real.operationsRun -ne 0) { throw "smoke real: first start must be normal and change nothing (safe=$($real.safeMode) ops=$($real.operationsRun))" }
  $demo = Invoke-Smoke 'demo' @('--demo')
  if (-not $demo.demo) { throw 'smoke demo: demo flag missing' }
  Write-Host '::endgroup::'
}

# A few screenshots printed into the log (base64) so they can be reviewed without downloading artifacts.
$shots = Join-Path $art 'screenshots'
foreach ($n in @('dark_it_1366x768_100_overview.png', 'dark_it_1366x768_100_cleaning.png', 'light_en_1366x768_100_overview.png', 'high-contrast_it_1366x768_100_overview.png', 'dark_it_1366x768_150_cleaning.png')) {
  $f = Join-Path $shots $n
  if (Test-Path $f) {
    Write-Host "SCREENSHOT-BEGIN $n"
    Write-Host ([Convert]::ToBase64String([IO.File]::ReadAllBytes($f)))
    Write-Host "SCREENSHOT-END $n"
  }
}
