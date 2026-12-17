# Auditoría de deuda técnica — informe final

**Fecha:** 2026-12-14
**Alcance:** solución completa (`Lector.Shared`, `Lector.Core`, `Lector.Presentation`,
`Lector.Infrastructure`, `Lector.Cli`, `Lector.App`, las cuatro suites de pruebas,
scripts de verificación, CI y documentación).
**Punto de partida:** instantánea Git `132c9e4499282b2828f5ef9747a4cb6e0bc75576`
(sobre el HEAD previo `1e9d27d`), que conserva los cambios previos del árbol de
trabajo. La documentación de la auditoría anterior registraba **727/727** pruebas
(465 Core + 151 Infrastructure + 25 CLI + 86 App) el 2026-12-13.
**Método:** diagnóstico estructural, refactorización en fases con compilación y
pruebas tras cada cambio, y verificación final ejecutada realmente en este equipo
(.NET SDK 10.0.404, Windows). No se declara ninguna prueba que no se haya ejecutado.

## 1. Resumen ejecutivo

| Indicador | Antes (instantánea `132c9e4`) | Después (2026-12-14) |
|---|---|---|
| `MainViewModel` | 1 161 líneas, 6 responsabilidades | 935 líneas + 5 coordinadores (715 líneas) con APIs orientadas a operaciones |
| Superficie pública de `MainViewModel` | 69 miembros públicos | 69 miembros públicos; mismos nombres y firmas enlazables por XAML (los comandos pasan de `Command` de MAUI a `ICommand` propio; el constructor solo añade parámetros opcionales) |
| Dependencia de MAUI en `Lector.Presentation` | 2 paquetes directos (`Microsoft.Maui.Controls.Core`, `Microsoft.Maui.Essentials` 10.0.110) | 0 paquetes; `packages.lock.json` de 148 líneas / 6 289 B a 16 líneas / 274 B; 0 referencias `Microsoft.Maui` |
| `packages.lock.json` de `Lector.App.Tests` | 246 líneas con paquetes MAUI transitivos | 114 líneas, 0 referencias `Microsoft.Maui` |
| `VoiceManager` | 646 líneas | 222 líneas + 4 colaboradores (`VoiceEngineRegistry` 100, `VoiceVerificationService` 225, `VoiceCatalogReader` 119, `VoicePersistence` 152); superficie pública intacta |
| Pruebas | 727 documentadas; la instantánea del árbol incluía además 10 pruebas previas de coordinación de motores | **755/755** medidas: 466 Core + 161 Infrastructure + 25 CLI + 103 App (18 regresiones nuevas: 17 de coordinadores + 1 de pureza de capa) |
| Análisis estático (`AnalysisMode=Recommended`) | Primera pasada tras el refactor estructural: 30 hallazgos únicos en Shared/Core/Infrastructure/Presentation; 4 más al ampliar a CLI | 17 hallazgos únicos restantes (17 corregidos, 0 suprimidos), todos documentados como deuda aceptada |
| Compilaciones `-warnaserror` | 0 advertencias / 0 errores en las capas net10.0 | 0 advertencias / 0 errores en Shared, Core, Infrastructure, Presentation, CLI y las cuatro suites; `Lector.App` Windows verificado (ver §7) |
| Restauración bloqueada | 9 proyectos con `packages.lock.json` | 9/9 en `--locked-mode` |
| Guardas de arquitectura | UI, presentación, CLI y grafo de proyectos | Añadida pureza de `Lector.Presentation` (sin paquetes ni tipos MAUI); `scripts/comprobar-capas.ps1` EXIT=0 |
| Dispositivo/emulador | Pendiente (sin hardware) | Sigue pendiente: el audio real y la continuidad entre fragmentos no se han medido |

No se eliminó ninguna funcionalidad, no se cambiaron frameworks ni arquitectura de
forma injustificada, no se sustituyeron motores nativos, no se duplicaron servicios,
no se introdujeron dependencias circulares y no se suprimieron advertencias ni pruebas.

## 2. Fases ejecutadas (11 fases)

