# Installs or updates ZoneControl on the ZOTAC ZONE. Run from an ELEVATED PowerShell inside the unpacked folder:
#   powershell -ExecutionPolicy Bypass -File .\install.ps1
# Layout: C:\Tools\zonectl, C:\Tools\zonepanel (user-level tools), C:\Program Files\ZoneControl\service (SYSTEM service).
# Keeps zonepanel.json, profiles.json and state\ (restore data) of an existing install.
param(
    [string]$ToolsDir = "C:\Tools",
    [string]$ServiceDir = "$env:ProgramFiles\ZoneControl\service",
    [switch]$NoAutostart
)
$ErrorActionPreference = "Stop"
$src = $PSScriptRoot
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this from an elevated PowerShell."
}
Get-Content (Join-Path $src "VERSION.txt") -ErrorAction SilentlyContinue

# ---- prerequisites (warn, do not install anything here)
$warn = @()
if (-not (Get-ChildItem "$env:ProgramFiles\dotnet\shared\Microsoft.WindowsDesktop.App" -Directory -ErrorAction SilentlyContinue | Where-Object Name -like "8.*")) {
    $warn += ".NET 8 Desktop Runtime x64 missing: https://dotnet.microsoft.com/download/dotnet/8.0"
}
if (-not (Test-Path "$env:ProgramFiles\PawnIO\PawnIOLib.dll")) { $warn += "PawnIO missing (TDP/fan): https://pawnio.eu" }
if (-not (Get-Service ViGEmBus -ErrorAction SilentlyContinue)) { $warn += "ViGEmBus missing (only needed for gyro aim)" }
if (-not (Get-Service HidHide -ErrorAction SilentlyContinue)) { $warn += "HidHide missing (only needed for gyro aim)" }
$warn | ForEach-Object { Write-Warning $_ }

function Copy-Keep([string]$from, [string]$to, [string[]]$keep) {
    New-Item -ItemType Directory -Force $to | Out-Null
    Get-ChildItem $from | Where-Object { $keep -notcontains $_.Name } | Copy-Item -Destination $to -Recurse -Force
}

# ---- stop running parts
Get-Process zonepanel -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep 1

# ---- user-level tools
Copy-Keep (Join-Path $src "zonectl") (Join-Path $ToolsDir "zonectl") @("state")
Copy-Keep (Join-Path $src "zonepanel") (Join-Path $ToolsDir "zonepanel") @("state", "zonepanel.json", "profiles.json")
"tools  -> $ToolsDir\zonectl, $ToolsDir\zonepanel"

# ---- service (Program Files: a SYSTEM service must not run from a user-writable folder)
$name = "ZoneControlService"
if (Get-Service $name -ErrorAction SilentlyContinue) { Stop-Service $name -Force -ErrorAction SilentlyContinue; Start-Sleep 1 }
Copy-Keep (Join-Path $src "zoneservice") $ServiceDir @("state")
$exe = Join-Path $ServiceDir "zoneservice.exe"
if (-not (Get-Service $name -ErrorAction SilentlyContinue)) {
    sc.exe create $name binPath= "`"$exe`"" start= auto obj= LocalSystem DisplayName= "ZoneControl Service" | Out-Null
}
sc.exe description $name "ZoneControl: TDP, fan, controller hiding for gyro aim; IPC \\.\pipe\ZoneControl." | Out-Null
sc.exe failure $name reset= 86400 actions= restart/5000/restart/5000/""/0 | Out-Null
Start-Service $name
"service -> $ServiceDir ($((Get-Service $name).Status))"

# ---- panel autostart for the current user
$panel = Join-Path $ToolsDir "zonepanel\zonepanel.exe"
if (-not $NoAutostart) {
    Set-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name ZonePanel -Value "`"$panel`" --hidden"
    "autostart -> HKCU Run\ZonePanel"
}

# ---- start the panel only when this is the interactive desktop session (not over SSH)
$console = (Get-CimInstance Win32_Process -Filter "Name='explorer.exe'" | Select-Object -First 1).SessionId
if ($console -eq [Diagnostics.Process]::GetCurrentProcess().SessionId) { Start-Process $panel -ArgumentList "--hidden"; "panel started" }
else { "panel not started (not the desktop session): it starts at next sign-in or run $panel" }
