# Guards textuales de capas (los mismos que historically vivían al final de
# verificar.ps1). Extraídos a un script propio para que CI (.github/workflows/
# ci.yml) pueda ejecutarlos sin lanzar la verificación completa local, que
# incluye compilaciones MAUI de varios minutos.
#
# ADR-0001:31 prohibe que la UI acceda directamente a Infrastructure. La app se
# compila en verificar.ps1/CI cuando el entorno tiene workloads/JDK; este guard
# comprueba además por código fuente que ningún archivo fuera del composition
# root dependa de Infrastructure.
[CmdletBinding()]
param([string]$Root = '')

$ErrorActionPreference = 'Stop'

# $PSScriptRoot en el default del parámetro llega vacío en Windows PowerShell
# 5.1 al lanzar con -File; se resuelve aquí, ya dentro del cuerpo.
if (-not $Root) { $Root = Split-Path -Parent $PSScriptRoot }

# DOC-2: ya no se mira solo ViewModels: se recorre todo src/Lector.App (Views/,
# Speech/, Platforms/, etc.) salvo MauiProgram.cs, composition root legitimo.
# Lector.Presentation tambien se comprueba: es una capa de aplicacion pura y no
# puede depender de adaptadores ni de los hosts.
function Assert-LayerBoundaries {
    $sourceRoots = @(
        @{ Path = 'src\Lector.App'; CompositionRoots = @('MauiProgram.cs'); Label = 'UI (Views, Speech y resto de Lector.App)' },
        @{ Path = 'src\Lector.Presentation'; CompositionRoots = @(); Label = 'presentacion (ViewModels)' }
    )

    foreach ($source in $sourceRoots) {
        $projectRoot = Join-Path $Root $source.Path
        if (-not (Test-Path $projectRoot)) { continue }

        $violations = @()
        foreach ($file in Get-ChildItem -Path $projectRoot -Recurse -Filter '*.cs' -File |
            Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }) {
            if ($source.CompositionRoots -contains $file.Name) { continue }

            $relative = $file.FullName.Substring($projectRoot.Length + 1)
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
            Write-Host "ERROR: la $($source.Label) depende directamente de Infrastructure:" -ForegroundColor Red
            foreach ($violation in $violations) { Write-Host "  $violation" -ForegroundColor Red }
            exit 1
        }
        Write-Host "Limites de capas de la $($source.Label): correctos"
    }
}

# CLI-1: los concretos de Infrastructure solo se construyen en Initialize.
# DocumentImportAdapter es el nombre real del adaptador que sustituye a DocumentImporter.
function Assert-CliCompositionRoot {
    $cliRoot = Join-Path $Root 'src\Lector.Cli'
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
        'src\Lector.Shared\Lector.Shared.csproj',
        'src\Lector.Presentation\Lector.Presentation.csproj'
    )
    $violations = @()

    foreach ($project in $projectFiles) {
        $path = Join-Path $Root $project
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
    Write-Host 'Grafo de ProjectReference de Core, Shared y Presentation: correcto'
}

# PRES-1: la capa de presentacion es net10.0 pura. No puede declarar paquetes
# MAUI ni usar sus tipos: portapapeles, selector de archivos y despacho de hilo
# entran por Lector.Presentation.Platform y se implementan en Lector.App.
function Assert-PresentationPurity {
    $presentationRoot = Join-Path $Root 'src\Lector.Presentation'
    if (-not (Test-Path $presentationRoot)) { return }

    $violations = @()
    $projectFile = Join-Path $presentationRoot 'Lector.Presentation.csproj'
    if (Test-Path $projectFile) {
        $lineNumber = 0
        foreach ($line in Get-Content -LiteralPath $projectFile) {
            $lineNumber++
            $trimmed = $line.Trim()
            if ($trimmed.StartsWith('<!--')) { continue }
            if ($trimmed -match '<PackageReference\s+Include="[^"]*Microsoft\.Maui') {
                $violations += "Lector.Presentation.csproj:$lineNumber - $trimmed"
            }
        }
    }

    foreach ($file in Get-ChildItem -Path $presentationRoot -Recurse -File |
        Where-Object { $_.Extension -in '.cs', '.xaml' -and $_.FullName -notmatch '\\(bin|obj)\\' }) {
        $relative = $file.FullName.Substring($presentationRoot.Length + 1)
        $lineNumber = 0
        foreach ($line in Get-Content -LiteralPath $file.FullName) {
            $lineNumber++
            $trimmed = $line.TrimStart()
            if ($trimmed.StartsWith('//')) { continue }
            if ($trimmed -match '\busing\s+Microsoft\.Maui' -or
                $trimmed -match '\bMicrosoft\.Maui\.') {
                $violations += "$($relative):$lineNumber - $trimmed"
            }
        }
    }

    if ($violations.Count -gt 0) {
        Write-Host 'ERROR: la presentacion depende directamente de MAUI:' -ForegroundColor Red
        foreach ($violation in $violations) { Write-Host "  $violation" -ForegroundColor Red }
        exit 1
    }
    Write-Host 'Pureza de la presentacion (sin paquetes ni tipos MAUI): correcta'
}

Write-Host '== Limites de capas de la UI =='
Assert-LayerBoundaries

Write-Host '== Pureza de la capa de presentacion =='
Assert-PresentationPurity

Write-Host '== Limites de capas de la CLI =='
Assert-CliCompositionRoot

Write-Host '== Grafo de ProjectReference (Core, Shared y Presentation) =='
Assert-ProjectReferenceGraph

Write-Host '== Comprobacion de capas completada =='
