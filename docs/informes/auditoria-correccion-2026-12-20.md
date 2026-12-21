# Auditoría y corrección integral (2026-12-20)

**Proyecto:** Lector Inteligente (.NET 10; Core, Infrastructure, Presentation, CLI y App MAUI Android/Windows).

**Método:** auditoría de solo lectura repartida en subagentes con ámbitos exclusivos
(Core/Presentation, Infrastructure/Shared, CLI/App, docs/scripts/CI), verificación de cada
hallazgo contra el código actual y corrección con propiedad exclusiva de archivos para no pisar
trabajo en paralelo. El árbol ya contenía correcciones sin commitear de la auditoría del
2026-12-19: se conservaron y este informe solo recoge hallazgos nuevos.

**Nota:** por límite de uso del proveedor, varios subagentes de corrección no llegaron a
ejecutarse; las correcciones se aplicaron en la sesión principal. El informe de auditoría de
`Lector.Cli`/`Lector.App` (code-behind y plataformas) tampoco llegó a completarse.

## Correcciones aplicadas

### Aplicación (XAML / XamlC)

- `x:DataType` en las seis `DataTemplate` de `Resources/Styles/Templates.xaml` y en
  `MainPage`, `SettingsPage` y `HistoryPage` (`vm:MainViewModel`).
- `ItemDisplayBinding` tipado por elemento (`models:VoiceOption`, `models:VoiceProfile`).
- `AutomationProperties.Name/HelpText` (obsoletos en MAUI 10) → `SemanticProperties.Description/Hint`
  (55 usos de `Name` y 1 de `HelpText`).
- **Efecto:** la compilación Release de `Lector.App` para Windows con `-warnaserror` pasa de
  168 errores XamlC (111 `XC0022` + 57 `XC0618`) a 0 advertencias y 0 errores. Era la causa de
  que fallaran los jobs `maui-windows`/`maui-android` del CI.

### Scripts e instalador

- `scripts/verificar.ps1`: comprueba `$LASTEXITCODE` de los guards de capas (antes un guard
  fallido terminaba en verde) y corrige el comentario «nueve» → «catorce» proyectos con lock.
- `scripts/detectar-inestables.ps1`: una ejecución sin TRX o con error ya no se ignora;
  se cuentan como inválidas y el script sale con 1 (antes «Inestables: 0» y exit 0).
- `scripts/cobertura.ps1`: sin `-NoBuild` no fuerza `--no-restore` (fallaba en limpio) y
  comprueba el código de salida del resumen.
- `scripts/validacion-audio-dispositivo.ps1`: comprueba `$LASTEXITCODE` de cada comando nativo y
  compila con `-warnaserror`.
- `installer/LectorInteligente.iss`: rutas relativas al script (`SourcePath`), `PublishDir`
  parametrizable con `/DPublishDir=` y `OutputDir` relativo (sin rutas de usuario fijas).

### Core

- `NumberProcessor`: el grupo de miles ya no se come el prefijo de un decimal más largo
  (`3.14159` ya no se narra «tres mil ciento cuarenta y uno, 59»); un entero fuera de `Int64`
  se deletrea dígito a dígito en vez de entregarse crudo al TTS.
