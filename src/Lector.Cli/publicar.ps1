# Publica el Lector Inteligente (edición de consola) como ejecutable autocontenido.
# Requiere .NET SDK 10.0.404 o superior. El resultado NO necesita .NET instalado.

$ErrorActionPreference = 'Stop'

$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"

$proyecto = Join-Path $PSScriptRoot 'Lector.Cli.csproj'
$salida = Join-Path $env:USERPROFILE 'Desktop\LectorInteligente-Ejecutable'

Write-Host "Publicando en: $salida" -ForegroundColor Cyan

dotnet publish $proyecto `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=false `
    -p:EnableCompressionInSingleFile=false `
    -o $salida

if ($LASTEXITCODE -ne 0) {
    throw "La publicación falló (código $LASTEXITCODE)."
}

Write-Host "Listo. Ejecuta: $salida\Lector.exe" -ForegroundColor Green
