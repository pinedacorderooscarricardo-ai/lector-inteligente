# Arquitectura de la CLI

La consola (`src/Lector.Cli`) es una capa de entrada: interpreta comandos, coordina
los casos de uso del núcleo y presenta resultados. No implementa su propio motor de
audio, gestor de voces ni segmentador: usa los contratos y servicios existentes.

## Módulos

| Módulo | Responsabilidad |
|---|---|
| `Program.cs` | Entrada: guard de plataforma, codificación de consola, ejecución y cierre ordenado. |
| `CliRuntime.cs` | Composition root: construye el grafo (SAPI, reproductor, almacén, comandos) y libera los recursos en orden inverso. |
| `CliApplication.cs` | Bucle interactivo y despacho: opciones → comando del registro → ejecución. Único dueño del estado del comando y de las preferencias persistentes. |
| `Commands/` | Un comando por archivo con su metadata (`Usage`, `Summary`, alias) y su delegación a servicios. `CliCommandRegistry` resuelve nombres y genera la ayuda. |
| `Services/` | `CliReadingService` (preparar, presentar, guardar y leer con el núcleo), `CliPlaybackService` (reproducción, pausa, reanudación, parada, estado y Ctrl+C) y `CliVoiceService` (catálogo de voces). |
| `Presentation/` | `ICliConsole`/`SystemCliConsole`, `CliHelpPrinter` (banner y ayuda generada del registro) y `CliErrorPresenter` (mensajes de error). |
| `Configuration/` | `CliOptionValidator`: rangos de velocidad y volumen compartidos por el parser y los comandos. |
| `CliCommandLine.cs` | Tokenización y parseo sin efectos secundarios de opciones. |
| `CliState.cs` | Estado del comando en curso (opciones aplicadas, voz pendiente, petición de salida); las preferencias persistentes se copian de una a otra. |
| `CliStatusFormatter.cs` | Formatea el estado del reproductor para `estado` (sin fracción cuando no hay fragmentos). |
| `CliExitCodes.cs` | Códigos de salida documentados (`0` éxito, `1` error de uso o excepción). |
| `ConsoleDiagnosticsSink.cs` | Adaptador del puerto de diagnóstico hacia `stderr`: salida breve redactada por defecto y detalle de excepciones solo si se habilita el modo detallado. |
| `PlaybackSession.cs` | Traduce los estados del reproductor a mensajes y espera el final con timeout. |
| `CliPlaybackCoordinator.cs` | Coordina la lectura en segundo plano del modo interactivo (una a la vez, con cancelación propia por ejecución). |
| `SapiSpeechEngine.cs` | Adaptador SAPI 5 de Windows (`ISpeechEngine`): el equivalente de consola de los adaptadores nativos de la app. |

## Flujo

1. `Program` comprueba Windows, prepara la consola y ejecuta `CliRuntime`.
2. `CliRuntime.Initialize` construye el motor SAPI, el reproductor continuo
   (`DirectSpeechPlaybackEngine`), el grafo compartido (`LectorComposition.Create`),
   la sesión, los servicios, el registro de comandos y `CliApplication`.
3. `CliApplication.DispatchAsync` recrea el estado por comando (conservando voz,
   velocidad y volumen), aplica opciones, resuelve el comando y lo ejecuta.
4. Los comandos delegan en servicios; la reproducción pasa siempre por
   `ISpeechPlaybackEngine` y el estado se consulta al motor.
5. `CliRuntime.DisposeAsync` detiene la reproducción y libera reproductor, motor,
   servicios y pools de SQLite, reportando cada fallo sin propagarlo.

## Comandos

| Comando | Alias | Descripción |
|---|---|---|
| `leer <texto>` | `read` | Procesa el texto y lo lee en voz alta. |
| `preparar <texto>` | `prepare` | Muestra el texto hablado sin reproducir. |
| `archivo <ruta>` | `importar`, `file` | Importa un documento y lo lee. |
| `voces` | `voices` | Lista las voces del catálogo. |
| `voz <nombre>` | `voice` | Selecciona voz por id, nombre o cultura. |
| `velocidad <n>` | `rate` | Velocidad 0.5–2.0. |
| `volumen <n>` | `volume` | Volumen 0–100. |
| `pausa` | `pause` | Pausa la lectura. |
| `reanudar` | `resume` | Reanuda la lectura. |
| `detener` | `stop` | Detiene la lectura. |
| `estado` | `status` | Estado del reproductor. |
| `ayuda` | `help`, `-h`, `--help` | Ayuda generada del registro. |
| `salir` | `exit` | Termina (modo interactivo; `q` también sale). |

