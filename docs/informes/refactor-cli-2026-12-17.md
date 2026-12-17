# Refactorización arquitectónica de la CLI

Fecha: 2026-12-17 · Rama: `trabajo/cli` · Alcance: `src/Lector.Cli`, `tests/Lector.Cli.Tests` y documentación.

Este informe cubre la ejecución combinada de los prompts «Refactorización arquitectónica de la CLI»
y «Refactorización integral de la CLI»: el segundo audita lo que quedaba pendiente del primero en
vez de rehacer lo hecho.

## 1. Diagnóstico inicial

Antes del cambio, la CLI era funcional pero su capa de presentación concentraba todas las
responsabilidades en `Program.cs` (585 líneas, clase estática):

| Problema | Evidencia |
|---|---|
| Clase excesivamente grande | `Program.cs` era composition root, bucle interactivo, parseo de opciones, despacho de 14 comandos, lectura, voz, reproducción, ayuda y limpieza. |
| Estado global mutable | Campos estáticos `_engine`, `_playback`, `_session`, `_coordinator`, `_services`, `_voiceCatalog`, `_documentImportService`, `PersistentState` y `State`. |
| Dispatching rígido | Un `switch` de 90 líneas: añadir un comando obligaba a tocar el switch y el texto de ayuda a mano. |
| Lógica mezclada con presentación | Validación de velocidad/volumen, mensajes de error y `Console.*` dentro del mismo método que orquesta el comando. |
| Duplicación de validación | Los rangos 0.5–2.0 y 0–100 se repetían en el parser de opciones y en los comandos `velocidad`/`volumen`. |
| Manejo de errores inconsistente | Unos comandos devolvían `false`, otros imprimían y devolvían `true`; las excepciones se traducían solo en `Main`/bucle. |
| Dificultad de prueba | Solo se podía probar el parseo y la limpieza; los comandos dependían de SAPI y de la consola real. |
| Acoplamiento con el motor | La CLI accedía directamente a `DirectSpeechPlaybackEngine`, `SapiSpeechEngine` y al estado del reproductor desde el despacho. |

Lo que ya estaba bien y se conservó: `CliCommandLine` (parseo sin efectos), `PlaybackSession`
(traducción de estados con timeout), `CliPlaybackCoordinator` (lectura en segundo plano) y
`SapiSpeechEngine` (adaptador SAPI del contrato `ISpeechEngine`).

## 2. Causas raíz

1. **Ausencia de una capa de aplicación**: el punto de entrada hacía de aplicación.
2. **Ausencia de un registro de comandos**: la extensibilidad dependía de editar un switch central.
3. **Estado estático compartido**: impedía instanciar una CLI de prueba y ocultaba dependencias.
4. **Presentación cableada a `Console`**: los mensajes y la entrada no eran sustituibles en pruebas.
5. **Validación dispersa**: cada consumidor repetía los mismos rangos.

## 3. Arquitectura anterior

```
Program (static, 585 líneas)
├── estado global estático (motor, reproductor, sesión, coordinador, servicios, CliState)
├── Initialize / Cleanup
├── InteractiveAsync
├── DispatchAsync (switch de comandos)
├── lógica de leer/preparar/archivo/voces/voz/velocidad/volumen/pausa/reanudar/detener/estado
├── PlayAsync (Ctrl+C) y PlaybackCoordinator
└── PrintHelp
CliCommandLine · CliState · CliStatusFormatter · PlaybackSession · CliPlaybackCoordinator ·
SapiSpeechEngine · ConsoleDiagnosticsSink
```

## 4. Arquitectura resultante

