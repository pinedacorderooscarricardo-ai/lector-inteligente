# Linea base reproducible del proyecto (Fase 0 del plan maestro).
#
# Captura el estado real del arbol de trabajo (commit, cambios sin confirmar y
# ficheros nuevos), del entorno (.NET, workloads, JDK, Android SDK) y ejecuta
# restauracion bloqueada, compilaciones Release con -warnaserror y todas las
# suites de pruebas disponibles en este equipo. Cada paso guarda su log y su
# duracion; al final se genera manifest.json + manifest.md con los recuentos
# extraidos de los TRX (no escritos a mano).
#
# Uso:
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\linea-base.ps1
#   ... -IncludeHardwareIntegration   (anade la clase D de audio real)
#   ... -SkipAppBuilds                (omite las compilaciones MAUI, las mas lentas)
#   ... -OutputRoot <carpeta>         (por defecto tests\artifacts\baseline)
#
# El script no modifica el codigo ni confirma cambios. Devuelve 0 solo si todos
# los pasos ejecutados terminaron correctamente.

param(
    [string]$OutputRoot = '',
    [switch]$IncludeHardwareIntegration,
    [switch]$SkipAppBuilds
)

$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $root 'tests\artifacts\baseline'
}

$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) { $dotnet = 'dotnet' }
$androidSdk = Join-Path $env:LOCALAPPDATA 'Android\Sdk'
$jdk = Join-Path $env:LOCALAPPDATA 'Microsoft\jdk-17'

function Invoke-Git {
    param([string[]]$GitArgs)
    $output = & git -C $root @GitArgs 2>$null
    return @($output)
}

function Write-Utf8 {
    param([string]$Path, [string]$Text)
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($Path, $Text, $utf8)
}

$sha = (Invoke-Git @('rev-parse', 'HEAD') | Select-Object -First 1)
if ([string]::IsNullOrWhiteSpace($sha)) { $sha = 'desconocido' }
$shortSha = if ($sha.Length -ge 7) { $sha.Substring(0, 7) } else { $sha }
$branch = (Invoke-Git @('branch', '--show-current') | Select-Object -First 1)
if ([string]::IsNullOrWhiteSpace($branch)) { $branch = '(sin rama)' }

$runId = '{0}-{1}' -f (Get-Date).ToString('yyyyMMdd-HHmmss'), $shortSha
$runDir = Join-Path $OutputRoot $runId
$logsDir = Join-Path $runDir 'logs'
$trxDir = Join-Path $runDir 'trx'
New-Item -ItemType Directory -Path $logsDir -Force | Out-Null
New-Item -ItemType Directory -Path $trxDir -Force | Out-Null

$startedAt = Get-Date
$steps = New-Object System.Collections.ArrayList

function Add-Section {
    param([string]$FileName, [string[]]$Lines)
    Write-Utf8 (Join-Path $runDir $FileName) (($Lines -join [Environment]::NewLine) + [Environment]::NewLine)
}

# --- 1. Estado de Git (sin tocar el arbol) ---------------------------------
$statusShort = Invoke-Git @('status', '--short')
$diffStat = Invoke-Git @('diff', '--stat')
$untracked = Invoke-Git @('ls-files', '--others', '--exclude-standard')
Add-Section 'git-state.txt' (@(
        "commit: $sha",
        "rama: $branch",
        "fecha_captura: $($startedAt.ToString('o'))",
        "arbol_sucio: $(if ($statusShort.Count -gt 0) { 'si' } else { 'no' })",
        '',
        '## git status --short'
    ) + $statusShort + @('', '## git diff --stat') + $diffStat + @('', '## ficheros sin seguimiento') + $untracked)