## Opciones

`-n`/`--sin-hablar`, `--hablar`, `--codigo`, `--texto`, `--modo-codigo`,
`--cultura`, `--simbolos`, `--numeros`, `--emojis`, `--voz`, `--velocidad`,
`--volumen`, `--guardar`, `--lenguaje`/`--language`. Las opciones pueden ir antes
o después del comando y se aplican solo al comando en curso, salvo voz, velocidad
y volumen, que persisten entre comandos.

## Tiempo máximo y diagnósticos

- **Tiempo máximo de lectura**: `PlaybackSession.DefaultTimeout` es de 30 minutos de
  duración total desde el inicio de la lectura (una lectura pausada también agota el
  plazo). Se configura con `LECTOR_CLI_TIMEOUT_MINUTES` en minutos decimales positivos
  (por ejemplo `1.5`); vacío usa el valor por defecto y un valor inválido, cero,
  negativo o desbordado falla al iniciar con `ArgumentOutOfRangeException` en lugar de
  convertirse en «sin límite».
- **Resultado de la lectura**: `leer` y `archivo` en modo no interactivo devuelven
  código `1` si el proceso detuvo la lectura por timeout, sin imprimir
  `[lectura terminada]`. En modo interactivo se muestra
  `[lectura detenida: se superó el tiempo máximo]` y la consola sigue aceptando
  comandos.
- **Diagnósticos**: por defecto `ConsoleDiagnosticsSink` escribe en `stderr` una línea
  breve por evento, con rutas locales, secretos de conexión y tokens largos
  redactados (`[ruta]`, `[dato]`) y solo el tipo de la excepción. El detalle técnico
  completo (pila e inner exceptions, también redactados) se añade únicamente si se
  define `LECTOR_CLI_DIAGNOSTICO_DETALLADO` con un valor afirmativo explícito
  (`1`, `true`, `si`/`sí`, `yes`). Nunca se registran el texto de los documentos, las
  claves ni las cadenas de conexión.

## Códigos de salida

| Código | Significado |
|---|---|
| `0` | Comando completado (incluye ayuda, salida normal y modo interactivo). |
| `1` | Error de uso: comando desconocido, argumento faltante, opción con valor inválido, voz pedida y no aplicada (lectura en curso o voz inexistente), excepción no controlada o lectura detenida por tiempo máximo en modo no interactivo. |

Ctrl+C durante una lectura no produce `130`: se captura, se cancela la lectura y
el programa termina por su flujo normal.

## Errores y cancelación

- Las opciones inválidas avisan por `stderr`, aplican el valor por defecto y hacen
  que el comando termine con código `1` (el comando válido se ejecuta igualmente).
- Los errores de uso devuelven `1`; las excepciones se traducen con
  `UserFacingErrors.Describe` sin ocultar su causa al diagnóstico. Los mensajes
  públicos pasan por `CliErrorPresenter`, que los deja en una sola línea y redacta
  rutas locales, secretos y caracteres de control antes de escribirlos.
- La lectura en primer plano propaga `CancellationToken`; en modo interactivo la
  reproducción corre en segundo plano y `detener`/`salir` esperan su final.
- La limpieza del proceso ejecuta todos sus pasos aunque uno falle.

## Pruebas

`tests/Lector.Cli.Tests` cubre parseo de argumentos, validación de rangos,
registro y resolución de comandos, ejecución de comandos con dobles (sin SAPI),
despacho de la aplicación, presentación de ayuda y errores, coordinación de
reproducción, cancelación, sesión de reproducción, secuencia de limpieza,
`ConsoleDiagnosticsSink` (salida breve redactada y modo detallado) y
`CliErrorPresenter` (mensajes públicos sin rutas ni secretos).
