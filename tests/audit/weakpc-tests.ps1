# Runs the round-2 audit tests (scans, quarantine, metrics) INSIDE a Job Object that simulates a weak PC:
# processor affinity = 2 cores, 1 GB memory per process. Children (dotnet test host) inherit the job.
param([Parameter(Mandatory)][string]$Out)
Add-Type -Path (Join-Path $PSScriptRoot 'AuditJob.cs')
$job = [AuditJob]::Create(1GB, 3)
[AuditJob]::Assign($job, [Diagnostics.Process]::GetCurrentProcess().Handle)
Write-Host "inside weak-PC job: affinity=0x3 (2 cores), process memory limit=1 GB, logical CPUs on runner=$([Environment]::ProcessorCount)"
$env:TITAN_AUDIT_WEAKPC = '1'
dotnet test tests\Titan.Audit.Windows.Tests -c Release --no-build --filter "FullyQualifiedName~AuditWindowsTests2" --logger "trx;LogFileName=audit-weakpc.trx" --logger "console;verbosity=detailed" --results-directory $Out
$code = $LASTEXITCODE
Write-Host "peak process memory inside job: $([AuditJob]::PeakProcessMb($job)) MB"
exit $code