# --- 2. Entorno --------------------------------------------------------------
$envLines = New-Object System.Collections.ArrayList
function Add-Env {
    param([string]$Label, [string[]]$Command)
    $exe = $Command[0]
    $rest = @()
    if ($Command.Count -gt 1) { $rest = @($Command | Select-Object -Skip 1) }
    $out = & $exe @rest 2>&1 | ForEach-Object { "$_" }
    $code = $LASTEXITCODE
    [void]$envLines.Add("## $Label (salida=$code)")
    foreach ($line in @($out)) { [void]$envLines.Add([string]$line) }
    [void]$envLines.Add('')
}
[void]$envLines.Add("fecha: $($startedAt.ToString('o'))")
[void]$envLines.Add("so: $([System.Environment]::OSVersion.VersionString)")
[void]$envLines.Add("powershell: $($PSVersionTable.PSVersion)")
[void]$envLines.Add("jdk17_en_perfil: $(Test-Path -LiteralPath $jdk)")
[void]$envLines.Add("android_sdk_en_perfil: $(Test-Path -LiteralPath $androidSdk)")
[void]$envLines.Add('')
Add-Env 'dotnet --version' @($dotnet, '--version')
Add-Env 'dotnet --list-sdks' @($dotnet, '--list-sdks')
Add-Env 'dotnet --list-runtimes' @($dotnet, '--list-runtimes')
Add-Env 'dotnet workload list' @($dotnet, 'workload', 'list')

$adb = Join-Path $androidSdk 'platform-tools\adb.exe'
if (Test-Path -LiteralPath $adb) {
    $adbOut = Join-Path $logsDir 'adb-devices.txt'
    $adbErr = Join-Path $logsDir 'adb-devices.err.txt'
    $proc = Start-Process -FilePath $adb -ArgumentList 'devices' -RedirectStandardOutput $adbOut -RedirectStandardError $adbErr -PassThru -WindowStyle Hidden
    $finished = $proc.WaitForExit(20000)
    if (-not $finished) {
        try { $proc.Kill() } catch { }
        [void]$envLines.Add('## adb devices (TIEMPO AGOTADO tras 20 s)')
    }
    else {
        [void]$envLines.Add('## adb devices')
        if (Test-Path -LiteralPath $adbOut) { foreach ($line in @(Get-Content -LiteralPath $adbOut -ErrorAction SilentlyContinue)) { [void]$envLines.Add([string]$line) } }
    }
    [void]$envLines.Add('')
}
else {
    [void]$envLines.Add('## adb devices: adb.exe no encontrado en el perfil')
    [void]$envLines.Add('')
}
$emulator = Join-Path $androidSdk 'emulator\emulator.exe'
[void]$envLines.Add("## emulador instalado: $(Test-Path -LiteralPath $emulator)")
[void]$envLines.Add('')
Add-Section 'entorno.txt' @($envLines)

# --- 3. Motor de pasos -------------------------------------------------------
$allSteps = New-Object System.Collections.ArrayList

