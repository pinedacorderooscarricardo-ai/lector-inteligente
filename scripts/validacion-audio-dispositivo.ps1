# Procedimiento de validación de audio continuo en dispositivo (PROMPT 03)
# Requiere: workloads MAUI/Android, JDK 17 y dispositivo Android / Windows con la app instalada.
# Este script NO mide audio por sí mismo: prepara la compilación y guía la captura.

$ErrorActionPreference = 'Stop'
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }
$root = Split-Path -Parent $PSScriptRoot

# En PowerShell 5.1 los comandos nativos no lanzan con $ErrorActionPreference = 'Stop':
# hay que comprobar $LASTEXITCODE tras cada invocación.
function Assert-LastExit([string]$step) {
    if ($LASTEXITCODE -ne 0) {
        Write-Host ('FALLO: ' + $step) -ForegroundColor Red
        exit 1
    }
}

Write-Host '== Cargas instaladas (deben incluir maui y android) =='
& $dotnet workload list
Assert-LastExit 'dotnet workload list'

Write-Host '== Compilación Windows =='
& $dotnet build (Join-Path $root 'src\Lector.App\Lector.App.csproj') -f net10.0-windows10.0.19041.0 -warnaserror -v minimal
Assert-LastExit 'compilación Windows'

Write-Host '== Compilación Android =='
& $dotnet build (Join-Path $root 'src\Lector.App\Lector.App.csproj') -f net10.0-android -warnaserror -v minimal
Assert-LastExit 'compilación Android'

Write-Host @'
== Checklist en dispositivo (completar a mano y anotar en docs/informes/motor-audio-continuo.md) ==

Para CADA plataforma (Android y Windows), repetir:
  [ ] Texto normal (~2000 palabras): capturar salida y medir silencios > 50 ms.
  [ ] Código fuente: misma medición.
  [ ] Documento extenso: comprobar que el consumo de memoria no crece sin límite.
  [ ] Pausa a mitad de frase y reanudación: sin repetición ni pérdida de fragmentos.
  [ ] Cambio de voz durante la lectura: sin fragmentos de la voz anterior.
  [ ] Reproducción offline: voz verificada localmente, sin red.
  [ ] Detención brusca: sin audio zombie ni temporales abandonados.

Registrar por escenario:
  - Tiempo hasta el primer fragmento (PlaybackMetrics.TimeToFirstFragment)
  - Intervalo máximo/medio entre fragmentos (Max/AverageInterFragmentGap)
  - Tiempo de respuesta al detener (StopResponseTime)
  - Latencia de preparación/inicio de la salida nativa
  - Silencios acústicos medidos en la captura (fuera de pausas de puntuación)

Objetivo propuesto: silencio entre fragmentos < 50 ms fuera de pausas lingüísticas.
No declarar "gapless" sin esta medición.
'@
