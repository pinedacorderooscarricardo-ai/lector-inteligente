# Línea base verificable — Fase 0

**Fecha:** 2026-12-18
**Run:** `20261218-061607-bb4a7fd`
**Commit:** `bb4a7fd129598c503823639fc7693a174c242437` (rama `main`)
**Alcance:** inventario y congelación del estado antes de corregir (fase 0 del plan
maestro). No se modificó código de producto, no se confirmaron cambios y no se
revirtió nada de lo ya presente en el árbol de trabajo.

## 1. Estado capturado

- **Árbol de trabajo: sucio.** 23 ficheros con cambios sin confirmar (`+678 / −191`
  según `git diff --stat`) y 8 ficheros sin seguimiento: 7 ya existentes antes de esta
  fase (`tests/Lector.Benchmarks/` con 3 ficheros, `PerformanceEquivalenceTests.cs`,
  `SkipResegmentationTests.cs`, `LoopbackAudioIntegrationTests.cs`,
  `WasapiLoopbackCapture.cs`) más `scripts/linea-base.ps1`, creado para esta fase. El
  listado completo y el resumen del diff están en `git-state.txt` y `manifest.json`;
  los resultados corresponden a `bb4a7fd` **más** ese árbol sucio, no a `HEAD` limpio.
- **Entorno de ejecución:** Microsoft Windows NT 10.0.17763.0 (x64), Windows PowerShell
  5.1.17763.2931; .NET SDK **10.0.404** (único SDK); runtimes `Microsoft.NETCore.App`
  10.0.15 (y 8.0.34), `Microsoft.WindowsDesktop.App` 10.0.15,
  `Microsoft.AspNetCore.App` 10.0.15; workloads **`maui-android` y `maui-windows`
  10.0.110/10.0.100** (origen SDK 10.0.400); Microsoft OpenJDK **17.0.14+7-LTS**;
  Android SDK con plataforma **`android-36`** y build-tools **`36.0.0`**.
- **Dispositivo / emulador:** `adb devices` detecta `129821553C002373` en estado
  **`unauthorized`**; no se puede consultar la versión de Android ni instalar/probar.
  Emulador instalado: **no**. TTS Android: no verificable.
- **TTS Windows:** `System.Speech` 10.0.15 sobre SAPI 5. El registro de 64 bits
  (`HKLM\SOFTWARE\Microsoft\Speech\Voices\Tokens`) muestra **10 tokens de voz**, todos
  locales/nativos (p. ej. `Microsoft Abril Native`, `Microsoft Alvaro Native`);
  `Speech_OneCore` no muestra tokens en esta sesión. El informe de integración del
  2026-12-17 cifraba 32 voces (10 locales + 22 «Online»); la diferencia no se investigó
  en esta fase. Las pruebas reales usaron la voz local `Microsoft Abril Native`.
- **Artefactos de la ejecución:** `tests/artifacts/baseline/20261218-061607-bb4a7fd/`
  (ignorada por Git, igual que `tests/artifacts/`): `manifest.json`, `manifest.md`,
  `git-state.txt`, `entorno.txt`, `logs/` (un log por paso) y `trx/` (6 TRX). Inicio
  local 06:16:07 (−06:00) y fin 06:47:53; duración total **1906,5 s**.
- **Evidencia de integración generada en la misma ventana:**
  `tests/artifacts/integracion/20261218-063548-692106` (integración Core) y
  `tests/artifacts/integracion/20261218-063704-175c78` (integración Windows; 30
  escenarios, uno fallido). Los runs `20261217-*` y los TRX de `TestResults/`
  (2026-12-06 a 2026-12-15) quedan **etiquetados como históricos**; no se borran ni se
  usan como resultado vigente.