function Invoke-Step {
    param(
        [string]$Name,
        [string]$Kind,
        [string[]]$DotnetArgs,
        [string]$Project = '',
        [string]$Trx = '',
        [string]$Class = '',
        [hashtable]$Env = @{}
    )

    $index = $allSteps.Count + 1
    $safe = ($Name -replace '[^A-Za-z0-9._-]', '_')
    $log = Join-Path $logsDir ('{0:D2}-{1}.log' -f $index, $safe)
    $commandText = 'dotnet ' + ($DotnetArgs -join ' ')
    Write-Host ('== [{0:D2}] {1} ==' -f $index, $Name)

    $saved = @{}
    foreach ($key in $Env.Keys) {
        $saved[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
        [Environment]::SetEnvironmentVariable($key, $Env[$key], 'Process')
    }

    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    & $dotnet @DotnetArgs 2>&1 | ForEach-Object { "$_" } | Tee-Object -FilePath $log | Out-Null
    $code = $LASTEXITCODE
    $clock.Stop()

    foreach ($key in $saved.Keys) {
        [Environment]::SetEnvironmentVariable($key, $saved[$key], 'Process')
    }

    Write-Host ('   salida={0} duracion={1:N1}s' -f $code, $clock.Elapsed.TotalSeconds)
    $entry = [ordered]@{
        name            = $Name
        kind            = $Kind
        class           = $Class
        project         = $Project
        command         = $commandText
        exitCode        = $code
        durationSeconds = [Math]::Round($clock.Elapsed.TotalSeconds, 2)
        log             = 'logs/' + (Split-Path -Leaf $log)
        outcome         = if ($code -eq 0) { 'passed' } else { 'failed' }
    }
    if ($Trx -ne '') {
        $trxPath = Join-Path $trxDir $Trx
        $entry.trx = 'trx/' + $Trx
        $counts = Read-TrxCounts $trxPath
        if ($null -ne $counts) {
            $entry.counts = $counts
            if ($counts.failed -gt 0 -or $code -ne 0) { $entry.outcome = 'failed' }
            elseif ($counts.total -gt 0 -and $counts.passed -eq 0 -and $counts.skipped -gt 0) { $entry.outcome = 'skipped' }
        }
        elseif ($code -eq 0) {
            $entry.outcome = 'missing-trx'
        }
    }
    [void]$allSteps.Add([pscustomobject]$entry)
}

function Read-TrxCounts {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    try {
        [xml]$doc = Get-Content -LiteralPath $Path -Encoding UTF8
        $results = @($doc.TestRun.Results.UnitTestResult)
        $passed = @($results | Where-Object { $_.outcome -eq 'Passed' }).Count
        $failed = @($results | Where-Object { $_.outcome -eq 'Failed' -or $_.outcome -eq 'Error' -or $_.outcome -eq 'Timeout' -or $_.outcome -eq 'Aborted' }).Count
        $skipped = @($results | Where-Object { $_.outcome -eq 'NotExecuted' -or $_.outcome -eq 'NotRunnable' -or $_.outcome -eq 'Inconclusive' }).Count
        $counters = $doc.TestRun.ResultSummary.Counters
        return [ordered]@{
            total   = @($results).Count
            passed  = $passed
            failed  = $failed
            skipped = $skipped
            trxCounters = [ordered]@{
                total       = [string]$counters.total
                executed    = [string]$counters.executed
                passed      = [string]$counters.passed
                failed      = [string]$counters.failed
                error       = [string]$counters.error
                timeout     = [string]$counters.timeout
                notExecuted = [string]$counters.notExecuted
            }
        }
    }
    catch {
        return $null
    }
}

# --- 4. Restauracion bloqueada ----------------------------------------------
$projectsWithLock = @(
    'src\Lector.Shared\Lector.Shared.csproj',
    'src\Lector.Core\Lector.Core.csproj',
    'src\Lector.Infrastructure\Lector.Infrastructure.csproj',
    'src\Lector.Presentation\Lector.Presentation.csproj',
    'src\Lector.Cli\Lector.Cli.csproj',
    'tests\Lector.TestSupport\Lector.TestSupport.csproj',
    'tests\Lector.Core.Tests\Lector.Core.Tests.csproj',
    'tests\Lector.Infrastructure.Tests\Lector.Infrastructure.Tests.csproj',
    'tests\Lector.Cli.Tests\Lector.Cli.Tests.csproj',
    'tests\Lector.App.Tests\Lector.App.Tests.csproj',
    'tests\Lector.Integration.Support\Lector.Integration.Support.csproj',
    'tests\Lector.Integration.Core\Lector.Integration.Core.csproj',
    'tests\Lector.Integration.Windows\Lector.Integration.Windows.csproj',
    'tests\Lector.Benchmarks\Lector.Benchmarks.csproj'
)
foreach ($project in $projectsWithLock) {
    Invoke-Step -Name ('restore ' + $project) -Kind 'restore' -Project $project -DotnetArgs @('restore', (Join-Path $root $project), '--locked-mode')
}

# --- 5. Compilacion Release de las capas --------------------------------------
$buildProjects = @(
    'src\Lector.Shared\Lector.Shared.csproj',
    'src\Lector.Core\Lector.Core.csproj',
    'src\Lector.Infrastructure\Lector.Infrastructure.csproj',
    'src\Lector.Presentation\Lector.Presentation.csproj',
    'src\Lector.Cli\Lector.Cli.csproj'
)
foreach ($project in $buildProjects) {
    Invoke-Step -Name ('build ' + $project) -Kind 'build' -Project $project -DotnetArgs @('build', (Join-Path $root $project), '-c', 'Release', '-v', 'minimal', '--no-restore', '-warnaserror')
}

# --- 6. Suites de pruebas ------------------------------------------------------
$suites = @(
    @{ Name = 'Lector.Core.Tests'; Project = 'tests\Lector.Core.Tests\Lector.Core.Tests.csproj'; Trx = 'Lector.Core.Tests.trx'; Blame = '120s'; Class = 'A' },
    @{ Name = 'Lector.Infrastructure.Tests'; Project = 'tests\Lector.Infrastructure.Tests\Lector.Infrastructure.Tests.csproj'; Trx = 'Lector.Infrastructure.Tests.trx'; Blame = '120s'; Class = 'A' },
    @{ Name = 'Lector.Cli.Tests'; Project = 'tests\Lector.Cli.Tests\Lector.Cli.Tests.csproj'; Trx = 'Lector.Cli.Tests.trx'; Blame = '120s'; Class = 'A' },
    @{ Name = 'Lector.App.Tests'; Project = 'tests\Lector.App.Tests\Lector.App.Tests.csproj'; Trx = 'Lector.App.Tests.trx'; Blame = '120s'; Class = 'A' },
    @{ Name = 'Lector.Integration.Core'; Project = 'tests\Lector.Integration.Core\Lector.Integration.Core.csproj'; Trx = 'Lector.Integration.Core.trx'; Blame = '300s'; Class = 'A' }
)
foreach ($suite in $suites) {
    $args = @('test', (Join-Path $root $suite.Project), '-c', 'Release', '-v', 'minimal', '--no-restore',
        '--results-directory', $trxDir, '--logger', ('trx;LogFileName=' + $suite.Trx),
        '--blame-hang', '--blame-hang-timeout', $suite.Blame, '--blame-hang-dump-type', 'none')
    Invoke-Step -Name ('test ' + $suite.Name) -Kind 'test' -Class $suite.Class -Project $suite.Project -Trx $suite.Trx -DotnetArgs $args
}

if ([System.Environment]::OSVersion.Platform -eq 'Win32NT') {
    $winArgs = @('test', (Join-Path $root 'tests\Lector.Integration.Windows\Lector.Integration.Windows.csproj'), '-c', 'Release', '-v', 'minimal', '--no-restore',
        '--results-directory', $trxDir, '--logger', 'trx;LogFileName=Lector.Integration.Windows.trx',
        '--blame-hang', '--blame-hang-timeout', '300s', '--blame-hang-dump-type', 'none')
    $winClass = 'B+D'
    if (-not $IncludeHardwareIntegration) { $winArgs += @('--filter', 'Clase=B'); $winClass = 'B' }
    Invoke-Step -Name ('test Lector.Integration.Windows (clase ' + $winClass + ')') -Kind 'test' -Class $winClass -Project 'tests\Lector.Integration.Windows\Lector.Integration.Windows.csproj' -Trx 'Lector.Integration.Windows.trx' -DotnetArgs $winArgs
}

# --- 7. Compilaciones MAUI (Release, -warnaserror) ------------------------------
if (-not $SkipAppBuilds) {
    if ([System.Environment]::OSVersion.Platform -eq 'Win32NT') {
        Invoke-Step -Name 'build Lector.App (Windows, Release)' -Kind 'build' -Class 'MauiWindows' -Project 'src\Lector.App\Lector.App.csproj' -DotnetArgs @(
            'build', (Join-Path $root 'src\Lector.App\Lector.App.csproj'), '-f', 'net10.0-windows10.0.19041.0', '-c', 'Release', '-v', 'minimal', '-warnaserror')
    }
    if ((Test-Path -LiteralPath $jdk) -and (Test-Path -LiteralPath $androidSdk)) {
        $androidPath = "$(Join-Path $jdk 'bin');$(Join-Path $androidSdk 'platform-tools');$(Join-Path $androidSdk 'cmdline-tools\19.0\bin');" + $env:PATH
        Invoke-Step -Name 'build Lector.App (Android, Release)' -Kind 'build' -Class 'MauiAndroid' -Project 'src\Lector.App\Lector.App.csproj' -DotnetArgs @(
            'build', (Join-Path $root 'src\Lector.App\Lector.App.csproj'), '-f', 'net10.0-android', '-c', 'Release', '-v', 'minimal', '-warnaserror') -Env @{
            JAVA_HOME   = $jdk
            ANDROID_HOME = $androidSdk
            ANDROID_SDK_ROOT = $androidSdk
            PATH        = $androidPath
        }
    }
    else {
        Write-Host 'AVISO: compilacion Android omitida: faltan JDK 17 o Android SDK en el perfil.' -ForegroundColor Yellow
    }
}

# --- 8. Manifiesto -----------------------------------------------------------
$finishedAt = Get-Date
$passedSuites = @($allSteps | Where-Object { $_.kind -eq 'test' -and $_.outcome -eq 'passed' })
$failedSteps = @($allSteps | Where-Object { $_.outcome -eq 'failed' -or $_.outcome -eq 'missing-trx' })
$totalTests = 0; $totalPassed = 0; $totalFailed = 0; $totalSkipped = 0
foreach ($s in @($allSteps | Where-Object { $_.kind -eq 'test' -and $_.PSObject.Properties['counts'] })) {
    $totalTests += [int]$s.counts.total
    $totalPassed += [int]$s.counts.passed
    $totalFailed += [int]$s.counts.failed
    $totalSkipped += [int]$s.counts.skipped
}

$manifest = [ordered]@{
    runId       = $runId
    startedAt   = $startedAt.ToString('o')
    finishedAt  = $finishedAt.ToString('o')
    durationSeconds = [Math]::Round(($finishedAt - $startedAt).TotalSeconds, 1)
    commit      = $sha
    branch      = $branch
    workingTreeDirty = ($statusShort.Count -gt 0)
    modifiedFiles = @($statusShort | Where-Object { $_ -notmatch '^\?\?' } | ForEach-Object { $_.Substring(3).Trim() })
    untrackedFiles = @($untracked)
    totals      = [ordered]@{
        testSuites = @($allSteps | Where-Object { $_.kind -eq 'test' }).Count
        tests      = $totalTests
        passed     = $totalPassed
        failed     = $totalFailed
        skipped    = $totalSkipped
        failedSteps = $failedSteps.Count
    }
    steps       = @($allSteps)
}
$json = $manifest | ConvertTo-Json -Depth 8
Write-Utf8 (Join-Path $runDir 'manifest.json') $json

$md = New-Object System.Collections.ArrayList
[void]$md.Add('# Linea base ' + $runId)
[void]$md.Add('')
[void]$md.Add('- Commit: `' + $sha + '` (rama `' + $branch + '`)')
[void]$md.Add('- Arbol de trabajo sucio: ' + $(if ($statusShort.Count -gt 0) { 'si (' + $statusShort.Count + ' entradas en git status)' } else { 'no' }))
[void]$md.Add('- Inicio: ' + $startedAt.ToString('yyyy-MM-dd HH:mm:ss') + ' - Fin: ' + $finishedAt.ToString('yyyy-MM-dd HH:mm:ss') + ' (' + [Math]::Round(($finishedAt - $startedAt).TotalSeconds, 1) + ' s)')
[void]$md.Add('- Pruebas: ' + $totalPassed + '/' + $totalTests + ' superadas, ' + $totalFailed + ' fallidas, ' + $totalSkipped + ' omitidas')
[void]$md.Add('- Pasos con fallo: ' + $failedSteps.Count)
[void]$md.Add('')
[void]$md.Add('| # | Paso | Tipo | Clase | Salida | Duracion (s) | Total | Superadas | Fallidas | Omitidas |')
[void]$md.Add('|---:|---|---|---|---:|---:|---:|---:|---:|---:|')
$i = 0
foreach ($s in $allSteps) {
    $i++
    $t = ''; $p = ''; $f = ''; $sk = ''
    if ($s.PSObject.Properties['counts'] -and $null -ne $s.counts) {
        $t = [string]$s.counts.total; $p = [string]$s.counts.passed; $f = [string]$s.counts.failed; $sk = [string]$s.counts.skipped
    }
    [void]$md.Add(('| {0} | {1} | {2} | {3} | {4} | {5:N1} | {6} | {7} | {8} | {9} |' -f $i, $s.name, $s.kind, $s.class, $s.exitCode, $s.durationSeconds, $t, $p, $f, $sk))
}
[void]$md.Add('')
Write-Utf8 (Join-Path $runDir 'manifest.md') (($md -join [Environment]::NewLine) + [Environment]::NewLine)

Write-Host ''
Write-Host ('Linea base guardada en: ' + $runDir)
Write-Host ('Pruebas: {0}/{1} superadas, {2} fallidas, {3} omitidas. Pasos con fallo: {4}' -f $totalPassed, $totalTests, $totalFailed, $totalSkipped, $failedSteps.Count)
if ($failedSteps.Count -gt 0) { exit 1 }
exit 0
