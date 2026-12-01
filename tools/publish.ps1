# Builds everything into dist\ZoneControl (+ a zip) ready to copy to the ZONE and install with install.ps1.
#   powershell -ExecutionPolicy Bypass -File tools\publish.ps1
param([string]$Configuration = "Release")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root "dist\ZoneControl"

if (-not (Test-Path (Join-Path $root "native\ryzenadj\libryzenadj.dll"))) { & (Join-Path $PSScriptRoot "fetch-ryzenadj.ps1") }
if (-not (Test-Path (Join-Path $root "native\pawnio\RyzenSMU.bin"))) { & (Join-Path $PSScriptRoot "fetch-pawnio-modules.ps1") }

if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
foreach ($p in @(@("zonectl", "zonectl"), @("ZonePanel", "zonepanel"), @("ZoneService", "zoneservice"))) {
    $out = Join-Path $dist $p[1]
    dotnet publish (Join-Path $root "src\$($p[0])") -c $Configuration -o $out --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "publish $($p[0]) failed" }
    Remove-Item (Join-Path $out "state") -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $out "*.json") -Include zonepanel.json, profiles.json -ErrorAction SilentlyContinue
}
Copy-Item (Join-Path $PSScriptRoot "install.ps1"), (Join-Path $PSScriptRoot "uninstall-service.ps1") $dist
Copy-Item (Join-Path $root "LICENSE"), (Join-Path $root "README.md") $dist
$commit = (git -C $root rev-parse --short HEAD) 2>$null
"ZoneControl build $commit $(Get-Date -Format s)" | Set-Content -Encoding utf8 (Join-Path $dist "VERSION.txt")

$zip = Join-Path $root "dist\ZoneControl.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path (Join-Path $dist "*") -DestinationPath $zip
Get-Item $zip | Select-Object FullName, Length | Format-List
