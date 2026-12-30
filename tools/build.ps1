<#
  Baut TheosModLoader, legt ein installierbares Paket in .\dist ab und packt daraus
  dist\TheosModLoader-win-x64.zip fuer den GitHub-Release.
  Aufruf (im Projektordner):  powershell -ExecutionPolicy Bypass -File tools\build.ps1
  Optional: -GamePath "X:\...\TCG Card Shop Simulator"
#>
param(
    [string]$GamePath = "C:\Program Files (x86)\Steam\steamapps\common\TCG Card Shop Simulator",
    [string]$Configuration = "Release"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "Das .NET SDK fehlt. Installieren: https://dotnet.microsoft.com/download (Version 8 oder neuer)."
}

dotnet build "$root\ShopLoader.sln" -c $Configuration "-p:GamePath=$GamePath"
if ($LASTEXITCODE -ne 0) { throw "Build fehlgeschlagen" }

$dist = Join-Path $root "dist"
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
$core = New-Item -ItemType Directory -Force (Join-Path $dist "ShopLoader\core")
$coreLib = New-Item -ItemType Directory -Force (Join-Path $dist "ShopLoader\core\lib")
$mods = New-Item -ItemType Directory -Force (Join-Path $dist "Mods\hellomod")

Copy-Item "$root\src\ShopLoader.Bootstrap\bin\$Configuration\ShopLoader.Bootstrap.dll" $core
Copy-Item "$root\src\ShopLoader.Core\bin\$Configuration\ShopLoader.Core.dll" $core
Copy-Item "$root\src\ShopLoader.Core\bin\$Configuration\ShopLoader.API.dll" $core
# 0Harmony in core\lib: so hat ein von BepInEx geladenes Harmony Vorrang
Copy-Item "$root\src\ShopLoader.Core\bin\$Configuration\0Harmony.dll" $coreLib
Copy-Item "$root\examples\HelloMod\bin\$Configuration\HelloMod.dll" $mods
Copy-Item "$root\examples\HelloMod\bin\$Configuration\mod.json" $mods

# Reiner Inhalts-Mod: Ordner 1:1 kopieren
Copy-Item "$root\examples\ExampleCards" (Join-Path $dist "Mods\examplecards") -Recurse

# Manager: eine EXE (bringt .NET mit) + payload\ mit ShopLoader
$env:AVALONIA_TELEMETRY_OPTOUT = "1"
dotnet publish "$root\src\ShopLoader.Manager\ShopLoader.Manager.csproj" -c $Configuration -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:PublishTrimmed=true -p:TrimMode=partial -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none `
    -o (Join-Path $dist "Manager")
if ($LASTEXITCODE -ne 0) { throw "Manager-Build fehlgeschlagen" }
$payload = New-Item -ItemType Directory -Force (Join-Path $dist "Manager\payload\ShopLoader")
Copy-Item (Join-Path $dist "ShopLoader\core") $payload -Recurse -Force

foreach ($f in @("LICENSE", "THIRD-PARTY-NOTICES.txt", "LIESMICH.txt")) { Copy-Item (Join-Path $root $f) (Join-Path $dist "Manager") }

# Release-Paket. Spiel- und Unity-DLLs duerfen nie hinein.
$foreign = Get-ChildItem (Join-Path $dist "Manager") -Recurse -Filter *.dll |
    Where-Object { $_.Name -notlike "ShopLoader.*.dll" -and $_.Name -ne "0Harmony.dll" }
if ($foreign) { throw "Unerwartete DLLs im Release-Paket: $($foreign.Name -join ', ')" }
$zip = Join-Path $dist "TheosModLoader-win-x64.zip"
Compress-Archive -Path (Join-Path $dist "Manager\*") -DestinationPath $zip
Write-Host "Fertig: $dist\Manager\TheosModLoader.exe" -ForegroundColor Green
Write-Host "Release-Datei: $zip (SHA-256 $((Get-FileHash $zip).Hash.ToLower()))"
