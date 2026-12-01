# Installs ZoneService (TDP keeper, runs as LocalSystem) from a published folder.
# Run from an elevated PowerShell:  .\install-service.ps1 -Source C:\path\to\zoneservice
# The binaries go to Program Files (writable only by admins) - a SYSTEM service must not run from a user-writable folder.
param(
    [Parameter(Mandatory)] [string]$Source,
    [string]$Target = "$env:ProgramFiles\ZoneControl\service",
    [string]$Name = "ZoneControlService"
)
$ErrorActionPreference = "Stop"
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this from an elevated PowerShell."
}
if (Get-Service $Name -ErrorAction SilentlyContinue) { Stop-Service $Name -Force -ErrorAction SilentlyContinue; Start-Sleep 1 }
New-Item -ItemType Directory -Force $Target | Out-Null
Copy-Item (Join-Path $Source "*") $Target -Recurse -Force -Exclude state
$exe = Join-Path $Target "zoneservice.exe"
if (-not (Get-Service $Name -ErrorAction SilentlyContinue)) {
    sc.exe create $Name binPath= "`"$exe`"" start= auto obj= LocalSystem DisplayName= "ZoneControl Service" | Out-Host
}
sc.exe description $Name "ZoneControl: keeps the APU power limit (TDP) chosen in ZonePanel/zonectl; IPC \.\pipe\ZoneControl." | Out-Null
sc.exe failure $Name reset= 86400 actions= restart/5000/restart/5000/""/0 | Out-Null
Start-Service $Name
Get-Service $Name | Format-Table Name, Status, StartType
