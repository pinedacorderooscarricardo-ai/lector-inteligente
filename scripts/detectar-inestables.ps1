# Ejecuta una suite varias veces y compara los resultados de sus TRX para
# detectar pruebas inestables (las que pasan y fallan entre ejecuciones).
#
# Uso:
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\detectar-inestables.ps1
#   ... -Project tests\Lector.App.Tests\Lector.App.Tests.csproj -Runs 5
#   ... -Filter "FullyQualifiedName~Playback"   (solo un subconjunto rápido)
#
# Devuelve 1 si alguna prueba falló en al menos una ejecución; 0 si todas
# fueron estables. Los TRX quedan en tests/artifacts/inestables/<runId>/.

param(
    [string]$Project = 'tests\Lector.Core.Tests\Lector.Core.Tests.csproj',
    [int]$Runs = 3,
    [string]$Filter = '',
    [string]$Configuration = 'Release',
    [switch]$NoBuild
)

$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }
if ($Runs -lt 2) { throw 'Se necesitan al menos 2 ejecuciones para comparar.' }

$projectPath = Join-Path $root $Project
$runDir = Join-Path $root ('tests\artifacts\inestables\' + (Get-Date).ToString('yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $runDir -Force | Out-Null

if (-not $NoBuild) {
    Write-Host '== Compilación previa =='
    & $dotnet build $projectPath -c $Configuration -v minimal
    if ($LASTEXITCODE -ne 0) { Write-Host 'La compilación falló: no se puede medir estabilidad.'; exit 1 }
}

$outcomes = @{}  # nombre de prueba -> lista de resultados por ejecución
$invalidRuns = 0  # ejecuciones sin TRX o con código de salida distinto de 0
for ($i = 1; $i -le $Runs; $i++) {
    $iterationDir = Join-Path $runDir ('run-' + $i)
    New-Item -ItemType Directory -Path $iterationDir -Force | Out-Null
    $trx = 'run-' + $i + '.trx'
    $arguments = @('test', $projectPath, '-c', $Configuration, '--no-build', '-v', 'quiet',
        '--results-directory', $iterationDir, '--logger', ('trx;LogFileName=' + $trx),
        '--blame-hang', '--blame-hang-timeout', '300s', '--blame-hang-dump-type', 'none')
    if (-not [string]::IsNullOrWhiteSpace($Filter)) { $arguments += @('--filter', $Filter) }

    Write-Host ('== Ejecución {0}/{1} ==' -f $i, $Runs)
    $output = & $dotnet @arguments 2>&1
    $output | Select-String -Pattern 'Passed!|Failed!|error' | ForEach-Object { Write-Host ('   ' + $_.Line.Trim()) }
    if ($LASTEXITCODE -ne 0) {
        Write-Host '   AVISO: la ejecución de pruebas terminó con error.' -ForegroundColor Yellow
        $invalidRuns++
    }

    $trxPath = Join-Path $iterationDir $trx
    if (-not (Test-Path -LiteralPath $trxPath)) {
        Write-Host '   AVISO: no se generó el TRX de esta ejecución.' -ForegroundColor Yellow
        $invalidRuns++
        continue
    }

    [xml]$doc = Get-Content -LiteralPath $trxPath -Encoding UTF8
    foreach ($result in @($doc.TestRun.Results.UnitTestResult)) {
        if ($null -eq $result) { continue }
        $name = [string]$result.testName
        $outcome = [string]$result.outcome
        if (-not $outcomes.ContainsKey($name)) { $outcomes[$name] = @() }
        $outcomes[$name] += $outcome
    }
}

$unstable = @()
foreach ($name in ($outcomes.Keys | Sort-Object)) {
    $results = @($outcomes[$name])
    $distinct = @($results | Select-Object -Unique)
    if ($distinct.Count -gt 1 -or ($distinct.Count -eq 1 -and $distinct[0] -ne 'Passed')) {
        $unstable += [pscustomobject]@{ Prueba = $name; Resultados = ($results -join ', ') }
    }
}

Write-Host ''
Write-Host ('Pruebas observadas: {0}. Inestables/fallidas: {1}. Ejecuciones inválidas: {2}.' -f $outcomes.Count, $unstable.Count, $invalidRuns)
foreach ($item in $unstable) {
    Write-Host ('  - ' + $item.Prueba + ' :: ' + $item.Resultados) -ForegroundColor Yellow
}
Write-Host ('TRX de las ejecuciones en: ' + $runDir)

# Sin resultados no hay veredicto: un build roto, un crash o un timeout no
# pueden terminar en verde.
if ($unstable.Count -gt 0 -or $invalidRuns -gt 0 -or $outcomes.Count -eq 0) { exit 1 }
exit 0
