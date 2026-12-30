<#
  Entfernt TheosModLoader aus dem Spielordner. Der Mods-Ordner bleibt erhalten.
  Aufruf:  powershell -ExecutionPolicy Bypass -File tools\uninstall.ps1
#>
param(
    [string]$GamePath = "C:\Program Files (x86)\Steam\steamapps\common\TCG Card Shop Simulator",
    # Entfernt zusaetzlich Mods\ und ShopLoader\config (Einstellungen, Karten-IDs)
    [switch]$RemoveMods
)
$ErrorActionPreference = "Stop"
foreach ($f in @("winhttp.dll", "doorstop_config.ini", "ShopLoader_bootstrap_error.log")) {
    $p = Join-Path $GamePath $f
    if (Test-Path $p) { Remove-Item $p -Force; Write-Host "Entfernt: $f" }
}
$loader = Join-Path $GamePath "ShopLoader"
foreach ($sub in @("core", "logs")) {
    $p = Join-Path $loader $sub
    if (Test-Path $p) { Remove-Item $p -Recurse -Force; Write-Host "Entfernt: ShopLoader\$sub\" }
}
# ShopLoader\config bleibt: dort stehen Mod-Einstellungen und die Karten-IDs (card_ids.json),
# die Spielstaende mit eigenen Karten brauchen.
if ($RemoveMods) {
    if (Test-Path $loader) { Remove-Item $loader -Recurse -Force; Write-Host "Entfernt: ShopLoader\" }
    $mods = Join-Path $GamePath "Mods"
    if (Test-Path $mods) { Remove-Item $mods -Recurse -Force; Write-Host "Entfernt: Mods\" }
}
Write-Host "TheosModLoader wurde entfernt. Das Spiel startet wieder ohne Mods." -ForegroundColor Green