### Comando principal ejecutado

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\linea-base.ps1 -IncludeHardwareIntegration
```

El arnés ejecuta, en este orden: 12 restauraciones bloqueadas (`--locked-mode`), 5
compilaciones Release con `-warnaserror` y `--no-restore`, las 6 suites de pruebas en
Release con `--no-restore`, TRX y `--blame-hang` (120 s unitarias, 300 s integración),
las 2 compilaciones Release de `Lector.App` con `-warnaserror`, y la captura de
entorno. `-IncludeHardwareIntegration` incluye la clase D de audio real; sin ella se
ejecuta solo la clase B (como en CI).

## 2. Resultados por paso

### 2.1 Restauraciones y compilaciones de capas

| Paso | Resultado | Duración |
|---|---:|---:|
| 12 restauraciones `dotnet restore --locked-mode` (Shared, Core, Infrastructure, Presentation, Cli y 7 proyectos de pruebas) | ✅ 12/12 salida 0 | 273,8 s en total (primera 139,5 s; resto 6,9–33,3 s) |
| `dotnet build -c Release -v minimal --no-restore -warnaserror` Shared / Core / Infrastructure / Presentation / CLI | ✅ 5/5, 0 errores y 0 advertencias | 25,2 / 7,6 / 103,9 / 43,2 / 76,5 s |

### 2.2 Pruebas (6 suites, Release, con TRX)

| Suite | Tipo / clase | Total | Aprobadas | Fallidas | Omitidas | Duración | Resultado |
|---|---|---:|---:|---:|---:|---:|---|
| `Lector.Core.Tests` | unitaria / A | 652 | 652 | 0 | 0 | 153,5 s | ✅ |
| `Lector.Infrastructure.Tests` | unitaria / A | 182 | 182 | 0 | 0 | 218,7 s | ✅ |
| `Lector.Cli.Tests` | unitaria / A | 84 | 84 | 0 | 0 | 117,5 s | ✅ |
| `Lector.App.Tests` | unitaria / A | 145 | 145 | 0 | 0 | 43,3 s | ✅ |
| `Lector.Integration.Core` | integración / A | 21 | 21 | 0 | 0 | 59,8 s | ✅ |
| `Lector.Integration.Windows` | integración / B+D | 30 | 29 | 1 | 0 | 308,4 s | ❌ D-02 |
| **Total** | | **1114** | **1113** | **1** | **0** | | **1 fallo** |

- Unitarias: **1063/1063** (Core 652 + Infrastructure 182 + CLI 84 + App 145).
- Integración Core (clase A): **21/21**.
- Integración Windows (B+D): **29/30**; la clase B (22) pasó completa y en la clase D
  falló **D-02** (`WindowsAudioOutputIntegrationTests.D02_Pausa_y_reanuda_la_reproduccion_real`).
  No hubo omisiones porque el endpoint de audio está presente.

### 2.3 Compilaciones de la app MAUI (Release, `-warnaserror`)

| Paso | Resultado | Duración | Detalle |
|---|---:|---:|---|
| `Lector.App` Windows (`net10.0-windows10.0.19041.0`, Release) | ❌ salida 1 | 193,3 s | **168 errores XamlC**: 111 `XC0022` y 57 `XC0618` |
| `Lector.App` Android (`net10.0-android`, Release) | ❌ salida 1 | 216,4 s | **168 errores XamlC**: 111 `XC0022` y 57 `XC0618` |

No se generaron APK ni ejecutable nuevos; `src/Lector.App/AppPackages/` solo contiene
artefactos anteriores (2026-12-11) y no se atribuyen a esta ejecución.

## 3. Hallazgos confirmados (archivo y ubicación)

| ID | Hallazgo | Evidencia / ubicación |
|---|---|---|
| F0-01 | **Árbol de trabajo sucio** en `bb4a7fd`: 23 ficheros modificados (+678/−191) y 7 ficheros sin seguimiento previos (más el arnés nuevo). | `tests/artifacts/baseline/20261218-061607-bb4a7fd/git-state.txt`; `git diff --stat` |
| F0-02 | **La compilación Release de `Lector.App` falla en Windows y Android** con las advertencias XamlC elevadas a error (`TreatWarningsAsErrors` en `Directory.Build.props` y `-warnaserror` en el arnés). 168 errores por TFM: `XC0022` (111: «Binding could be compiled… if x:DataType is specified») y `XC0618` (57: propiedades obsoletas `Name` y `HelpText`). Ficheros: `src/Lector.App/Resources/Styles/Templates.xaml` (104), `src/Lector.App/Views/SettingsPage.xaml` (50), `src/Lector.App/Views/HistoryPage.xaml` (7), `src/Lector.App/Views/MainPage.xaml` (7). | `logs/24-build_Lector.App__Windows__Release_.log`, `logs/25-build_Lector.App__Android__Release_.log`; `Templates.xaml:22`, `SettingsPage.xaml:26`, `HistoryPage.xaml:22`, `MainPage.xaml:31`; CI `.github/workflows/ci.yml` compila `-c Release -warnaserror` en los jobs `maui-windows` y `maui-android` |
| F0-03 | **Fallo intermitente de D-02** (clase D): 3 fallos en 4 ejecuciones de hoy (la del baseline más 3 reruns aislados: 2 fallos, 1 paso). Excepción `InvalidOperationException: El reproductor de Windows no pudo pausar la reproducción en curso.` lanzada en `src/Lector.App/Speech/WindowsAudioOutput.cs:174` (tras `_player.Pause()` en la línea 166, cuando `PlaybackState` no es `Paused` ni `None`). El test está en `tests/Lector.Integration.Windows/WindowsAudioOutputIntegrationTests.cs:95-129` (pausa en línea 113). `WindowsAudioOutput.cs` **no** figura entre los ficheros modificados: el comportamiento está en `HEAD`. | `trx/Lector.Integration.Windows.trx`; `tests/artifacts/integracion/20261218-063704-175c78/evidence.jsonl` línea 23; reruns en `20261218-065127-5672ac` (fallo), `20261218-065244-c94285` (fallo) y `20261218-065258-b66c11` (pasó) |
| F0-04 | **No existía manifiesto vigente ni evidencia unificada.** `TestResults/` contiene TRX de 2026-12-06 a 2026-12-15 sin commit ni manifiesto; los runs de integración `20261217-*` son de la sesión anterior. Las cifras documentadas no coinciden entre sí: README declara 1042 pruebas (Core 635, Infrastructure 178, CLI 84, App 145), `docs/estado-de-etapas.md` llega a 973 (2026-12-16, CLI 34) y esta medición real da 1063 unitarias (Core 652, Infrastructure 182, CLI 84, App 145). Las diferencias provienen en parte de los tests nuevos sin confirmar del árbol sucio (`PerformanceEquivalenceTests.cs`, `SkipResegmentationTests.cs`, cambios en `InfrastructureTests.cs`). | `README.md` líneas 68-77; `docs/estado-de-etapas.md` línea 238; `tests/artifacts/baseline/.../manifest.json`; `tests/Lector.Core.Tests/` y `tests/Lector.Infrastructure.Tests/` |
| F0-05 | **Integración Android no ejecutada** (brecha de validación): dispositivo `129821553C002373` en estado `unauthorized`, sin emulador instalado, sin proyecto de pruebas instrumentadas Android. No se registra versión de Android ni proveedor TTS Android. | `entorno.txt`; `logs/adb-devices.txt`; `adb` sin autorizar |
| F0-06 | **Inventario TTS Windows:** el registro actual muestra 10 tokens SAPI 5 locales (`Microsoft Abril Native`, etc.) frente a las 32 voces (10 locales + 22 Online) que cita el informe de integración de 2026-12-17. No se determinó la causa; las pruebas reales de esta ejecución usaron una voz local nativa. | consulta `HKLM\SOFTWARE\Microsoft\Speech\Voices\Tokens`; `docs/informes/integracion-audio-2026-12-17.md` líneas 5-7; `evidence.jsonl` de D-21 |

## 4. Riesgos no reproducidos y cómo probarlos

| Riesgo | Estado en esta línea base | Cómo probarlo |
|---|---|---|
| Integración real Android (TTS, reproducción, limpieza, ciclo de vida) | No reproducido / no ejecutado: sin dispositivo autorizado ni emulador | Autorizar el dispositivo (`adb devices` debe mostrar `device`), consultar `adb shell getprop ro.build.version.release`; instalar/emulador y ejecutar pruebas instrumentadas de TTS, lectura larga, pausa/reanudación, saltos, cancelación y segundo plano. Requiere resolver antes F0-02 para poder empaquetar Release |
| Fallo de D-02 como carrera de `PauseAsync` | Reproducido intermitentemente (3/4); causa exacta (transición asíncrona de `MediaPlayer` frente a lectura inmediata de `PlaybackState`, o estado `Playing`/transitorio) no confirmada | Repetir D-02 aislado N veces en varios endpoints/equipos, instrumentar el estado devuelto tras `_player.Pause()` y comprobar si esperar la transición elimina el fallo sin ocultar un error real |
| Escenario combinado pausa + salto + cancelación + reinicio (mencionado en el informe de integración como bloqueo histórico del host) | No reproducido en esta ejecución; la ruta individual B pasó | Prueba acotada con volcado/stacks y `--blame-hang`, primero en Core con dobles deterministas y luego en Windows con SAPI/MediaPlayer; no combinar en una sola sesión sin aislamiento |
| Continuidad y calidad perceptual (silencios entre fragmentos, naturalidad) | No evaluado. El loopback de la clase D en endpoint virtual registró discontinuidades y fotogramas ausentes (D-20: 10 discontinuidades, 4704 fotogramas ausentes; D-21: 39 discontinuidades, 59040 ausentes), por lo que este entorno no permite afirmar ausencia de huecos | Medición loopback en hardware real y matriz de escucha manual por plataforma/voz/velocidad; comparar duración activa y silencios con criterios acústicos, no solo de estado |
| App MAUI en ejecución (Windows unpackaged / Android) | No ejecutado; además Release no compila (F0-02) y el runtime Windows App 1.8 no está disponible a nivel de máquina (limitación ya documentada) | Tras corregir F0-02, publicar/instalar la app en Windows con Windows App Runtime 1.8 y en dispositivo Android; smoke test de arranque, lectura, pausa, cierre y reapertura |
| Conteo de voces SAPI (10 vs 32) | Observado, no explicado | Enumerar voces con `System.Speech` (64 y 32 bits), `Speech_OneCore` y el panel de voz del sistema; registrar cuáles son locales y cuáles de nube antes de declarar offline |
| Compilación Release verde en CI (jobs `maui-windows`/`maui-android`) | No reproducido en runners de GitHub; localmente falla F0-02 con el mismo comando del workflow | Ejecutar el workflow en un PR tras corregir F0-02 o reproducir con SDK/workload fijados; no declarar CI verde sin ese run |

## 5. Diseño de la corrección (Fase 0)

Esta fase **no corrige defectos de producto**: congela y mide el estado inicial. El
diseño aplicado es:

1. Arnés reproducible `scripts/linea-base.ps1` (PowerShell 5.1) que:
   - captura `git rev-parse HEAD`, rama, `git status --short`, `git diff --stat` y
     ficheros sin seguimiento;
   - captura versiones de .NET, runtimes, workloads, SO, JDK/SDK y `adb devices`;
   - ejecuta restauraciones bloqueadas, compilaciones Release con `-warnaserror`,
     las 6 suites con TRX y watchdog, y las compilaciones MAUI Release;
   - guarda un log por paso, duración y código de salida, y genera `manifest.json` y
     `manifest.md`; la carpeta de artefactos se nombra por fecha y commit corto;
   - devuelve 1 si algún paso falla o falta su TRX. Un primer lanzamiento con un fallo
     de invocación de comandos en PowerShell 5.1 se abortó y se descartó antes de esta
     ejecución; el run válido es el `20261218-061607-bb4a7fd`.
2. Los fallos encontrados (F0-02, F0-03) se registran como hallazgos de la línea base y
   pasan a ser entradas de las fases siguientes; no se aplican parches que alteren el
   estado congelado.
3. La evidencia cruda queda en `tests/artifacts/baseline/<run>/` (ignorada por Git) y
   este informe es el documento versionado que la identifica.

## 6. Archivos que se modifican / crean y motivo

| Archivo | Estado | Motivo |
|---|---|---|
| `scripts/linea-base.ps1` | Nuevo (sin seguimiento) | Arnés reproducible de línea base (git, entorno, restore, builds Release, pruebas, manifiesto) |
| `docs/informes/linea-base-2026-12-18.md` | Nuevo | Este informe y manifiesto de la ejecución |
| `docs/estado-de-etapas.md` | Modificado (nuestra intervención solo añade la sección de línea base; el fichero ya tenía cambios previos sin confirmar) | Dejar el estado vigente enlazado a la evidencia medida; no se tocaron secciones históricas |
| `tests/artifacts/baseline/20261218-061607-bb4a7fd/` | Generado (ignorado por Git) | Manifiesto, logs y TRX de la ejecución |
| `tests/artifacts/integracion/20261218-*` | Generado (ignorado por Git) | Evidencia JSONL/WAV de las suites de integración ejecutadas en la línea base |

No se modificaron `src/`, `tests/`, `LectorInteligente.sln`, `.github/` ni el README;
los 23 ficheros sucios preexistentes no se tocaron, revirtieron ni confirmaron.

## 7. Pruebas añadidas

Ninguna prueba xUnit nueva de producto en esta fase. Se ejecutaron las suites
existentes, incluidas las nuevas que ya estaban sin seguimiento en el árbol
(`PerformanceEquivalenceTests.cs`, `SkipResegmentationTests.cs`, los tests de loopback
y cambios de `InfrastructureTests.cs`), sin eliminar ninguna prueba previa.

## 8. Comandos ejecutados y resultado real

| Comando | Resultado real |
|---|---|
| `powershell -NoProfile -ExecutionPolicy Bypass -File scripts\linea-base.ps1 -IncludeHardwareIntegration` | Salida 1: 12/12 restauraciones, 5/5 builds de capas, 6 suites con **1113/1114** (1 fallo D-02), 0/2 builds MAUI Release; 1906,5 s; manifiesto en `tests/artifacts/baseline/20261218-061607-bb4a7fd/` |
| `dotnet --version` | `10.0.404` |
| `dotnet workload list` | `maui-android 10.0.110/10.0.100`, `maui-windows 10.0.110/10.0.100` |
| `adb devices` | `129821553C002373 unauthorized` |
| Consulta de `jdk-17\release` y directorios Android SDK | JDK `17.0.14+7-LTS`; plataforma `android-36`; build-tools `36.0.0` |
| `dotnet test tests\Lector.Integration.Windows\Lector.Integration.Windows.csproj -c Release --no-build -v minimal --filter "FullyQualifiedName~D02_Pausa_y_reanuda"` (3 repeticiones) | FALLO (64,7 s), FALLO (6,4 s), PASA (22,8 s); 2 fallos de 3 en aislamiento |

El detalle de los 25 pasos del arnés (incluidos todos los logs y TRX) está en
`tests/artifacts/baseline/20261218-061607-bb4a7fd/manifest.md` y `manifest.json`.

## 9. Riesgos residuales

- La línea base es **roja** en dos compuertas: la compilación Release de la app MAUI
  (F0-02, bloqueante para Release y para CI `maui-*`) y D-02 (F0-03, integración de
  audio Windows clase D). No se declara el proyecto listo para Release.
- Los resultados corresponden al árbol sucio; si se confirma o modifica posteriormente,
  la comparación con esta línea base debe hacerse contra el run
  `20261218-061607-bb4a7fd` y no contra `HEAD` limpio.
- La evidencia cruda (TRX, logs, JSONL, WAV) está en carpetas ignoradas por Git; solo
  el informe y el estado quedan versionados. Reproducir la ejecución requiere el mismo
  perfil de entorno (SDK, workloads, JDK, Android SDK y endpoint de audio).
- El endpoint de audio virtual marca discontinuidades y pérdidas; no sirve para
  certificar calidad perceptual ni ausencia de silencios.
- Android sigue sin evidencia de ejecución; el dispositivo conectado está sin
  autorizar y no hay emulador.

## 10. Criterios de aceptación (Fase 0 / plan §3.1)

| Criterio | Estado |
|---|---|
| Existe informe de baseline con commit, árbol de trabajo, SDK, plataformas, comandos y resultados | ✅ `docs/informes/linea-base-2026-12-18.md` |
| Manifiesto con suite, comando, duración, total, aprobadas, fallidas y omitidas; artefactos asociados a la ejecución | ✅ `manifest.json`/`manifest.md` en `tests/artifacts/baseline/20261218-061607-bb4a7fd/`; integración en `tests/artifacts/integracion/20261218-*` |
| Separar unitarias, integración Core, integración Windows, integración Android y manuales perceptuales | ✅ unitarias 4 suites; integración Core A; integración Windows B+D; Android y perceptuales registradas como no ejecutadas con motivo |
| Etiquetar resultados antiguos como históricos sin borrarlos | ✅ TRX de `TestResults/` y runs `20261217-*` etiquetados como históricos en este informe y en `docs/estado-de-etapas.md` |
| Compilación Release de la app verde | ❌ **No cumplido**: 168 errores XamlC en Windows y 168 en Android (F0-02) |
| Todas las suites ejecutadas en verde | ❌ **No cumplido**: D-02 falla 3 de 4 veces (F0-03) |
| Integración Android real | ⚠️ **No cumplida**: `unauthorized` y sin emulador (F0-05) |
| Pruebas manuales perceptuales | ⚠️ **No cumplidas**: requieren escucha humana y hardware real |

**Cierre de la fase:** el criterio de cierre documental de la Fase 0 («existe un
informe de baseline que identifica commit, árbol de trabajo, SDK, plataformas,
comandos y resultados; cada artefacto está asociado a esa ejecución») queda cumplido.
Las compuertas de calidad evaluadas quedan registradas en rojo, sin ocultar ni sustituir
resultados.

## 11. Resumen del diff

- **Nuevos:** `scripts/linea-base.ps1`, `docs/informes/linea-base-2026-12-18.md`.
- **Modificado:** `docs/estado-de-etapas.md` (nuestra intervención se limita a añadir
  la sección «Línea base verificable (2026-12-18, Fase 0)»; el fichero ya estaba sucio).
- **Generado e ignorado por Git:** `tests/artifacts/baseline/20261218-061607-bb4a7fd/`
  (manifiesto, logs, TRX) y `tests/artifacts/integracion/20261218-*` (JSONL, WAV).
- **Sin cambios:** `src/`, `tests/` (salvo los ficheros preexistentes ya sucios),
  solución, CI y README. No se confirmó ni revirtió ningún cambio del árbol.
