# Comprueba paquetes NuGet vulnerables (directos y transitivos) en los
# proyectos con packages.lock.json, usando los assets ya restaurados.
# Falla con código 1 si algún proyecto declara una vulnerabilidad conocida,
# si la consulta de NuGet falla o si su salida no se puede interpretar.
#
# Uso:
#   powershell -File scripts/comprobar-vulnerabilidades.ps1
#   powershell -File scripts/comprobar-vulnerabilidades.ps1 -IncludeApp -AppFramework net10.0-android
#   powershell -File scripts/comprobar-vulnerabilidades.ps1 -IncludeApp -AppFramework net10.0-windows10.0.19041.0
#   powershell -File scripts/comprobar-vulnerabilidades.ps1 -IncludeApp -OnlyApp -AppFramework net10.0-android
[CmdletBinding()]
param(
    [switch]$IncludeApp,
    [string]$AppFramework = '',
    # Solo Lector.App: util en los trabajos MAUI de CI, que restauran unicamente
    # la app y no los catorce proyectos con lock file.
    [switch]$OnlyApp
)

$ErrorActionPreference = 'Stop'

if ($IncludeApp -and [string]::IsNullOrWhiteSpace($AppFramework)) {
    throw 'Con -IncludeApp hay que indicar -AppFramework (net10.0-android o net10.0-windows10.0.19041.0).'
}
if (-not $IncludeApp -and -not [string]::IsNullOrWhiteSpace($AppFramework)) {
    throw '-AppFramework solo se puede usar junto con -IncludeApp.'
}
if ($OnlyApp -and -not $IncludeApp) {
    throw '-OnlyApp requiere -IncludeApp y -AppFramework.'
}

# En Windows se prefiere el SDK instalado en el perfil del usuario; en Linux
# (runner ubuntu-latest) no existe LOCALAPPDATA y se usa el dotnet del PATH.
$dotnet = 'dotnet'
if (-not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
    $profileDotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $profileDotnet) { $dotnet = $profileDotnet }
}
if (-not (Get-Command $dotnet -ErrorAction SilentlyContinue)) {
    throw "No se encontró el ejecutable dotnet ('$dotnet')."
}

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

function Invoke-VulnerabilityScan {
    param(
        [Parameter(Mandatory = $true)][string]$Label,
        [Parameter(Mandatory = $true)][string]$Project,
        [string[]]$ExtraArguments = @()
    )

    $arguments = @('list', $Project, 'package', '--vulnerable', '--include-transitive',
        '--no-restore', '--format', 'json') + $ExtraArguments
    $raw = & $dotnet @arguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet list package falló en $Label (código $LASTEXITCODE).`n$($raw -join "`n")"
    }

    $json = ($raw | Where-Object { $_ -is [string] }) -join "`n"
    try {
        $report = $json | ConvertFrom-Json -ErrorAction Stop
    }
    catch {
        throw "No se pudo interpretar el JSON de vulnerabilidades de $Label`: $($_.Exception.Message)`n$json"
    }
    if ($null -eq $report -or $null -eq $report.projects) {
        throw "La salida de vulnerabilidades de $Label no contiene proyectos."
    }

    $script:scanned++
    foreach ($entry in @($report.projects)) {
        foreach ($framework in @($entry.frameworks)) {
            $packages = @($framework.topLevelPackages) + @($framework.transitivePackages)
            foreach ($package in $packages) {
                if (-not $package -or -not $package.vulnerabilities) { continue }
                foreach ($vulnerability in @($package.vulnerabilities)) {
                    $failures.Add(
                        "$Label [$($framework.framework)] $($package.id) $($package.resolvedVersion) " +
                        "severidad=$($vulnerability.severity) $($vulnerability.advisoryurl)")
                }
            }
        }
    }
}

foreach ($relative in $projects) {
    if ($OnlyApp) { break }
    $project = Join-Path $root $relative
    if (-not (Test-Path -LiteralPath $project)) {
        throw "No se encontró el proyecto: $relative"
    }
    Invoke-VulnerabilityScan -Label $relative -Project $project
}

if ($IncludeApp) {
    $appProject = Join-Path $root 'src/Lector.App/Lector.App.csproj'
    if (-not (Test-Path -LiteralPath $appProject)) {
        throw 'No se encontró el proyecto: src/Lector.App/Lector.App.csproj'
    }
    # Lector.App tiene su propio packages.lock.json (dos TFM MAUI); se consulta
    # por el framework que el trabajo ya restauró, sin volver a restaurar.
    Invoke-VulnerabilityScan -Label 'src/Lector.App' -Project $appProject `
        -ExtraArguments @('--framework', $AppFramework)
}

if ($failures.Count -gt 0) {
    Write-Host "Paquetes vulnerables detectados ($($failures.Count)):" -ForegroundColor Red
    foreach ($failure in $failures) { Write-Host "  $failure" -ForegroundColor Red }
    exit 1
}

Write-Host "Sin vulnerabilidades NuGet conocidas en $scanned proyecto(s)." -ForegroundColor Green
