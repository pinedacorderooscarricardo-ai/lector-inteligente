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

# DOC-2: los siete proyectos con packages.lock.json se restauran en modo bloqueado.
# Lector.App no tiene lock file (RestorePackagesWithLockFile se anula en Directory.Build.props).
$projectsWithLock = @(
    'src\Lector.Shared\Lector.Shared.csproj',
    'src\Lector.Core\Lector.Core.csproj',
    'src\Lector.Infrastructure\Lector.Infrastructure.csproj',
    'src\Lector.Cli\Lector.Cli.csproj',
    'tests\Lector.Core.Tests\Lector.Core.Tests.csproj',
    'tests\Lector.Infrastructure.Tests\Lector.Infrastructure.Tests.csproj',
    'tests\Lector.Cli.Tests\Lector.Cli.Tests.csproj'
)

# DOC-2: -warnaserror queda preparado pero desactivado mientras persista CS8604 en
# src/Lector.Infrastructure/Adapters/PreferencesStoreAdapter.cs:21 (INF-2).
# Activar la linea siguiente cuando ese archivo este corregido:
# $warningArgs = @('-warnaserror')
$warningArgs = @()
# --locked-mode solo es valido en `dotnet restore`; la restauracion bloqueada ya
# se ejecuta arriba para los siete proyectos con lock file.
$buildArgs = @('-v', 'minimal', '--no-restore') + $warningArgs

Invoke-VerificationStep 'Version de .NET' @('--version')

foreach ($project in $projectsWithLock) {
    $restoreArgs = @('restore', (Join-Path $root $project), '--locked-mode')
    Invoke-VerificationStep "Restauracion bloqueada: $project" $restoreArgs
}

$sharedBuildArgs = @('build', (Join-Path $root 'src\Lector.Shared\Lector.Shared.csproj')) + $buildArgs
Invoke-VerificationStep 'Compilacion de Shared' $sharedBuildArgs

$coreBuildArgs = @('build', (Join-Path $root 'src\Lector.Core\Lector.Core.csproj')) + $buildArgs
Invoke-VerificationStep 'Compilacion del nucleo' $coreBuildArgs

$infraBuildArgs = @('build', (Join-Path $root 'src\Lector.Infrastructure\Lector.Infrastructure.csproj')) + $buildArgs
Invoke-VerificationStep 'Compilacion de infraestructura' $infraBuildArgs

$cliBuildArgs = @('build', (Join-Path $root 'src\Lector.Cli\Lector.Cli.csproj')) + $buildArgs
Invoke-VerificationStep 'Compilacion de la consola (CLI)' $cliBuildArgs

$resultsDir = Join-Path $root 'TestResults'

Invoke-VerificationStep 'Pruebas del nucleo' @(
    'test', (Join-Path $root 'tests\Lector.Core.Tests\Lector.Core.Tests.csproj'),
    '-v', 'minimal', '--results-directory', $resultsDir,
    '--logger', 'trx;LogFileName=Lector.Core.Tests.trx')

Invoke-VerificationStep 'Pruebas de infraestructura' @(
    'test', (Join-Path $root 'tests\Lector.Infrastructure.Tests\Lector.Infrastructure.Tests.csproj'),
    '-v', 'minimal', '--results-directory', $resultsDir,
    '--logger', 'trx;LogFileName=Lector.Infrastructure.Tests.trx')

Invoke-VerificationStep 'Pruebas de la consola (CLI)' @(
    'test', (Join-Path $root 'tests\Lector.Cli.Tests\Lector.Cli.Tests.csproj'),
    '-v', 'minimal', '--results-directory', $resultsDir,
    '--logger', 'trx;LogFileName=Lector.Cli.Tests.trx')

Invoke-VerificationStep 'Cargas de trabajo instaladas (para compilacion MAUI)' @('workload', 'list')

# ADR-0001:31 prohibe que la UI acceda directamente a Infrastructure. MAUI no se
# compila en este entorno, asi que se comprueba por codigo fuente.
# DOC-2: ya no se mira solo ViewModels: se recorre todo src/Lector.App (Views/,
# Speech/, Platforms/, etc.) salvo MauiProgram.cs, composition root legitimo.
function Assert-LayerBoundaries {
    $appRoot = Join-Path $root 'src\Lector.App'
    if (-not (Test-Path $appRoot)) { return }

    $compositionRoots = @('MauiProgram.cs')

    $violations = @()
    foreach ($file in Get-ChildItem -Path $appRoot -Recurse -Filter '*.cs' -File) {
        if ($compositionRoots -contains $file.Name) { continue }

        $relative = $file.FullName.Substring($appRoot.Length + 1)
        $lineNumber = 0
        foreach ($line in Get-Content -LiteralPath $file.FullName) {
            $lineNumber++
            $trimmed = $line.TrimStart()
            if ($trimmed.StartsWith('//')) { continue }
            if ($trimmed -match '^using\s+Lector\.Infrastructure' -or
                $trimmed -match '\b(LocalStore|VoiceManager|DocumentImporter|DocumentImportAdapter|VoiceCatalogAdapter|PreferencesStoreAdapter)\b') {
                $violations += "$($relative):$lineNumber - $trimmed"
            }
        }
    }

    if ($violations.Count -gt 0) {
        Write-Host 'ERROR: la UI depende directamente de Infrastructure:' -ForegroundColor Red
        foreach ($violation in $violations) { Write-Host "  $violation" -ForegroundColor Red }
        exit 1
    }
    Write-Host 'Limites de capas de la UI (ViewModels, Views, Speech y resto de Lector.App): correctos'
}

