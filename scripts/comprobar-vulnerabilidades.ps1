# Comprueba paquetes NuGet vulnerables (directos y transitivos) en los
# proyectos con packages.lock.json, usando los assets ya restaurados.
# Falla con código 1 si algún proyecto declara una vulnerabilidad conocida.
#
# Uso:
#   powershell -File scripts/comprobar-vulnerabilidades.ps1
#   powershell -File scripts/comprobar-vulnerabilidades.ps1 -IncludeApp
[CmdletBinding()]
param(
    [switch]$IncludeApp
)

$ErrorActionPreference = 'Stop'

$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) { $dotnet = 'dotnet' }

$projects = @(
    'src/Lector.Shared/Lector.Shared.csproj',
    'src/Lector.Core/Lector.Core.csproj',
    'src/Lector.Infrastructure/Lector.Infrastructure.csproj',
    'src/Lector.Presentation/Lector.Presentation.csproj',
    'src/Lector.Cli/Lector.Cli.csproj',
    'tests/Lector.TestSupport/Lector.TestSupport.csproj',
    'tests/Lector.Core.Tests/Lector.Core.Tests.csproj',
    'tests/Lector.Infrastructure.Tests/Lector.Infrastructure.Tests.csproj',
    'tests/Lector.Cli.Tests/Lector.Cli.Tests.csproj',
    'tests/Lector.App.Tests/Lector.App.Tests.csproj',
    'tests/Lector.Integration.Support/Lector.Integration.Support.csproj',
    'tests/Lector.Integration.Core/Lector.Integration.Core.csproj',
    'tests/Lector.Integration.Windows/Lector.Integration.Windows.csproj',
    'tests/Lector.Benchmarks/Lector.Benchmarks.csproj'
)

$root = Split-Path -Parent $PSScriptRoot
$failures = New-Object System.Collections.Generic.List[string]
$scanned = 0

foreach ($relative in $projects) {
    $project = Join-Path $root $relative
    if (-not (Test-Path -LiteralPath $project)) {
        throw "No se encontró el proyecto: $relative"
    }

    $raw = & $dotnet list $project package --vulnerable --include-transitive --no-restore --format json 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet list package falló en $relative (código $LASTEXITCODE).`n$($raw -join "`n")"
    }

    $json = ($raw | Where-Object { $_ -is [string] }) -join "`n"
    $report = $json | ConvertFrom-Json
    $scanned++

    foreach ($entry in @($report.projects)) {
        foreach ($framework in @($entry.frameworks)) {
            $packages = @($framework.topLevelPackages) + @($framework.transitivePackages)
            foreach ($package in $packages) {
                if (-not $package -or -not $package.vulnerabilities) { continue }
                foreach ($vulnerability in @($package.vulnerabilities)) {
                    $failures.Add(
                        "$relative [$($framework.framework)] $($package.id) $($package.resolvedVersion) " +
                        "severidad=$($vulnerability.severity) $($vulnerability.advisoryurl)")
                }
            }
        }
    }
}

if ($IncludeApp) {
    $appProject = Join-Path $root 'src\Lector.App\Lector.App.csproj'
    # Lector.App no tiene lock file (sus paquetes siguen al workload MAUI); se
    # consulta sin restaurar para no alterar los assets de la app.
    $raw = & $dotnet list $appProject package --vulnerable --include-transitive --format json 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet list package falló en Lector.App (código $LASTEXITCODE).`n$($raw -join "`n")"
    }
    $report = (($raw | Where-Object { $_ -is [string] }) -join "`n") | ConvertFrom-Json
    $scanned++
    foreach ($entry in @($report.projects)) {
        foreach ($framework in @($entry.frameworks)) {
            $packages = @($framework.topLevelPackages) + @($framework.transitivePackages)
            foreach ($package in $packages) {
                if (-not $package -or -not $package.vulnerabilities) { continue }
                foreach ($vulnerability in @($package.vulnerabilities)) {
                    $failures.Add(
                        "src/Lector.App [$($framework.framework)] $($package.id) $($package.resolvedVersion) " +
                        "severidad=$($vulnerability.severity) $($vulnerability.advisoryurl)")
                }
            }
        }
    }
}

if ($failures.Count -gt 0) {
    Write-Host "Paquetes vulnerables detectados ($($failures.Count)):" -ForegroundColor Red
    foreach ($failure in $failures) { Write-Host "  $failure" -ForegroundColor Red }
    exit 1
}

Write-Host "Sin vulnerabilidades NuGet conocidas en $scanned proyecto(s)." -ForegroundColor Green
