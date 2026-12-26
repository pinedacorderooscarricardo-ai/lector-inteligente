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

# DOC-2: todos los proyectos con packages.lock.json se restauran en modo
# bloqueado, incluida Lector.App (ambos TFM MAUI comparten un unico lock).
$projectsWithLock = @(
    'src\Lector.Shared\Lector.Shared.csproj',
    'src\Lector.Core\Lector.Core.csproj',
    'src\Lector.Infrastructure\Lector.Infrastructure.csproj',
    'src\Lector.Presentation\Lector.Presentation.csproj',
    'src\Lector.Cli\Lector.Cli.csproj',
    'src\Lector.App\Lector.App.csproj',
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

# DOC-2: -warnaserror queda activo: INF-2 (CS8604 en PreferencesStoreAdapter)
# se corrigio haciendo que LocalStore.SetSetting acepte object? sin suprimir con '!'.
$warningArgs = @('-warnaserror')
# --locked-mode solo es valido en `dotnet restore`; la restauracion bloqueada ya
# se ejecuta arriba para los quince proyectos con lock file.
$buildArgs = @('-v', 'minimal', '--no-restore') + $warningArgs

Invoke-VerificationStep 'Version de .NET' @('--version')

foreach ($project in $projectsWithLock) {
    $restoreArgs = @('restore', (Join-Path $root $project), '--locked-mode')
    Invoke-VerificationStep "Restauracion bloqueada: $project" $restoreArgs
}

Write-Host '== Vulnerabilidades NuGet (directas y transitivas) =='
& (Join-Path $PSScriptRoot 'comprobar-vulnerabilidades.ps1')
if ($LASTEXITCODE -ne 0) {
    Write-Host 'ERROR: hay paquetes NuGet vulnerables o el analisis fallo.' -ForegroundColor Red
    exit 1
}

$sharedBuildArgs = @('build', (Join-Path $root 'src\Lector.Shared\Lector.Shared.csproj')) + $buildArgs
Invoke-VerificationStep 'Compilacion de Shared' $sharedBuildArgs

$coreBuildArgs = @('build', (Join-Path $root 'src\Lector.Core\Lector.Core.csproj')) + $buildArgs
Invoke-VerificationStep 'Compilacion del nucleo' $coreBuildArgs

$infraBuildArgs = @('build', (Join-Path $root 'src\Lector.Infrastructure\Lector.Infrastructure.csproj')) + $buildArgs
Invoke-VerificationStep 'Compilacion de infraestructura' $infraBuildArgs

$presentationBuildArgs = @('build', (Join-Path $root 'src\Lector.Presentation\Lector.Presentation.csproj')) + $buildArgs
Invoke-VerificationStep 'Compilacion de la capa de presentacion' $presentationBuildArgs

$cliBuildArgs = @('build', (Join-Path $root 'src\Lector.Cli\Lector.Cli.csproj')) + $buildArgs
Invoke-VerificationStep 'Compilacion de la consola (CLI)' $cliBuildArgs

# La app MAUI se compila cuando el entorno tiene sus dependencias. En este equipo
# se instalaron sin administrador en el perfil del usuario (JDK 17 + Android SDK).
$appProject = Join-Path $root 'src\Lector.App\Lector.App.csproj'
$androidSdk = Join-Path $env:LOCALAPPDATA 'Android\Sdk'
$jdk = Join-Path $env:LOCALAPPDATA 'Microsoft\jdk-17'

if (Test-Path $appProject) {
    if ([System.Environment]::OSVersion.Platform -eq 'Win32NT') {
        Invoke-VerificationStep 'Compilacion de Lector.App (Windows)' @(
            'build', $appProject, '-f', 'net10.0-windows10.0.19041.0',
            '-c', 'Debug', '-v', 'minimal', '--no-restore', '-warnaserror')
    }

    if ((Test-Path $androidSdk) -and (Test-Path $jdk)) {
        $env:JAVA_HOME = $jdk
        $env:ANDROID_HOME = $androidSdk
        $env:ANDROID_SDK_ROOT = $androidSdk
        $env:PATH = "$(Join-Path $jdk 'bin');$(Join-Path $androidSdk 'platform-tools');" +
            "$(Join-Path $androidSdk 'cmdline-tools\19.0\bin');$env:PATH"
        Invoke-VerificationStep 'Compilacion de Lector.App (Android)' @(
            'build', $appProject, '-f', 'net10.0-android',
            '-c', 'Debug', '-v', 'minimal', '--no-restore', '-warnaserror')
    }
    else {
        Write-Host 'AVISO: Lector.App (Android) omitida: faltan Android SDK o JDK 17.' -ForegroundColor Yellow
    }
}

$resultsDir = Join-Path $root 'TestResults'

# Un test bloqueado debe fallar con diagnóstico (secuencia de blame), no dejar
# colgada la verificación ni un posible CI.
$testArgs = @('--blame-hang', '--blame-hang-timeout', '120s', '--blame-hang-dump-type', 'none')
# La sintesis real (SAPI) puede tardar mas de dos minutos en un texto extenso:
# el watchdog de las suites de integracion se amplia sin cambiar lo que miden.
$integrationTestArgs = @('--blame-hang', '--blame-hang-timeout', '300s', '--blame-hang-dump-type', 'none')

Invoke-VerificationStep 'Pruebas del nucleo' (@(
    'test', (Join-Path $root 'tests\Lector.Core.Tests\Lector.Core.Tests.csproj'),
    '-v', 'minimal', '--results-directory', $resultsDir,
    '--logger', 'trx;LogFileName=Lector.Core.Tests.trx') + $testArgs)

Invoke-VerificationStep 'Pruebas de infraestructura' (@(
    'test', (Join-Path $root 'tests\Lector.Infrastructure.Tests\Lector.Infrastructure.Tests.csproj'),
    '-v', 'minimal', '--results-directory', $resultsDir,
    '--logger', 'trx;LogFileName=Lector.Infrastructure.Tests.trx') + $testArgs)

Invoke-VerificationStep 'Pruebas de la consola (CLI)' (@(
    'test', (Join-Path $root 'tests\Lector.Cli.Tests\Lector.Cli.Tests.csproj'),
    '-v', 'minimal', '--results-directory', $resultsDir,
    '--logger', 'trx;LogFileName=Lector.Cli.Tests.trx') + $testArgs)

Invoke-VerificationStep 'Pruebas de la capa de aplicacion (App)' (@(
    'test', (Join-Path $root 'tests\Lector.App.Tests\Lector.App.Tests.csproj'),
    '-v', 'minimal', '--results-directory', $resultsDir,
    '--logger', 'trx;LogFileName=Lector.App.Tests.trx') + $testArgs)

# Integracion de clase A: motor real con proveedor de tono sintetico y salida
# en memoria; no requiere hardware de audio ni TTS del sistema.
Invoke-VerificationStep 'Pruebas de integracion (clase A)' (@(
    'test', (Join-Path $root 'tests\Lector.Integration.Core\Lector.Integration.Core.csproj'),
    '-v', 'minimal', '--results-directory', $resultsDir,
    '--logger', 'trx;LogFileName=Lector.Integration.Core.trx') + $integrationTestArgs)

# Integracion real de Windows (SAPI). Las pruebas que requieren endpoint de
# audio fisico (clase D) se excluyen aqui: en un agente sin tarjeta de sonido se
# omiten, pero la verificacion automatica solo ejecuta lo reproducible (clase B).
if ([System.Environment]::OSVersion.Platform -eq 'Win32NT') {
    Invoke-VerificationStep 'Pruebas de integracion Windows (clase B)' (@(
        'test', (Join-Path $root 'tests\Lector.Integration.Windows\Lector.Integration.Windows.csproj'),
        '-v', 'minimal', '--results-directory', $resultsDir,
        '--filter', 'Clase=B',
        '--logger', 'trx;LogFileName=Lector.Integration.Windows.trx') + $integrationTestArgs)
}

Invoke-VerificationStep 'Cargas de trabajo instaladas (para compilacion MAUI)' @('workload', 'list')

# Los guards de capas viven en comprobar-capas.ps1, compartido con CI para
# que no puedan divergir (antes solo corrían en local).
& (Join-Path $PSScriptRoot 'comprobar-capas.ps1') -Root $root
# En PowerShell 5.1 un comando nativo/script con exit 1 no lanza con
# $ErrorActionPreference = 'Stop': hay que mirar el codigo de salida.
if ($LASTEXITCODE -ne 0) {
    Write-Host 'ERROR: los guards de capas han fallado.' -ForegroundColor Red
    exit 1
}

Write-Host '== Verificacion completada =='
