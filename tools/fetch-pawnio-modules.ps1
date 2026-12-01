# Downloads the signed PawnIO modules (namazso/PawnIO.Modules, LGPL-2.1) and keeps the ones ZoneControl uses
# in native\pawnio\. The PawnIO driver itself is installed separately (https://pawnio.eu).
param(
    [string]$Version = "0.2.12",
    [string]$Sha256 = "09698897ce19b92f1043a2e322cfcf0b1fe823e0b576971b178a65244fb0af9d",
    [string[]]$Modules = @("LpcIO.bin", "RyzenSMU.bin")
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $root "native\pawnio"
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("pawnio-" + [guid]::NewGuid())
New-Item -ItemType Directory -Force $tmp, $dest | Out-Null
try {
    $zip = Join-Path $tmp "modules.zip"
    $url = "https://github.com/namazso/PawnIO.Modules/releases/download/$Version/release_$($Version -replace '\.','_').zip"
    Write-Host "Downloading $url"
    Invoke-WebRequest -UseBasicParsing $url -OutFile $zip
    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($Sha256 -and $hash -ne $Sha256.ToLowerInvariant()) { throw "SHA256 mismatch: $hash" }
    Expand-Archive $zip -DestinationPath (Join-Path $tmp "x") -Force
    foreach ($m in $Modules) { Copy-Item (Join-Path $tmp "x\$m") $dest -Force }
    Copy-Item (Join-Path $tmp "x\COPYING") (Join-Path $dest "COPYING.pawnio-modules.txt") -Force
    "PawnIO.Modules $Version  $url  sha256=$hash" | Set-Content -Encoding utf8 (Join-Path $dest "SOURCE.txt")
    Get-ChildItem $dest | Format-Table Name, Length
} finally {
    Remove-Item -Recurse -Force $tmp
}