| Fase | Trabajo realizado | Evidencia |
|---|---|---|
| 1. Línea base y preservación | Inventario del árbol, reparación de metadatos Git, instantánea `132c9e4` para comparar sin perder cambios previos del usuario; línea base documentada 727/727. | `git archive` de la instantánea; ningún archivo de usuario eliminado; comparación antes/después. |
| 2. Congelación del contrato de `MainViewModel` | Verificación de los 69 miembros públicos y de los enlaces XAML antes de extraer lógica; conservación literal de mensajes de estado, glifos, etiquetas, claves de preferencias y orden de validaciones del constructor. | Comparación de miembros públicos (69/69); `MainViewModelTests`, `MainViewModelVoiceTests`, `MainViewModelProfileTests`, `MainViewModelPlaybackTests`, `MainViewModelImportTests` y `MainViewModelPresentationTests` en verde. |
| 3. Extracción de coordinadores de presentación | `MainViewModel` delega en `PlaybackPresentationCoordinator`, `ReaderSettingsCoordinator`, `DocumentImportCoordinator`, `VoicePresentationCoordinator` y `ProfilePresentationCoordinator`. `VoicePresentationCoordinator` conserva las compuertas de carga/selección y comparte la compuerta de selección con perfiles; estado y reversión siguen ocurriendo dentro de la compuerta para preservar el orden de la carrera original. | `src/Lector.Presentation/Coordination/`; `MainViewModel` 1 161 → 935 líneas; 17 pruebas nuevas en `tests/Lector.App.Tests/CoordinationTests.cs`. |
| 4. Presentación independiente de MAUI | Se añadieron puertos `IClipboardService`, `IFilePickerService` e `IUiDispatcher` en `Lector.Presentation.Platform` y `ViewModelCommand` (`ICommand` con ejecución asíncrona sin bloquear) en `Lector.Presentation.Input`. Se eliminaron los paquetes MAUI y el `using` global de MAUI de la presentación y de las pruebas; `Lector.App/Platform/MauiPlatformServices.cs` aporta las implementaciones reales y `MauiProgram` cablea una factoría explícita del ViewModel. Los parámetros opcionales nuevos del constructor quedan al final y con alternativas inocuas para no romper llamadas existentes. | `Lector.Presentation.csproj` sin `PackageReference`; locks regenerados; `App.Tests` compila sin paquetes MAUI; `MauiProgram` con factoría explícita. |
| 5. Refactor de `VoiceManager` | División en `VoiceEngineRegistry`, `VoiceVerificationService`, `VoiceCatalogReader` y `VoicePersistence` conservando la fachada pública completa: eventos, registro de motores, verificación con caché de 10 min (válida) / 1 min (audio inválido), no cacheo de fallos/timeouts, versión de verificación anti-repoblación obsoleta, selección offline y CRUD/aplicación de perfiles. | `src/Lector.Infrastructure/Voice/`; `VoiceManager` 646 → 222 líneas; `Lector.Infrastructure.Tests` 161/161 (incluye `EngineCoordinationTests`). |
| 6. Pruebas de regresión y guardas de arquitectura | 17 pruebas directas de los coordinadores extraídos; prueba `Presentation_DeclaresNoPackagesAndDoesNotReferenceMaui` en `LayerBoundariesTests`; `Assert-PresentationPurity` en `scripts/comprobar-capas.ps1` que rechaza `PackageReference` MAUI y `using`/tipos `Microsoft.Maui` en la capa. | Suite App 103/103 (86 + 17); Core 466/466 (465 + 1); `comprobar-capas.ps1` EXIT=0 con «Pureza de la presentacion (sin paquetes ni tipos MAUI): correcta». |
| 7. Pequeños saneamientos guiados por analizadores | Cambios sin alterar comportamiento: `LocalStore` con `CultureInfo.InvariantCulture` (CA1305 ×2), acceso indexado en `ProfilePresentationCoordinator` (CA1826), `SymbolProcessor.Transform` estático (CA1822), `string.Contains` en lugar de `IndexOf >= 0` (CA2249 ×4), tipos concretos en métodos privados (CA1859 ×5), `CancellationToken.None` explícito en `DirectSpeechPlaybackEngine` y en la limpieza/cancelación de CLI (CA2016 ×4). | `-warnaserror` 0/0; analizadores 30 → 16 en las cuatro capas y 1 aceptado en CLI tras corregir 3 de 4. |
| 8. Configuración de estilo y análisis estático | Nuevo `.editorconfig` con convenciones de formato y nombres como sugerencias, sin `severity = none/silent` ni supresiones. El análisis `AnalysisMode=Recommended`/`AnalysisLevel=latest` se ejecuta aparte (no se activa globalmente para no convertir hallazgos de API/rendimiento en fallos de `-warnaserror` sin decisión). Los 17 hallazgos restantes están clasificados en §4. | `.editorconfig`; pasada de análisis documentada en §4 y §7; 0 `pragma warning disable` nuevos. |
| 9. Preservación funcional y de límites | Sin cambios en presupuestos de PDF/EPUB/DOCX/RTF, verificación offline real, caché LRU del análisis de código, protección de recursión/anidación, soporte SAPI de la CLI ni en la prohibición de ejecutar código importado. No se modificaron interfaces públicas de Core/Shared/Infrastructure (la única superficie ampliada es el constructor de `MainViewModel` con parámetros opcionales). | Las cuatro suites existentes pasan íntegras (755/755) además de los guards de capas; no se tocaron los extractores ni los contratos públicos. |
| 10. Compilación de aplicaciones y deuda de plataforma | `MauiProgram` y los servicios de plataforma se validaron con la compilación Windows real; se intentó de nuevo Android y se documenta el resultado real (ver §7). Sin dispositivo/emulador no se pueden validar audio real ni continuidad audible. | `dotnet build src/Lector.App -f net10.0-windows10.0.19041.0 -warnaserror`; resultado Android en §7. |
| 11. Documentación y cierre | Actualización de `README.md`, `docs/arquitectura/ARQUITECTURA.md`, `docs/estado-de-etapas.md` y este informe final con evidencia medida y limitaciones. | Enlaces y cifras revisados contra las ejecuciones de esta sesión. |

