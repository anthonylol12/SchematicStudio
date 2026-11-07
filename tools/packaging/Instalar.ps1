# Instala Schematic Studio para el usuario actual (sin permisos de administrador):
# copia el programa a %LOCALAPPDATA%\Programs\SchematicStudio y crea un acceso directo en el menú Inicio.
# Para desinstalar: ejecuta este script con -Desinstalar (tus proyectos y ajustes no se borran).
param([switch]$Desinstalar)
$ErrorActionPreference = 'Stop'
$destino = Join-Path $env:LOCALAPPDATA 'Programs\SchematicStudio'
$acceso = Join-Path ([Environment]::GetFolderPath('Programs')) 'Schematic Studio.lnk'

if ($Desinstalar) {
    if (Test-Path $acceso) { Remove-Item $acceso }
    if (Test-Path $destino) { Remove-Item $destino -Recurse }
    Write-Host 'Schematic Studio se ha desinstalado. Tus ajustes siguen en %APPDATA%\SchematicStudio.'
    return
}

$origen = Join-Path $PSScriptRoot 'SchematicStudio.exe'
if (-not (Test-Path $origen)) { throw "No se encuentra SchematicStudio.exe junto a este script." }
New-Item -ItemType Directory -Force $destino | Out-Null
Copy-Item $origen $destino -Force
$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut($acceso)
$lnk.TargetPath = Join-Path $destino 'SchematicStudio.exe'
$lnk.WorkingDirectory = $destino
$lnk.Description = 'Visor, editor y conversor de construcciones de Minecraft'
$lnk.Save()
Write-Host "Instalado en $destino. Búscalo en el menú Inicio como «Schematic Studio»."
