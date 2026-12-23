# Disposable fixtures for the audit tests on the CI runner only (never on a user's PC):
# a tiny 16 MB NTFS virtual disk (V:) to fill completely, and a local SMB share mapped as N: (network drive).
$ErrorActionPreference = 'Continue'
$vhd = "$env:RUNNER_TEMP\audit.vhdx"
"create vdisk file=`"$vhd`" maximum=16 type=fixed`nselect vdisk file=`"$vhd`"`nattach vdisk`ncreate partition primary`nformat fs=ntfs quick label=AUDIT`nassign letter=V" | Set-Content "$env:RUNNER_TEMP\dp.txt" -Encoding ascii
diskpart /s "$env:RUNNER_TEMP\dp.txt" | Out-Host
if (Test-Path 'V:\') { "TITAN_AUDIT_VHD=V:" | Add-Content $env:GITHUB_ENV } else { Write-Host '::warning::VHD fixture not available' }
New-Item -ItemType Directory -Force C:\titanaudit\dir | Out-Null
'network file' | Set-Content C:\titanaudit\dir\net.txt
New-SmbShare -Name titanaudit -Path C:\titanaudit -FullAccess Everyone | Out-Null
net use N: \\localhost\titanaudit /persistent:no
if (Test-Path 'N:\dir\net.txt') { "TITAN_AUDIT_NETDRIVE=N:" | Add-Content $env:GITHUB_ENV } else { Write-Host '::warning::network drive fixture not available' }
exit 0
