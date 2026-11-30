$ErrorActionPreference = 'Stop'

$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }

$root = Split-Path -Parent $PSScriptRoot

# Los ensamblados de referencia bajo obj/Refint pueden quedar desactualizados o
# corruptos tras cambios de codigo. Una compilacion incremental entonces falla con
# CS0246 aunque el codigo sea correcto. Limpiar antes de verificar hace que el
# resultado no dependa del estado previo del directorio de trabajo.
function Remove-BuildArtifacts {
    foreach ($area in @('src', 'tests')) {
        $areaPath = Join-Path $root $area
        if (-not (Test-Path $areaPath)) { continue }
        Get-ChildItem -Path $areaPath -Recurse -Directory -Include bin, obj -ErrorAction SilentlyContinue |
            ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

Write-Host '== Limpieza de artefactos de compilacion =='
Remove-BuildArtifacts

function Invoke-VerificationStep {
    param(
        [Parameter(Mandatory = $true)][string]$Step,
        [Parameter(Mandatory = $true)][string[]]$Arguments
    )

    Write-Host "== $Step =="
    & $dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        Write-Host "ERROR: '$Step' terminó con código de salida $LASTEXITCODE" -ForegroundColor Red
        exit 1
    }
}

Invoke-VerificationStep 'Version de .NET' @('--version')

Invoke-VerificationStep 'Compilacion del nucleo' @(
    'build', (Join-Path $root 'src\Lector.Core\Lector.Core.csproj'), '-v', 'minimal')

Invoke-VerificationStep 'Compilacion de infraestructura' @(
    'build', (Join-Path $root 'src\Lector.Infrastructure\Lector.Infrastructure.csproj'), '-v', 'minimal')

Invoke-VerificationStep 'Compilacion de la consola (CLI)' @(
    'build', (Join-Path $root 'src\Lector.Cli\Lector.Cli.csproj'), '-v', 'minimal')

Invoke-VerificationStep 'Pruebas del nucleo' @(
    'test', (Join-Path $root 'tests\Lector.Core.Tests\Lector.Core.Tests.csproj'), '-v', 'minimal')

Invoke-VerificationStep 'Pruebas de infraestructura' @(
    'test', (Join-Path $root 'tests\Lector.Infrastructure.Tests\Lector.Infrastructure.Tests.csproj'), '-v', 'minimal')

Invoke-VerificationStep 'Pruebas de la consola (CLI)' @(
    'test', (Join-Path $root 'tests\Lector.Cli.Tests\Lector.Cli.Tests.csproj'), '-v', 'minimal')

Invoke-VerificationStep 'Cargas de trabajo instaladas (para compilacion MAUI)' @('workload', 'list')

# ADR-0001:31 prohibe que la UI acceda directamente a Infrastructure. MAUI no se
# compila en este entorno, asi que se comprueba por codigo fuente.
function Assert-LayerBoundaries {
    $viewModels = Join-Path $root 'src\Lector.App\ViewModels'
    if (-not (Test-Path $viewModels)) { return }

    $violations = @()
    foreach ($file in Get-ChildItem -Path $viewModels -Filter '*.cs' -File) {
        $lineNumber = 0
        foreach ($line in Get-Content -LiteralPath $file.FullName) {
            $lineNumber++
            $trimmed = $line.TrimStart()
            if ($trimmed.StartsWith('//')) { continue }
            if ($trimmed -match '^using\s+Lector\.Infrastructure' -or
                $trimmed -match '\b(LocalStore|VoiceManager|DocumentImporter)\b') {
                $violations += "$($file.Name):$lineNumber - $trimmed"
            }
        }
    }

    if ($violations.Count -gt 0) {
        Write-Host 'ERROR: la UI depende directamente de Infrastructure:' -ForegroundColor Red
        foreach ($violation in $violations) { Write-Host "  $violation" -ForegroundColor Red }
        exit 1
    }
    Write-Host 'Limites de capas de la UI: correctos'
}

Write-Host '== Limites de capas de la UI =='
Assert-LayerBoundaries

Write-Host '== Verificacion completada =='
