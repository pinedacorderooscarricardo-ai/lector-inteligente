# Ejecuta las suites con cobertura (coverlet) y resume el resultado por módulo.
#
# Uso:
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\cobertura.ps1
#   ... -IncludeIntegration   (añade las suites de integración)
#   ... -NoBuild              (reutiliza la compilación existente)
#
# Los resultados quedan en tests/artifacts/cobertura/<runId>/ (ignorado por Git)
# con un TRX por suite, los coverage.cobertura.xml y resumen-cobertura.md.

param(
    [switch]$IncludeIntegration,
    [switch]$NoBuild,
    [string]$OutputRoot = ''
)

$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }

if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $root 'tests\artifacts\cobertura'
}
$runId = (Get-Date).ToString('yyyyMMdd-HHmmss')
$runDir = Join-Path $OutputRoot $runId
New-Item -ItemType Directory -Path $runDir -Force | Out-Null

$suites = @(
    @{ Name = 'Lector.Core.Tests'; Project = 'tests\Lector.Core.Tests\Lector.Core.Tests.csproj' },
    @{ Name = 'Lector.Infrastructure.Tests'; Project = 'tests\Lector.Infrastructure.Tests\Lector.Infrastructure.Tests.csproj' },
    @{ Name = 'Lector.Cli.Tests'; Project = 'tests\Lector.Cli.Tests\Lector.Cli.Tests.csproj' },
    @{ Name = 'Lector.App.Tests'; Project = 'tests\Lector.App.Tests\Lector.App.Tests.csproj' }
)
if ($IncludeIntegration) {
    $suites += @(
        @{ Name = 'Lector.Integration.Core'; Project = 'tests\Lector.Integration.Core\Lector.Integration.Core.csproj' },
        @{ Name = 'Lector.Integration.Windows'; Project = 'tests\Lector.Integration.Windows\Lector.Integration.Windows.csproj' }
    )
}

$failed = 0
foreach ($suite in $suites) {
    $project = Join-Path $root $suite.Project
    $arguments = @('test', $project, '-c', 'Release', '-v', 'minimal',
        '--results-directory', $runDir,
        '--logger', ('trx;LogFileName=' + $suite.Name + '.trx'),
        '--collect', 'XPlat Code Coverage',
        '--blame-hang', '--blame-hang-timeout', '300s', '--blame-hang-dump-type', 'none')
    # Sin -NoBuild se deja que `dotnet test` restaure: forzar --no-restore en una
    # ejecución limpia fallaba por assets ausentes.
    if ($NoBuild) { $arguments += @('--no-build', '--no-restore') }
    if ($suite.Name -eq 'Lector.Integration.Windows') { $arguments += @('--filter', 'Clase=B') }

    Write-Host ('== Cobertura: ' + $suite.Name + ' ==')
    & $dotnet @arguments
    if ($LASTEXITCODE -ne 0) {
        Write-Host ('FALLO en ' + $suite.Name) -ForegroundColor Red
        $failed++
    }
}

Write-Host '== Resumen =='
& (Join-Path $PSScriptRoot 'resumen-cobertura.ps1') -SearchPath $runDir -Output (Join-Path $runDir 'resumen-cobertura.md')
if ($LASTEXITCODE -ne 0) {
    Write-Host 'FALLO al generar el resumen de cobertura.' -ForegroundColor Red
    $failed++
}

Write-Host ('Resultados en: ' + $runDir)
if ($failed -gt 0) { exit 1 }
exit 0
