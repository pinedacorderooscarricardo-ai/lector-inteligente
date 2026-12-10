# Pruebas automatizadas de Lector.App y CI (PROMPT 04)

**Fecha:** 2026-12-09
**Alcance:** ViewModel de la app MAUI, servicios de aplicación y flujo de integración continua.
**Validación:** 4 suites en verde y compilación MAUI Windows/Android. Sin prueba en dispositivo.

## 1. Diagnóstico inicial de cobertura

`Lector.App` no tenía pruebas: ni `tests/Lector.App.Tests`, ni CI, ni cobertura de sus
ViewModels y servicios. `MainViewModel` (~841 líneas) concentraba estado de UI,
persistencia, catálogo de voces, perfiles, importación y comandos.

## 2. Componentes que siguen sin pruebas ejecutables

Glue de plataforma no ejecutable en `net10.0` sin dispositivo o UI: vistas XAML,
`MainPage.xaml.cs`, `App.xaml.cs`, `AppShell`, `MauiProgram`, `MauiSpeechEngine`,
`AndroidSpeechSynthesizer`, `AndroidAudioOutput`, `WindowsSpeechSynthesizer`,
`WindowsAudioOutput` y los bootstraps de `Platforms/*`. Los servicios reales
(`Clipboard`, `FilePicker`, `MainThread`) tampoco se ejercitan: las pruebas inyectan
los delegados opcionales del constructor.

## 3. Proyecto creado

`tests/Lector.App.Tests` (net10.0, xUnit 2.9.2, sin Moq). Como `Lector.App` solo tiene
TFM Android/Windows, el proyecto de prueba usa los paquetes MAUI 10.0.110 con activos
`net10.0` (`Microsoft.Maui.Controls.Core`, `Microsoft.Maui.Essentials`) y enlaza
`MainViewModel.cs` como fuente. El puente está documentado en el csproj y se añadió a
la solución y a la restauración bloqueada de `scripts/verificar.ps1`.

## 4. Archivos nuevos

- `tests/Lector.App.Tests/Lector.App.Tests.csproj`
- `tests/Lector.App.Tests/GlobalUsings.cs`
- `tests/Lector.App.Tests/Fakes.cs`, `Wait.cs`
- `tests/Lector.App.Tests/MainViewModelTests.cs`
- `tests/Lector.App.Tests/MainViewModelVoiceTests.cs`
- `tests/Lector.App.Tests/MainViewModelPlaybackTests.cs`
- `tests/Lector.App.Tests/MainViewModelProfileTests.cs`
- `tests/Lector.App.Tests/MainViewModelImportTests.cs`
- `tests/Lector.App.Tests/packages.lock.json`
- `.github/workflows/ci.yml`

## 5. Archivos modificados

- `LectorInteligente.sln` (nuevo proyecto)
- `scripts/verificar.ps1` (8 proyectos con lock + paso de pruebas de la App)

## 6. Pruebas implementadas (69)

- **22** `MainViewModelTests`: carga/validación/recorte de preferencias, selectores
  desconocidos, fallo de preferencias y perfiles al arrancar, perfil activo,
  persistencia de setters (incluida la carrera con error), clamp de
  velocidad/volumen/tono, PropertyChanged y su marshalizado.
- **15** `MainViewModelVoiceTests`: restauración de voz, filtro offline, carga
  única/forzada, bloqueo durante reproducción, errores, reconciliación, concurrencia
  de cargas y selecciones, detalles de la voz.
- **14** `MainViewModelPlaybackTests`: CanExecute, pausa/reanudación/stop/toggle,
  eventos de estado y error, cancelación y captura del `ReadingRequest`
  (voz, rate, volumen, tono, cultura, contenido, opciones).
- **9** `MainViewModelProfileTests`: guardar (crear/actualizar), duplicar, eliminar,
  aplicar (con supresión de persistencia de voz), errores y CanExecute.
- **9** `MainViewModelImportTests`: éxito/error/cancelación, limpieza de error,
  `IsBusy`, metadatos del archivo solo mientras el texto no se edita, pegado válido/nulo.

## 7. Resultados de compilación

- Restauración bloqueada: OK en los 8 proyectos con `packages.lock.json`.
- `dotnet build --no-restore -warnaserror`: 0 advertencias, 0 errores en las 4 suites.
- MAUI: `Lector.App` Windows y Android compilan (0 errores).

## 8. Resultados de ejecución

| Suite | Resultado |
|---|---|
| `Lector.Core.Tests` | 426/426 |
| `Lector.Infrastructure.Tests` | 139/139 |
| `Lector.Cli.Tests` | 23/23 |
| `Lector.App.Tests` | 69/69 |
| **Total** | **657/657** |

## 9. Cobertura anterior y nueva

Antes: 0 casos sobre `Lector.App`. Después: 69 casos sobre `MainViewModel`. La UI y
los adaptadores de plataforma siguen fuera del alcance de las pruebas unitarias.

## 10. Configuración de integración continua

`.github/workflows/ci.yml`:
- `net10`: restauración `--locked-mode`, build `-warnaserror`, las 4 suites con TRX y
  subida del artefacto.
- `maui-windows` y `maui-android`: solo compilación de ambos TFM.

## 11. Problemas pendientes

- Un artefacto `obj` de Android quedó bloqueado en este equipo (acceso denegado
  incluso para `cmd`/`icacls`, sobrevive a la limpieza). El build Android ya había
  terminado correctamente antes; es un bloqueo del entorno, no del código.
- Falta la prueba de UI real y de audio en dispositivo.

## 12. Limitaciones multiplataforma

`FilePicker`, `Clipboard`, `MainThread`, XAML, WinRT y las APIs de Android no son
ejecutables en net10.0: se validan por compilación de ambos TFM. Las pruebas de
hardware quedan separadas y no se declaran ejecutadas.