```
Lector.Cli
├── Program.cs                  Entrada: guard de plataforma, consola, ejecuta y cierra.
├── CliRuntime.cs               Composition root + limpieza ordenada (dueño de recursos).
├── CliApplication.cs           Bucle interactivo y despacho; dueño del estado por comando.
├── CliExitCodes.cs             Códigos de salida documentados (0/1).
├── Configuration/
│   └── CliOptionValidator.cs   Rangos compartidos de velocidad y volumen.
├── Commands/
│   ├── CliCommand.cs           Contrato + metadata (usage, summary, alias) + outcome.
│   ├── CliCommandContext.cs    Estado, consola, errores y servicios de una ejecución.
│   ├── CliCommandRegistry.cs   Registro por nombre/alias y ayuda derivada.
│   ├── ReadCommand.cs · PrepareCommand.cs · FileCommand.cs · VoicesCommand.cs
│   ├── VoiceCommand.cs · RateCommand.cs · VolumeCommand.cs · PauseCommand.cs
│   ├── ResumeCommand.cs · StopCommand.cs · StatusCommand.cs · HelpCommand.cs
│   └── ExitCommand.cs
├── Services/
│   ├── CliReadingService.cs    Preparar/presentar/guardar/leer con el núcleo.
│   ├── CliPlaybackService.cs   Reproducción, pausa, reanudación, parada, estado y Ctrl+C.
│   └── CliVoiceService.cs      Listado y selección sobre IVoiceCatalog.
├── Presentation/
│   ├── ICliConsole.cs · SystemCliConsole.cs
│   ├── CliHelpPrinter.cs       Banner y ayuda generada del registro.
│   └── CliErrorPresenter.cs    Mensajes de error en un único punto.
├── CliCommandLine.cs           Parseo/tokenización (se conserva su API pública).
├── PlaybackSession.cs · CliPlaybackCoordinator.cs
├── SapiSpeechEngine.cs         Único motor de voz (SAPI), sin duplicarlo.
└── ConsoleDiagnosticsSink.cs
```

Flujo: `Program` → `CliRuntime` (compone) → `CliApplication` (despacha) → comando del registro →
servicio → contratos del núcleo (`ReadingCoordinator`, `IVoiceCatalog`, `ISpeechPlaybackEngine`).

## 5. Archivos creados

- `src/Lector.Cli/CliApplication.cs`, `CliRuntime.cs`, `CliExitCodes.cs`.
- `src/Lector.Cli/Commands/` (16 archivos: contrato, contexto, registro y 13 comandos).
- `src/Lector.Cli/Services/` (3 archivos).
- `src/Lector.Cli/Presentation/` (4 archivos).
- `src/Lector.Cli/Configuration/CliOptionValidator.cs`.
- `tests/Lector.Cli.Tests/CliTestSupport.cs`, `CliApplicationTests.cs`,
  `CliCommandRegistryTests.cs`, `CliOptionValidatorTests.cs`, `CliPlaybackServiceTests.cs`.
- `docs/arquitectura/cli.md`.

## 6. Archivos modificados

- `src/Lector.Cli/Program.cs`: de 585 líneas a un punto de entrada mínimo (guard, consola,
  ejecución, cierre); conserva `RunCleanupStepsAsync` para sus pruebas.
- `src/Lector.Cli/CliCommandLine.cs`: usa `CliOptionValidator` (sin cambiar su comportamiento ni su API).
- `docs/arquitectura/ARQUITECTURA.md`: el composition root de la CLI pasa de `Program.Initialize` a
  `CliRuntime.Initialize` y la propiedad de recursos a `CliRuntime`.
- `README.md`: recuento de pruebas de la CLI actualizado.

No se modificó ni eliminó ninguna prueba existente.

## 7. Dependencias eliminadas

- Estado global estático de `Program` (sustituido por una instancia de `CliRuntime` y el estado
  por comando de `CliApplication`).
- Acceso directo del despacho al reproductor y al catálogo de voces (ahora mediante servicios y
  los contratos `ISpeechPlaybackEngine`, `IVoiceCatalog` y `ReadingCoordinator`).
- Validación duplicada de rangos en parser y comandos.

## 8. Pruebas implementadas (50 nuevas; 34 previas conservadas)

- **Registro y resolución** (`CliCommandRegistryTests`): todos los comandos y alias, resolución
  sin distinguir mayúsculas, alias duplicado, ayuda generada con todas las líneas de uso.
