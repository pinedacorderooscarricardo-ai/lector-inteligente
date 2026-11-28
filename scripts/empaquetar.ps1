# Crea un zip del codigo fuente SIN bin/ ni obj/.
# Los directorios de compilacion se eliminan antes de comprimir.

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$zip = Join-Path $env:USERPROFILE 'Desktop\LectorInteligente-Codigo.zip'

Write-Host 'Eliminando bin/ y obj/ ...' -ForegroundColor Cyan
Get-ChildItem -LiteralPath $root -Recurse -Directory -Force |
    Where-Object { $_.Name -in @('bin', 'obj') } |
    Remove-Item -Recurse -Force

if (Test-Path -LiteralPath $zip) {
    Remove-Item -LiteralPath $zip -Force
}

Write-Host "Comprimiendo en: $zip" -ForegroundColor Cyan
Get-ChildItem -LiteralPath $root -Force |
    Where-Object { $_.Name -ne '.git' } |
    Compress-Archive -DestinationPath $zip -CompressionLevel Optimal -Force

Write-Host "Listo: $zip" -ForegroundColor Green