- `SymbolProcessor`: el contexto de `-`, `#` y `/` ignora espacios («foo - bar» → «guion»,
  «1 / 2» → «entre», «# 5» → «número»). Al probarlo se encontró que el enlace de vecinos en una
  sola pasada dejaba la cadena `Next` rota más allá del primer salto: ahora se enlaza en dos
  pasadas.
- `AdaptivePrefetchController`: el ratio se acota antes del cast `double → int` (un ratio
  enorme desbordaba a `int.MinValue` y dejaba el búfer en el mínimo).
- `AudioProbe`: el contrato booleano se cumple con streams cerrados o que lanzan
  `IOException`/`ObjectDisposedException`/`NotSupportedException`/`InvalidOperationException`.
- `ExpressionNarrator`: emparejado de `?:` y de genéricos en una sola pasada (antes el
  pre-escaneo era O(n²) con entrada adversarial).
- `EmojiProcessor`: keycaps (`1️⃣`, `1⃣`, `#️⃣`, `*️⃣`) detectados y descritos por su tecla.
- `ReadingCoordinator`/`CodeReadingEngine`: la ruta síncrona comprueba el token antes de
  bloquear y el delegado de `Task.Run` lo comprueba al arrancar.
- `AtomicFile`: el `fsync` ya no bloquea dentro de async (`Task.Run`) y se comprueba el token
  antes de cada `File.Move`.
- `CodeReadingEngine`: caché acotada también por caracteres (4 M) y clave con longitud
  delante de cada cadena (sin colisiones teóricas `a|b`+`c`).
- `StatementNarrator`: nombre, tipo y valor se narran de forma perezosa (un comentario ya no
  paga la narración completa de la expresión) y la narración CSS no copia la lista de tokens
  con `ToArray()`.

### Infrastructure

- ZIP/EPUB: spine deduplicado y acotado (10 000), índice de entradas por ruta/sufijo construido
  una vez (antes cada referencia recorría el ZIP entero) y capítulos repetidos no se releen.
- PDF: `EnumerateStreams` es monotónico de verdad (con muchos `stream` y ningún `obj` volvía a
  recorrer el resto del documento) y no copia 64 K de diccionario para flujos vacíos.
- PDF: `Normalize` en una sola pasada sobre `StringBuilder` (antes materializaba un string por
  línea: millones de líneas agotaban la memoria).
- PDF: el CMap se construye una sola vez por objeto de fuente (memoizado) y los CMaps sin
  comprimir también se cobran al presupuesto global.
- RTF: caché de páginas de códigos acotada (64), sin caché de páginas inválidas y sin
  `Encoding.GetEncoding` bajo lock global.
- RTF: los grupos que desbordan el tope guardan/restauran su estado (un `\*\fonttbl` abierto en
  desbordamiento ya no silencia el resto del documento), con tope duro que rechaza el documento.
- `LocalStore`: los perfiles con rangos inválidos se descartan al leer y la duplicación usa la
  ruta validada; el historial deduplica rutas sin distinguir mayúsculas (`COLLATE NOCASE`).

### Presentation

- `VoicePresentationCoordinator`: el filtro «solo locales» forma parte de lo cacheado y el
  estado publicado es coherente entre hilos (una carga en vuelo con otro filtro ya no deja la
  lista con voces de red marcada como offline).
- `MainViewModel`: helper `FireAndForget` que observa las tareas lanzadas desde setters
  (cancelación y excepciones ya no se pierden).
- `MainViewModel`: cabecera, metadatos y estadísticas se calculan una vez por versión del
  texto en vez de recorrer el documento en cada getter.

### Documentación

- `README.md`: árbol de pruebas completo, cifras vigentes y build Release de la app verificado.
- `SECURITY_AUDIT.md`: aviso de documento acumulativo (cada sección con su fecha), xUnit 2.9.2,
  `System.Speech` 10.0.15 (recomendación resuelta) y 14 lock files.
- `docs/estado-de-etapas.md`: cifras históricas marcadas como tales y la imagen de referencia
  descrita como versionada.
- `docs/arquitectura/pruebas.md`: fecha de estado vigente.
- `.gitignore`: logs del instalador.

## Verificación (evidencia)

| Comprobación | Resultado |
|---|---|
| `Lector.App` Windows Release `-warnaserror` (XamlC incluido) | ✅ 0 advertencias, 0 errores |
| `Lector.Core.Tests` | ✅ 759/759 |
| `Lector.Infrastructure.Tests` | ✅ 195/195 |
| `Lector.App.Tests` | ✅ 146/146 |
| `Lector.Cli.Tests` | ✅ 96/96 |
| `Lector.Integration.Core` | ✅ 21/21 |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 |

Línea base al empezar la sesión: 1181 pruebas (728+191+96+145+21). Las suites ganaron
pruebas de regresión para cada corrección (36 en total: 31 en Core, 4 en Infrastructure y
1 en App), hasta 1217.

## Pendientes y riesgos residuales

- PDF: mapa de fuentes global por nombre de recurso (I-05) y parser de contenido sin máquina
  de estados (I-06, no distingue operadores de texto, comentarios ni imágenes inline).
- Preferencias: cola ilimitada y cierre con 5 s frente a `busy_timeout` de 30 s (I-09).
- Estadísticas del editor: queda la memoización; un debounce real necesita una abstracción de
  temporizador en Presentation (M-03).
- `SymbolProcessor`: quedan asignaciones dobles por token (B-08); se corrigió el enlace roto.
- Android Release no se re-verificó en este equipo; la prueba en dispositivo sigue pendiente
  (R-10, sin hardware).
- Archivos sin seguimiento que el CI usa (`tests/Directory.Build.props`, `tests/xunit.runner.json`,
  `tests/Lector.TestSupport/`, `tests/Lector.Benchmarks/`): hay que añadirlos a Git antes de
  lanzar CI (no se hizo ningún commit en esta sesión).
- Limpieza del repositorio: logs del instalador versionados, JPEG en la raíz y `publicar-windows/`
  vacío (se documentó, no se borró nada del usuario).
- La revisión profunda de `Lector.Cli` y del code-behind de `Lector.App` quedó incompleta por el
  límite del proveedor; solo se cubrió el XAML y la compilación.
