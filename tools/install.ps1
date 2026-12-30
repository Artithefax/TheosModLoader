<#
  Installiert TheosModLoader (aus .\dist) und Unity Doorstop in den Spielordner.
  Aufruf:  powershell -ExecutionPolicy Bypass -File tools\install.ps1
  Optional:
    -GamePath    Spielordner
    -DoorstopZip Pfad zu einem bereits heruntergeladenen Doorstop-Zip (sonst Download von GitHub)
    -NoExampleMod  HelloMod nicht mitinstallieren
#>
param(
    [string]$GamePath = "C:\Program Files (x86)\Steam\steamapps\common\TCG Card Shop Simulator",
    [string]$DoorstopZip = "",
    [switch]$NoExampleMod
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root "dist"

if (-not (Test-Path (Join-Path $GamePath "Card Shop Simulator.exe"))) {
    throw "Spiel nicht gefunden in: $GamePath"
}
if (-not (Test-Path (Join-Path $dist "ShopLoader\core\ShopLoader.Bootstrap.dll"))) {
    throw "Kein Paket in $dist. Zuerst tools\build.ps1 ausfuehren."
}
if (Get-Process "Card Shop Simulator" -ErrorAction SilentlyContinue) {
    throw "Bitte zuerst das Spiel beenden."
}
if (Test-Path (Join-Path $GamePath "BepInEx\core\BepInEx.Preloader.dll")) {
    Write-Host "BepInEx gefunden: Es wird ab jetzt von ShopLoader mitgestartet (Abschalten: Datei ShopLoader\bepinex.disabled anlegen)."
}

# 1. Doorstop besorgen
$tmp = Join-Path $env:TEMP "shoploader_doorstop"
if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
New-Item -ItemType Directory $tmp | Out-Null
if ($DoorstopZip -eq "") {
    Write-Host "Lade Unity Doorstop von GitHub ..."
    $release = Invoke-RestMethod "https://api.github.com/repos/NeighTools/UnityDoorstop/releases/latest" -Headers @{ "User-Agent" = "ShopLoader-Installer" }
    $asset = $release.assets | Where-Object { $_.name -match "win" -and $_.name -match "release" -and $_.name -like "*.zip" } | Select-Object -First 1
    if (-not $asset) { throw "Kein Windows-Release von Doorstop gefunden. Zip manuell laden und mit -DoorstopZip angeben." }
    $DoorstopZip = Join-Path $tmp $asset.name
    Invoke-WebRequest $asset.browser_download_url -OutFile $DoorstopZip -UseBasicParsing
    Write-Host "Doorstop $($release.tag_name)"
}
Expand-Archive $DoorstopZip -DestinationPath (Join-Path $tmp "x") -Force
$winhttp = Get-ChildItem (Join-Path $tmp "x") -Recurse -Filter "winhttp.dll" | Where-Object { $_.FullName -match "x64" } | Select-Object -First 1
if (-not $winhttp) { throw "winhttp.dll (x64) nicht im Doorstop-Zip gefunden." }

# 2. Dateien kopieren
Copy-Item $winhttp.FullName (Join-Path $GamePath "winhttp.dll") -Force
@"
# ShopLoader - Konfiguration fuer Unity Doorstop
[General]
enabled=true
target_assembly=ShopLoader\core\ShopLoader.Bootstrap.dll
redirect_output_log=false
boot_config_override=
ignore_disable_switch=false

[UnityMono]
dll_search_path_override=
debug_enabled=false
debug_address=127.0.0.1:10000
debug_suspend=false
"@ | Set-Content -Path (Join-Path $GamePath "doorstop_config.ini") -Encoding ASCII

$coreTarget = Join-Path $GamePath "ShopLoader\core"
# Alte Dateien entfernen (0Harmony.dll lag frueher direkt in core\)
if (Test-Path $coreTarget) { Remove-Item $coreTarget -Recurse -Force }
New-Item -ItemType Directory -Force $coreTarget | Out-Null
Copy-Item (Join-Path $dist "ShopLoader\core\*") $coreTarget -Recurse -Force
# Altes 0Harmony.dll direkt in core\ (aus 0.2/0.3) darf nicht bleiben, es gehoert nach core\lib
$oldHarmony = Join-Path $coreTarget "0Harmony.dll"
if ((Test-Path $oldHarmony) -and (Test-Path (Join-Path $coreTarget "lib\0Harmony.dll"))) { Remove-Item $oldHarmony -Force }
New-Item -ItemType Directory -Force (Join-Path $GamePath "Mods") | Out-Null
if (-not $NoExampleMod) {
    Copy-Item (Join-Path $dist "Mods\*") (Join-Path $GamePath "Mods") -Recurse -Force
}

Write-Host ""
Write-Host "TheosModLoader ist installiert." -ForegroundColor Green
Write-Host "Spiel starten. Unten links erscheint kurz 'TheosModLoader ...', F8 zeigt die Modliste."
Write-Host "Log: $GamePath\ShopLoader\logs\latest.log"