- **Validación de configuración** (`CliOptionValidatorTests`): límites y valores inválidos de
  velocidad (0.5–2.0) y volumen (0–100), cultura invariante y no finitos.
- **Despacho de la aplicación** (`CliApplicationTests`): ayuda sin comando, comando desconocido,
  argumento faltante, lectura completa hasta el reproductor, `preparar` sin audio, opciones que no
  se filtran entre comandos, persistencia de velocidad/volumen, valores inválidos que solo se
  informan, selección de voz por comando y por opción, listado de voces, importación de archivo,
  pausa/reanudación/parada/estado, propagación de excepciones, errores en el bucle interactivo,
  salida por alias y por fin de entrada, y mapeo a códigos de salida.
- **Servicio de reproducción** (`CliPlaybackServiceTests`): pausa sin lectura, pausa/reanudación
  delegadas, instantánea de preferencias en la petición, cancelación, rechazo de una segunda
  lectura en segundo plano, parada que espera y fallo en segundo plano reportado sin tumbar el bucle.

Todas las pruebas usan dobles (`FakeConsole`, `FakePlayback`, `FakeVoiceCatalog`,
`FakeDocumentImportService`) y no inicializan SAPI ni requieren audio real.

## 9. Resultados de compilación y pruebas

Comandos ejecutados en el worktree (`$env:PATH` con el SDK 10.0.404):

```
dotnet build tests/Lector.Cli.Tests/Lector.Cli.Tests.csproj -v minimal
→ Compilación correcta. 0 advertencias, 0 errores.

dotnet test tests/Lector.Cli.Tests/Lector.Cli.Tests.csproj
→ Con error: 1, Superado: 83, Omitido: 0, Total: 84
   (la única falla era una carrera de la prueba nueva con el timeout de la sesión;
    se corrigió el doble para emitir Playing antes del estado terminal)

dotnet test tests/Lector.Cli.Tests/Lector.Cli.Tests.csproj --no-build
→ Correctas: 84 superadas, 0 con error, 0 omitidas, Total: 84 (duración 2 m 20 s)
```

`scripts/comprobar-capas.ps1 -Root .` → límites de capas de UI, presentación y CLI correctos;
grafo de `ProjectReference` correcto.

Prueba real del binario compilado (`Lector.exe`, sin reproducir audio):

- `Lector.exe ayuda` → ayuda completa, salida 0.
- `Lector.exe preparar "Hola, 123 worlds"` → «Hola, ciento veintitrés worlds» con notas de
  procesamiento del núcleo real, salida 0.
- `Lector.exe noexiste` → «Comando desconocido» + ayuda, salida 1.

La ejecución real con audio (SAPI) no se probó para no reproducir sonido en el entorno de trabajo;
la suite cubre la reproducción con dobles.

## 10. Pruebas no ejecutadas y por qué

- Compilación y pruebas de `Lector.App` (MAUI Android/Windows): no hacen falta para este cambio y
  requieren workloads/JDK; no hay emulador o dispositivo Android en este entorno.
- Resto de proyectos de prueba (`Core`, `Infrastructure`, `App`): no referencian `Lector.Cli` y no
  se tocaron sus fuentes. Su verificación corresponde a `scripts/verificar.ps1` completo en CI.
- `scripts/verificar.ps1` completo: incluye compilaciones MAUI de varios minutos; los guards de
  capas se ejecutaron por separado (`comprobar-capas.ps1`).

## 11. Problemas pendientes y deuda técnica

- La ayuda de la CLI unifica ahora pausa y reanudar en líneas separadas (antes compartían una);
  es el único cambio visible en el texto de ayuda, junto con la sección nueva de códigos de salida.
- `SapiSpeechEngine` sigue siendo el adaptador concreto de la CLI (igual que los adaptadores
  nativos de la app): es una dependencia de plataforma legítima del composition root.
- No hay dispositivo Android/emulador: la paridad de la CLI en Windows no se probó en otra
  plataforma (el guard de sistema operativo sigue devolviendo 1 fuera de Windows).
- La ejecución real con audio (SAPI) no se prueba en la suite: las pruebas usan dobles.