## 3. Decisiones de diseño que preservan comportamiento

- **Coordinadores con estado real, no fachada:** cada coordinador posee su estado y
  lógica (compuertas, reconciliación de voz, persistencia de ajustes, pegado/importación,
  presentación del botón único); `MainViewModel` conserva solo el contrato enlazado y la
  orquestación de actualizaciones visibles.
- **Carreras de selección de voz/perfil:** `VoicePresentationCoordinator` y
  `ProfilePresentationCoordinator` comparten la misma `SemaphoreSlim`; el estado de éxito y
  la reversión ocurren dentro de la compuerta, igual que en el flujo original, para que una
  selección anterior que termina tarde no pise el resultado de la última
  (`VoiceSelection_ConcurrentChanges_LastOneWins` sigue pasando).
- **Puertos de plataforma sin MAUI:** la presentación depende de `IClipboardService`,
  `IFilePickerService` e `IUiDispatcher`. En producción `MauiProgram` entrega
  `MauiClipboardService`, `MauiFilePickerService` y `MauiUiDispatcher`; en pruebas se
  inyectan delegados/fakes. Los delegados explícitos del constructor mantienen prioridad y
  los parámetros nuevos son opcionales con alternativas inocuas.
- **`ViewModelCommand`:** implementa `ICommand`; `Execute` no revalida `CanExecute` (igual
  que MAUI: el control ya lo hizo y las pruebas síncronas esperan ejecución inmediata), y
  `ChangeCanExecute` reevalúa el estado enlazado.
- **`VoiceManager`:** sigue siendo el único punto de entrada de `IVoiceCatalog` y
  `IVoiceProfileStore`; los colaboradores son internos de la implementación y conservan la
  caché temporal, la invalidación por versión y la verificación de audio real.

## 4. Análisis estático: resultados y deuda aceptada

Comando ejecutado por proyecto fuente:

```powershell
dotnet build <proyecto> -c Debug --no-restore --disable-build-servers --no-incremental `
  -p:AnalysisMode=Recommended -p:AnalysisLevel=latest -v minimal
