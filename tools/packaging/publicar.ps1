# Genera el paquete para repartir: dist\SchematicStudio-<versión>-win-x64.zip
# (ejecutable único autocontenido + Instalar.ps1 + LEEME.txt). Uso: powershell -File tools\packaging\publicar.ps1
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$csproj = Join-Path $root 'src\SchematicStudio.UI\SchematicStudio.UI.csproj'
$version = ([xml](Get-Content $csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$out = Join-Path $root 'dist\SchematicStudio'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
dotnet publish $csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o $out --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'La publicación ha fallado.' }
Copy-Item (Join-Path $PSScriptRoot 'Instalar.ps1'), (Join-Path $PSScriptRoot 'LEEME.txt') $out
$zip = Join-Path $root "dist\SchematicStudio-$version-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
Write-Host "Paquete listo: $zip ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB)"
