# Downloads the official RyzenAdj Windows library (FlyGoat/RyzenAdj, LGPL-3.0) into native\ryzenadj\.
# The zip also contains WinRing0x64.dll/.sys (OpenLibSys, BSD-style) and inpoutx64.dll that libryzenadj loads.
# Binaries are NOT committed; zonectl.csproj copies them next to zonectl.exe on build/publish.
param(
    [string]$Version = "v0.19.0",
    [string]$Sha256 = "d5c3c35f97df02572ff94f4b493fa7fcd46f8359126f1ab82616e973f963dae6"  # libryzenadj-win64.zip of v0.19.0
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $root "native\ryzenadj"
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("ryzenadj-" + [guid]::NewGuid())
New-Item -ItemType Directory -Force $tmp, $dest | Out-Null
try {
    $zip = Join-Path $tmp "libryzenadj-win64.zip"
    $url = "https://github.com/FlyGoat/RyzenAdj/releases/download/$Version/libryzenadj-win64.zip"
    Write-Host "Downloading $url"
    Invoke-WebRequest -UseBasicParsing $url -OutFile $zip
    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($Sha256 -and $hash -ne $Sha256.ToLowerInvariant()) { throw "SHA256 mismatch: $hash" }
    Expand-Archive $zip -DestinationPath (Join-Path $tmp "x") -Force
    Get-ChildItem (Join-Path $tmp "x") -Recurse -Include *.dll, *.sys, *.h | Copy-Item -Destination $dest -Force
    Invoke-WebRequest -UseBasicParsing "https://raw.githubusercontent.com/FlyGoat/RyzenAdj/$Version/LICENSE" -OutFile (Join-Path $dest "LICENSE.ryzenadj.txt")
    "RyzenAdj $Version  $url  sha256=$hash" | Set-Content -Encoding utf8 (Join-Path $dest "SOURCE.txt")
    Get-ChildItem $dest | Format-Table Name, Length
} finally {
    Remove-Item -Recurse -Force $tmp
}
