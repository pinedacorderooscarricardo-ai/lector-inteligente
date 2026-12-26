# Arquitectura del sistema de pruebas

Estado vigente a 2026-12-21. Este documento describe cómo se organizan las
pruebas, qué garantiza cada nivel y qué reglas deben cumplir las pruebas nuevas.
Las cifras concretas de cada ejecución viven en los informes de `docs/informes/`
y en los TRX de `TestResults/` (no se copian aquí para que no queden obsoletas).

## 1. Niveles y clasificación

| Nivel | Proyecto | Qué sustituye | Qué ejecuta de verdad | Clasificación |
|---|---|---|---|---|
| Unitaria | `tests/Lector.Core.Tests` | Proveedor TTS, salida de audio | Procesadores, analizador de código, motores de reproducción, máquina de estados, segmentador | `Clase=A` por proyecto |
| Unitaria | `tests/Lector.Infrastructure.Tests` | Motor TTS | SQLite real en temporal, gestor de voces, documentos PDF/ZIP/RTF | `Clase=A` |
| Unitaria | `tests/Lector.Cli.Tests` | Consola, reproductor, catálogo | Registro y despacho real de comandos, servicios de la CLI; SAPI real en Windows | `Clase=A` |
| Unitaria | `tests/Lector.App.Tests` | Puertos de plataforma | `MainViewModel` y coordinadores reales de `Lector.Presentation` | `Clase=A` |
| Integración | `tests/Lector.Integration.Core` | Solo el proveedor TTS (tono sintético) y la salida de audio (memoria) | Motor, segmentador, procesador y coordinación reales | `Clase=A` |
| Plataforma | `tests/Lector.Integration.Windows` | Nada del producto (SAPI/WinRT/MediaPlayer reales) | Adaptadores Windows reales enlazados desde `Lector.App` | `Clase=B` (sin hardware) / `Clase=D` (endpoint de audio real) |
| Soporte | `tests/Lector.Integration.Support` | — | Arnés de evidencia (JSONL/WAV), analizador WAV/PCM, proveedor sintético | biblioteca |
| Soporte | `tests/Lector.TestSupport` | — | Esperas acotadas, señales TCS, temporales aislados | biblioteca |
| Rendimiento | `tests/Lector.Benchmarks` | — | Medición manual con `Stopwatch` y `GC.GetAllocatedBytesForCurrentThread` | manual |

La clasificación A/B/C/D se marca con el trait `Clase` y separa lo reproducible en
cualquier máquina (A), lo que necesita Windows/TTS real (B) y lo que exige un
endpoint de audio físico (D). Una prueba de clase B o D **nunca** se declara
superada si solo se ejecutó un doble: la evidencia (`evidence.jsonl`) registra
`Skipped` con su motivo cuando falta el recurso.

## 2. Reglas de las pruebas nuevas

1. **Sin esperas arbitrarias como sincronización.** Se usan
   `TaskCompletionSource`, `CancellationToken`, compuertas y eventos. Un plazo
   (`WaitAsync(TimeSpan)`) solo es una guarda para convertir un interbloqueo en
   un fallo con diagnóstico.
2. **Una prueba, un hecho.** Sin dependencia del orden ni del estado estático de
   otra prueba: cada una crea su almacén, motor y salida.
3. **Temporales únicos y liberados.** `TemporaryDirectory` o nombres con GUID; al
   terminar no quedan ficheros ni streams abiertos.
4. **Se verifica el resultado, no la llamada.** Las aserciones comprueban el
   búfer reproducido, el orden, las generaciones y los recursos liberados; no que
   un método se invocó sin mirar lo que produjo.
5. **Sin omisiones silenciosas.** xUnit 2 no permite omitir desde el cuerpo: se
   usa `[Fact]` estático, un atributo derivado que decide en el descubrimiento
   (`WindowsFactAttribute`) o la evidencia de integración. Nunca un `return` que
   haga contar la prueba como superada sin haber comprobado nada.
6. **Los dobles no ocultan errores.** Un doble debe poder fallar, bloquearse y
   respetar el token, como el adaptador real que imita.
7. **Regresión con nombre.** Todo error corregido que pueda reaparecer añade una
   prueba permanente que lo describe (p. ej.
   `PlaybackLifecycleHardeningTests`, `PlaybackReadingRetentionTests`,
   `SkipResegmentationTests`).

## 3. Configuración compartida

- `tests/Directory.Build.props` hereda la configuración raíz y define los
  paquetes de prueba comunes (`Microsoft.NET.Test.Sdk`, `xunit`,
  `xunit.runner.visualstudio` y `coverlet.collector`) y `xunit.runner.json` para
  todas las suites. Un proyecto de prueba nuevo no repite versiones.
- `tests/xunit.runner.json` fija la paralelización por colecciones y avisa de
  pruebas que excedan 60 s. Los hosts de integración desactivan la
  paralelización en su `AssemblyInfo.cs` porque comparten evidencia y recursos.
- `Directory.Build.props` (raíz) mantiene `Nullable`, `TreatWarningsAsErrors` y
  `RestorePackagesWithLockFile`; todos los proyectos —incluido `Lector.App` con
  sus dos TFM MAUI— versionan `packages.lock.json` y las restauraciones de CI y
  de `scripts/verificar.ps1` son `--locked-mode`.

## 4. Cómo ejecutar

| Comando | Qué hace |
|---|---|
| `powershell -File scripts/verificar.ps1` | Verificación completa local: limpia artefactos, restaura bloqueado, compila, ejecuta las 6 suites con TRX y watchdog, compila MAUI y aplica los guards de capas. |
| `powershell -File scripts/linea-base.ps1` | Línea base reproducible con manifiesto, entorno, duraciones y TRX (`tests/artifacts/baseline`). `-IncludeHardwareIntegration` añade la clase D; `-SkipAppBuilds` omite MAUI. |
| `powershell -File scripts/cobertura.ps1` | Ejecuta las suites con cobertura y resume por módulo (`tests/artifacts/cobertura`). `-IncludeIntegration` añade integración; `-NoBuild` reutiliza compilación. |
| `powershell -File scripts/resumen-cobertura.ps1 -SearchPath <dir>` | Agrega los `coverage.cobertura.xml` existentes en una tabla por ensamblado. |
| `powershell -File scripts/detectar-inestables.ps1 -Project <csproj> -Runs 5` | Repite una suite y compara los TRX para encontrar pruebas inestables. |
| `dotnet run -c Release --project tests/Lector.Benchmarks` | Banco de rendimiento manual (no es una suite de CI). |

CI (`.github/workflows/ci.yml`) ejecuta en cada push/PR las compilaciones y las 6
suites (clase B en Windows), recoge cobertura de las suites unitarias y publica
TRX + cobertura. Una ejecución programada nocturna repite las suites rápidas
para detectar inestabilidad.

## 5. Limitaciones declaradas

- **Android:** sin dispositivo autorizado ni emulador en este entorno. Solo se
  compila; las pruebas de TTS/audio de `AndroidSpeechSynthesizer` y
  `AndroidAudioOutput` no se ejecutan y no se declaran superadas.
- **Audio físico:** la clase D depende del endpoint de la máquina; el loopback
  virtual marca discontinuidades y no certifica calidad acústica.
- **Percepción:** inteligibilidad, naturalidad y silencios audibles requieren
  escucha humana y no se automatizan aquí.
- **Ciclo de vida MAUI** (segundo plano, suspensión): no ejecutable en este
  equipo.