```

Resultado: **0 errores**; en Shared/Core/Infrastructure/Presentation se detectaron
**30 hallazgos únicos** antes de los saneamientos y quedan **16**. Al ampliar la pasada a
CLI se detectaron 4 hallazgos más (3 CA2016 y 1 CA1304): los 3 CA2016 se corrigieron y
queda 1 CA1304. Total final: **17 hallazgos únicos**, **0 suprimidos**.

| Regla | Restantes | Ubicación / motivo de aceptación |
|---|---:|---|
| CA1001 | 2 | `SpeechEngineCoordinator.EngineGate` (compuerta por motor en un diccionario vivo mientras viva el coordinador) y `VoicePresentationCoordinator` (compuertas de carga/selección). No se liberan a propósito: `MainViewModel.Dispose` documenta que liberar semáforos con operaciones pendientes provocaría `ObjectDisposedException`; `SemaphoreSlim` sin `AvailableWaitHandle` no asigna recurso no administrado. |
| CA1716 | 5 | `Lector.Shared.Enums/Models/Errors` (palabra reservada en otros lenguajes), `IPreferencesStore.Get<T>` e `ISpeechEngine.Stop()`. Renombrar rompería interfaces públicas y consumidores; no se cambia sin migración acordada. |
| CA1512 | 4 | `AdaptivePrefetchController` (2) e `ImportBudget` (2): validaciones explícitas con `ArgumentOutOfRangeException`; cambiar a `ThrowIf...` modernizaría el estilo pero alteraría el mensaje localizado de la excepción sin beneficio funcional. |
| CA1068 | 4 | `DirectSpeechPlaybackEngine.RunAsync` y tres métodos de `DocumentImporter`: `CancellationToken` no va al final; cambiar el orden rompería llamadas internas/consumidores y no aporta comportamiento. |
| CA1822 | 1 | `VoiceManager.IsOffline`: debe ser propiedad de instancia porque forma parte de `IVoiceCatalog`; no puede ser estática. |
| CA1304 | 1 | `SapiSpeechEngine.GetInstalledVoices()` sin `CultureInfo`: llamar a la sobrecarga con cultura filtra las voces instaladas por idioma; se necesita enumerar todas las voces locales del sistema para conservar el comportamiento de la CLI. |

Los hallazgos corregidos (17): CA1305 ×2, CA1826 ×1, CA1822 ×1, CA2249 ×4, CA1859 ×5,
CA2016 ×4 (1 en Core, 3 en CLI). Ninguno requirió suprimir diagnósticos.

## 5. Deuda aceptada y riesgos residuales

1. **Semáforos de vida del proceso (CA1001):** ver §4. No se añadió `IDisposable` a los
   coordinadores para no cambiar el ciclo de vida ni exponer `ObjectDisposedException` en
   cierres con operaciones en curso.
2. **Nombres públicos heredados (CA1716) y orden de parámetros (CA1068):** se preservan
   por compatibilidad de API; cualquier cambio sería una migración de contrato aparte.
3. **Validaciones con mensaje propio (CA1512):** se mantienen por estabilidad de mensajes.
4. **Sin dispositivo/emulador:** no se ha medido el audio real ni los silencios entre
   fragmentos; la compilación no sustituye esa prueba. `scripts/validacion-audio-dispositivo.ps1`
   sigue siendo el procedimiento pendiente.
5. **Android:** ver el resultado real de la compilación en §7; el empaquetado Android ha
   agotado el tiempo en este entorno en intentos anteriores. No se declara verificado si no
   completa.
6. **Artefactos históricos:** la carpeta `installer/` y la imagen de referencia de la raíz
   siguen sin versionar tal como estaban; no se tocaron.

## 6. Archivos nuevos y modificados relevantes

- **Nuevos:** `src/Lector.Presentation/Platform/PlatformServices.cs`,
  `src/Lector.Presentation/Input/ViewModelCommand.cs`,
  `src/Lector.Presentation/Coordination/{PlaybackPresentationCoordinator,ReaderSettingsCoordinator,DocumentImportCoordinator,VoicePresentationCoordinator,ProfilePresentationCoordinator}.cs`,
  `src/Lector.App/Platform/MauiPlatformServices.cs`,
  `src/Lector.Infrastructure/Voice/{VoiceEngineRegistry,VoiceVerificationService,VoiceCatalogReader,VoicePersistence}.cs`,
  `tests/Lector.App.Tests/CoordinationTests.cs`, `.editorconfig`, este informe.
- **Modificados:** `src/Lector.Presentation/ViewModels/MainViewModel.cs`,
  `src/Lector.Presentation/Lector.Presentation.csproj`,
  `src/Lector.Presentation/packages.lock.json`,
  `src/Lector.Infrastructure/Voice/VoiceManager.cs`,
  `src/Lector.App/MauiProgram.cs`,
  `tests/Lector.App.Tests/GlobalUsings.cs`,
  `tests/Lector.App.Tests/packages.lock.json`,
  `tests/Lector.Core.Tests/LayerBoundariesTests.cs`,
  `scripts/comprobar-capas.ps1`, `README.md`,
  `docs/arquitectura/ARQUITECTURA.md`,
  `docs/arquitectura/ADR-0001-stack-y-arquitectura.md`,
  `docs/estado-de-etapas.md` y este informe.
- **Ajustes puntuales de analizadores:** `LocalStore.cs`, `ProfilePresentationCoordinator.cs`,
  `SymbolProcessor.cs`, `ExpressionNarrator.cs`, `ExpressionStatementParser.cs`, `Lexer.cs`,
  `FunctionParser.cs`, `LinguisticSegmenter.cs`, `TextProcessor.cs`, `PdfTextExtractor.cs`,
  `DirectSpeechPlaybackEngine.cs`, `PlaybackSession.cs` y `SapiSpeechEngine.cs`.

## 7. Verificación (ejecutada el 2026-12-14, SDK 10.0.404)

| Comprobación | Resultado |
|---|---|
| `dotnet restore <9 proyectos> --locked-mode --disable-build-servers` | ✅ 9/9 sin NU1004; locks de Presentation y App.Tests sin MAUI |
| `dotnet build` con `-warnaserror` de Shared, Core, Infrastructure, Presentation, CLI | ✅ 0 errores, 0 advertencias en los cinco |
| `dotnet build` con `-warnaserror` de Core.Tests, Infrastructure.Tests, Cli.Tests, App.Tests | ✅ 0 errores, 0 advertencias en los cuatro |
| `dotnet test tests/Lector.Core.Tests` (`--no-build`) | ✅ **466/466** |
| `dotnet test tests/Lector.Infrastructure.Tests` (`--no-build`) | ✅ **161/161** |
| `dotnet test tests/Lector.Cli.Tests` (`--no-build`) | ✅ **25/25** |
| `dotnet test tests/Lector.App.Tests` (`--no-build`) | ✅ **103/103** |
| Total de pruebas | ✅ **755/755** (0 errores, 0 omitidas) |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0: UI, presentación (pureza sin MAUI), CLI y grafo de referencias |
| `Lector.App` Windows (`net10.0-windows10.0.19041.0`, `-warnaserror`) | ✅ 0 errores, 0 advertencias (2026-12-14; `Lector.App -> bin\Debug\net10.0-windows10.0.19041.0\win-x64\Lector.App.dll`, 1 min 49 s) |
| `Lector.App` Android (`net10.0-android`, `-warnaserror`) | ⚠️ No verificada en esta pasada: el reintento 2026-12-14 compiló hasta `Lector.App.dll` (`net10.0-android`) sin errores y se detuvo a los 5 min en el empaquetado; el intento 2026-12-13 agotó 20 min. Última compilación Android correcta registrada: 2026-12-11. |
| Análisis `AnalysisMode=Recommended` en Shared/Core/Infrastructure/Presentation/CLI | ✅ 0 errores; 17 hallazgos únicos documentados en §4, 0 suprimidos |
| Pruebas en dispositivo/emulador | ⚠️ No realizadas: no hay dispositivo ni emulador conectado; audio real y continuidad audible pendientes |

La suma **755 = 466 + 161 + 25 + 103** se desglosa así respecto a la línea base
documentada de 727: **+10** pruebas previas de coordinación de motores que ya estaban en
la instantánea del árbol de trabajo (no incluidas en la cifra de 727 del informe del
2026-12-13) y **+18** pruebas de regresión añadidas en esta refactorización (17 de
coordinadores + 1 de pureza de capa). No se eliminó ni se omitió ninguna prueba.

## 8. Conclusión

La deuda estructural principal quedó resuelta sin cambiar el comportamiento observable:
`MainViewModel` está dividido en coordinadores reales con contrato enlazado preservado,
`Lector.Presentation` ya no depende de paquetes ni tipos MAUI y puede compilarse y probarse
con la BCL, `VoiceManager` conserva su fachada sobre colaboradores especializados y las
pruebas aumentaron de 727 documentadas a **755/755** verificadas. Los 17 hallazgos de
analizadores restantes son deudas de compatibilidad o estilo documentadas, no supresiones.
La validación en dispositivo/emulador y el estado real de Android se mantienen como las
limitaciones explícitas descritas en §5 y §7.