# CLI-1: los concretos de Infrastructure solo se construyen en Initialize.
# DocumentImportAdapter es el nombre real del adaptador que sustituye a DocumentImporter.
function Assert-CliCompositionRoot {
    $cliRoot = Join-Path $root 'src\Lector.Cli'
    if (-not (Test-Path $cliRoot)) { return }

    $violations = @()
    foreach ($file in Get-ChildItem -Path $cliRoot -Filter '*.cs' -File) {
        $lineNumber = 0
        $inInitialize = $false
        $depth = 0

        foreach ($line in Get-Content -LiteralPath $file.FullName) {
            $lineNumber++
            $trimmed = $line.TrimStart()
            if ($trimmed.StartsWith('//')) { continue }

            # Declaracion del metodo (no la llamada "Initialize();" desde Main).
            if (-not $inInitialize -and $trimmed -match '\bInitialize\s*\([^)]*\)\s*\{?\s*$') {
                $inInitialize = $true
                $depth = 0
                $braceIndex = $line.IndexOf('{')
                if ($braceIndex -ge 0) {
                    foreach ($ch in $line.Substring($braceIndex).ToCharArray()) {
                        if ($ch -eq '{') { $depth++ } elseif ($ch -eq '}') { $depth-- }
                    }
                }
                continue
            }

            if ($inInitialize) {
                # Se ignoran llaves dentro de cadenas y comentarios para cerrar el bloque.
                $codeOnly = [regex]::Replace($line, '"(?:\\.|[^"\\])*"', '""')
                $codeOnly = [regex]::Replace($codeOnly, '//.*$', '')
                foreach ($ch in $codeOnly.ToCharArray()) {
                    if ($ch -eq '{') { $depth++ } elseif ($ch -eq '}') { $depth-- }
                }
                if ($depth -le 0) { $inInitialize = $false }
                continue
            }

            if ($trimmed -match '\bnew\s+(LocalStore|VoiceManager)\b' -or
                $trimmed -match '\b(DocumentImporter|DocumentImportAdapter|VoiceCatalogAdapter|PreferencesStoreAdapter)\b') {
                $violations += "$($file.Name):$lineNumber - $trimmed"
            }
        }
    }

    if ($violations.Count -gt 0) {
        Write-Host 'ERROR: la CLI usa concretos de Infrastructure fuera de Initialize:' -ForegroundColor Red
        foreach ($violation in $violations) { Write-Host "  $violation" -ForegroundColor Red }
        exit 1
    }
    Write-Host 'Limites de capas de la CLI (composition root Initialize): correctos'
}

# LAYER-2: el grafo de proyectos se comprueba ademas por codigo fuente para no
# depender de que MAUI pueda compilarse en este entorno.
function Assert-ProjectReferenceGraph {
    $projectFiles = @(
        'src\Lector.Core\Lector.Core.csproj',
        'src\Lector.Shared\Lector.Shared.csproj'
    )
    $violations = @()

    foreach ($project in $projectFiles) {
        $path = Join-Path $root $project
        if (-not (Test-Path $path)) { continue }

        $lineNumber = 0
        foreach ($line in Get-Content -LiteralPath $path) {
            $lineNumber++
            $trimmed = $line.Trim()
            if ($trimmed.StartsWith('<!--')) { continue }
            if ($trimmed -match '<ProjectReference\s+Include="[^"]*(Lector\.Infrastructure|Lector\.Cli|Lector\.App)') {
                $violations += "$project`:$lineNumber - $trimmed"
            }
        }
    }

    if ($violations.Count -gt 0) {
        Write-Host 'ERROR: Core/Shared referencian una capa superior:' -ForegroundColor Red
        foreach ($violation in $violations) { Write-Host "  $violation" -ForegroundColor Red }
        exit 1
    }
    Write-Host 'Grafo de ProjectReference de Core y Shared: correcto'
}

Write-Host '== Limites de capas de la UI =='
Assert-LayerBoundaries

Write-Host '== Limites de capas de la CLI =='
Assert-CliCompositionRoot

Write-Host '== Grafo de ProjectReference (Core y Shared) =='
Assert-ProjectReferenceGraph

Write-Host '== Verificacion completada =='
