# Removes ZoneService. TDP management is cleared first so the pre-service limit is put back.
param(
    [string]$Target = "$env:ProgramFiles\ZoneControl\service",
    [string]$Name = "ZoneControlService",
    [switch]$KeepData
)
$ErrorActionPreference = "Stop"
$zonectl = "C:\Tools\zonectl\zonectl.exe"
if ((Get-Service $Name -ErrorAction SilentlyContinue).Status -eq "Running" -and (Test-Path $zonectl)) { & $zonectl svc clear }
if (Get-Service $Name -ErrorAction SilentlyContinue) {
    Stop-Service $Name -Force -ErrorAction SilentlyContinue
    sc.exe delete $Name | Out-Host
}
Start-Sleep 1
Remove-Item $Target -Recurse -Force -ErrorAction SilentlyContinue
if (-not $KeepData) { Remove-Item "$env:ProgramData\ZoneControl" -Recurse -Force -ErrorAction SilentlyContinue }
"ZoneService removed."
