# Auditoría de seguridad — Lector Inteligente

**Fecha:** auditoría original 2026-11-28; secciones posteriores hasta 2026-12-23.
**Alcance:** `C:\Users\cordero\Desktop\proyecto de texto` (proyecto propio, autorizado).
**Tipo:** SAST + revisión de secretos + SCA + pruebas dinámicas controladas en local.
**Estado:** este documento es acumulativo. Cada sección conserva la fecha de su
medición; las cifras de una sección no son el estado actual. El estado vigente
(2026-12-23) está al final del documento; el detalle de la auditoría integral previa,
en [`docs/informes/auditoria-integral-seguridad-2026-12-19.md`](docs/informes/auditoria-integral-seguridad-2026-12-19.md).

## Resumen ejecutivo

No se encontraron secretos expuestos ni vulnerabilidades **CRÍTICAS**. Se confirmaron
dos problemas **ALTOS** explotables con entradas pequeñas: un `StackOverflowException`
al narrar `long.MinValue` (caída del proceso) y un ReDoS cuadrático en el extractor de
PDF. Ambos estaban reproducidos dinámicamente y **han sido corregidos y verificados**.

También se corrigió el índice fuera de rango con números ≥ 10¹⁵, el `allowBackup`
de Android, el hermetismo ante opciones CLI inválidas, el escape de comodines en
SQLite y la interpretación de `$` en pronunciaciones personalizadas.

Las dos recomendaciones de defensa en profundidad que quedaban abiertas en la
segunda auditoría —presupuesto global de caracteres al importar documentos y
saneado de mensajes de error al usuario— ya están corregidas y verificadas. Queda
como mantenimiento la verificación en dispositivo de la capa MAUI/Android
(`System.Speech` ya está actualizado a 10.0.15).

**Corrección (2026-12-21):** la entrada F-08 sobre SQLite era falsa para el binario
distribuido. El almacén cifrado usaba `SQLitePCLRaw.bundle_e_sqlcipher` 2.1.11, cuyo
motor nativo es SQLite **3.39.2**, afectado por CVE-2025-6965 (corregida en 3.50.2).
**Cierre (2026-12-23):** R-11 queda cerrado con `SQLite3MC.PCLRaw.bundle` 2.8.0
(SQLite **3.54.1**); ver la sección final.

## Arquitectura analizada

- `Lector.Core`: lógica pura (procesamiento de texto/números/símbolos/emojis, análisis
  léxico de código, reproducción). Sin dependencias de UI ni plataforma.
- `Lector.Infrastructure`: SQLite, voces e importadores de TXT/DOCX/EPUB/RTF/PDF.
- `Lector.Cli`: consola offline con SAPI de Windows.
- `Lector.App`: MAUI (Android/Windows) con adaptadores nativos de voz y audio.
- `.NET SDK 10.0.404`, TFM `net10.0`, xUnit 2.9.2 (`xunit.runner.visualstudio` 2.8.2).

Verificación positiva: no hay `Process.Start`, `Assembly.Load`, compilación dinámica,
`HttpClient`, `DllImport` ni `unsafe` en `src/**`. El código del usuario **no se ejecuta**
(principio 2 del README). Las APIs TTS reciben texto plano (sin SSML).

## Herramientas y método

- Revisión estática manual de todo el código fuente (excluyendo `.git`, `bin`, `obj`).
- Búsqueda de secretos: contraseñas, tokens, API keys, `AKIA`, `ghp_`, `xox`, `sk-`,
  `AIza`, `BEGIN ... PRIVATE KEY` y cadenas de conexión con credenciales.
- SCA: revisión de `.csproj` y `project.assets.json`; inspección del binario nativo
  `e_sqlite3.dll` para confirmar la versión embebida de SQLite.
- Pruebas dinámicas controladas: ejecución del CLI compilado con entradas hostiles
  (sin opciones de escritura), medición del patrón regex con el motor .NET y lectura
  de los informes de hallazgos. No se atacaron sistemas externos.

## Pruebas ejecutadas

| Comando | Antes (histórico) | Auditoría 2026-12-08 |
|---|---:|---:|
| `dotnet build src/Lector.Core` | ✅ 0 errores | ✅ 0 errores, 0 advertencias |
| `dotnet build src/Lector.Infrastructure` | ✅ 0 errores (`-m:1`) | ✅ 0 errores, 0 advertencias (`-m:1`) |
| `dotnet build src/Lector.Cli` | ✅ 0 errores | ✅ 0 errores, 0 advertencias |
| `dotnet build src/Lector.App -f net10.0-android` | — | ✅ 0 errores, 0 advertencias (`-warnaserror`) |
| `dotnet build src/Lector.App -f net10.0-windows10.0.19041.0` | — | ✅ 0 errores, 0 advertencias (`-warnaserror`) |
| `dotnet test tests/Lector.Core.Tests` | 230/230 | **332/332** |
| `dotnet test tests/Lector.Infrastructure.Tests` | 46/46 | **89/89** |
| `dotnet test tests/Lector.Cli.Tests` | 14/14 | **20/20** |
| Total | 290/290 | **441/441** |

Las cifras vigentes incluyen las pruebas de regresión de números agrupados y
porcentajes en inglés, escapes Unicode RTF (incluidos emoji y `\ucN`) y el
tratamiento de PDF con fuentes Type0: extracción con `/ToUnicode` válido y
rechazo de documentos con mapas vacíos o códigos de más de dos bytes.

`scripts/verificar.ps1` antes no propagaba fallos (siempre terminaba con código 0).
Se corrigió para verificar `$LASTEXITCODE`, limpiar `bin/` y `obj/` antes de
compilar (los artefactos obsoletos en `obj/Refint` hacían fallar las tres suites
con 109 errores CS0246), compilar con `-warnaserror`, ejecutar las pruebas con
`--blame-hang-timeout 120s` y comprobar que la UI y la CLI no dependan de capas
superiores. Una ejecución aislada registró un fallo intermitente (257/258) que no
se reprodujo en diez repeticiones; la verificación final pasa 441/441.

## Hallazgos

| # | Hallazgo | Gravedad | Estado |
|---|---|---|---|
| F-01 | `StackOverflowException` con `long.MinValue` | ALTO | **Corregido** |
| F-02 | ReDoS en el extractor de PDF | ALTO | **Corregido** |
| F-03 | `IndexOutOfRangeException` con números ≥ 10¹⁵ | MEDIO | **Corregido** |
| F-04 | Sin presupuesto global de memoria al importar | MEDIO | **Corregido** (`ImportBudget.cs`) |
| F-05 | DOCTYPE de EPUB con coste O(n·k) | MEDIO | **Corregido** |
| F-06 | Android `allowBackup="true"` | BAJO | **Corregido** |
| F-07 | Mensajes de error con rutas/detalles internos | BAJO | **Corregido** (`UserFacingErrors.cs`) |
| F-08 | Dependencias desactualizadas / sin lock file | INFORMATIVO | **Corregido** (lock files, `global.json` y `System.Speech` 10.0.15) |
| F-09 | `$` en pronunciaciones personalizadas | INFORMATIVO | **Corregido** |
| F-10 | Opciones CLI inválidas ignoradas en silencio | MEDIO | **Corregido** |
| F-11 | `LIKE` sin escapar comodines en SQLite | BAJO | **Corregido** |

### F-01 — Desbordamiento por `long.MinValue` (ALTO, corregido)

- **Ubicación:** `SpanishNumberConverter.cs:26` y `EnglishNumberConverter.cs:20`.
- **Evidencia previa:** `Lector.exe preparar -9223372036854775808` → `Stack overflow.`,
  `EXITCODE=-1`, con 3559 marcos de `Convert`. Alcanzable desde `NumberProcessor`.
- **Impacto:** denegación de servicio local; `StackOverflowException` no es capturable.
- **Corrección:** la magnitud se calcula como `ulong` (`(ulong)long.MaxValue + 1`),
  con escalas hasta `trillón`/`quintillion`. Nuevas pruebas:
  `ConvertsLongMinValueWithoutOverflow` (español e inglés).

### F-02 — ReDoS en PDF (ALTO, corregido)

- **Ubicación:** `PdfTextExtractor.cs` (`ContentPattern`, `TjItemPattern`).
- **Evidencia previa:** el patrón `\[(?:\\.|[^\]])*\]\s*TJ` tardó 13,75 s con 16 000
  caracteres `(` y ~15 s en `TjItemPattern`; crecimiento cuadrático. Un flujo
  `FlateDecode` comprime esa carga a pocos cientos de bytes.
- **Impacto:** congelación del hilo de UI/CLI y 100 % de CPU al importar un PDF hostil.
- **Corrección:** sustitución de ambos regex por escaneo manual lineal de operadores,
  cadenas entre paréntesis, hexadecimales y números, con manejo de escapes y
  subconjuntos. Nueva prueba: `DocumentImporter_MalformedPdfStreamDoesNotHang`
  (30 000 `(` sin cerrar, límite de 10 s).

### F-03 — Números grandes (MEDIO, corregido)

- **Ubicación:** ambos convertidores (`Under1000` recibía cocientes > 999).
- **Evidencia previa:** `Lector.exe preparar 1000000000000000` → `Index was outside the
  bounds of the array.` Inglés≥10¹³ producía "ten hundred billion" o excepción.
- **Corrección:** escalas completas y coeficientes acotados a 0..999 mediante `ulong`.
  Pruebas: `ConvertsNumbersBeyondTrillions`.

### F-04 — Memoria sin límite global (MEDIO, corregido)

- **Ubicación:** `ImportBudget.cs` (nuevo), `DocumentImporter`, `PdfTextExtractor`,
  `ZipTextExtractor`, `RtfTextExtractor`.
- **Estado anterior (histórico):** los extractores acotaban por entrada/flujo, pero
  no había límite global. Se añadió `DocumentImporter.MaxDocumentBytes = 50 MB` y se
  valida `FileInfo.Length` antes de leer **cualquier** formato; quedaba pendiente un
  presupuesto global de caracteres compartido entre extractores.
- **Corrección:** `ImportBudget` (64 M caracteres por defecto, ~128 MB en UTF-16) se
  comparte entre los cuatro extractores y se contabiliza cada carácter emitido,
  incluidas las entradas EPUB y los streams PDF, con `Interlocked` para uso
  concurrente. El exceso se rechaza con `InvalidDataException` y mensaje estable.
  Prueba de regresión: `DocumentImporter_EnforcesGlobalBudgetAcrossEpubEntries`.

### F-05 — Saneado de DOCTYPE (MEDIO, corregido)

- **Ubicación:** `ZipTextExtractor.RemoveDoctype`.
- **Riesgo:** `IndexOf` + `Remove` repetidos desplazaban el resto de la cadena: O(n·k).
- **Corrección:** una sola pasada con `StringBuilder` y localización del cierre
  (`FindDoctypeEnd`) respetando comillas y corchetes.

### F-06 — `allowBackup` en Android (BAJO, corregido)

- **Ubicación:** `Platforms/Android/AndroidManifest.xml:3`.
- **Corrección:** `android:allowBackup="false"` para no exponer por backup la BD local
  con rutas, títulos, perfiles y preferencias.

### F-07 — Mensajes de error (BAJO, corregido)

- **Ubicación:** `Lector.Shared/Errors/UserFacingErrors.cs` (nuevo), `Program.cs`,
  `MainViewModel.cs`, `VoiceManager.cs`, ambos motores de reproducción.
- **Riesgo (histórico):** `catch (Exception)` mostraba `ex.Message` con rutas
  absolutas y detalles internos. La app es local, por lo que el impacto era limitado.
- **Corrección:** `UserFacingErrors.Describe` es el único punto de redacción de
  mensajes al usuario: devuelve texto estable por tipo de excepción (y conserva el
  mensaje de nuestros propios validadores) y envía `ex.ToString()` solo a `Trace`
  local. Pruebas: `UserFacingErrorsTests`; los tests que asumían el mensaje crudo
  se actualizaron para comprobar el mensaje estable.

### F-08 — Dependencias (INFORMATIVO, corregido en lock files y SDK)

- `System.Speech` actualizado de 8.0.0 (11/2023) a **10.0.15** para `net10.0`
  (`src/Lector.Cli/Lector.Cli.csproj`). Sin CVE conocida; la recomendación de
  mantenimiento queda resuelta.
- **Corrección (2026-12-21):** `Microsoft.Data.Sqlite 10.0.15` + `SQLitePCLRaw 2.1.13`
  usan `e_sqlite3` 3.53.3, pero el proyecto **no distribuye ese motor** desde el
  cifrado en reposo: `SQLitePCLRaw.bundle_e_sqlcipher 2.1.11` aporta `e_sqlcipher`
  con SQLite **3.39.2**, afectado por **CVE-2025-6965** (corregida en 3.50.2). La
  afirmación original de que la CVE estaba corregida era falsa para el binario real.
- **Cierre (2026-12-23):** `SQLite3MC.PCLRaw.bundle 2.8.0` (con
  `SQLite3MC.PCLRaw.lib 2.8.0`) aporta el motor nativo SQLite **3.54.1** en Windows
  y Android dentro del formato SQLCipher 4; R-11 cerrado. Detalle en la sección final.
- `Newtonsoft.Json 13.0.1` (solo tests) corrige CVE-2024-21907.
- **Estado anterior (histórico):** sin `packages.lock.json`; `Lector.App` no tenía
  `project.assets.json` (sin workloads).
- **Corrección:** `global.json` fija el SDK 10.0.404 con `rollForward: latestFeature`;
  `Directory.Build.props` habilita `RestorePackagesWithLockFile` en los catorce
  proyectos compilables aquí y hay un `packages.lock.json` por proyecto. `Lector.App`
  sigue excluido del lock file por diseño: las versiones de MAUI/Android las fija el
  workload, y los workloads ya están instalados (`maui-android`/`maui-windows` 10.0.110).
- **Resuelto:** `System.Speech` está en 10.0.15. La versión de MAUI ya está
  verificada en 10.0.110.

### F-09 / M5 — Sustituciones de regex en pronunciaciones (INFORMATIVO, corregido)

- **Ubicación:** `TextProcessor.ApplyCustomPronunciations`.
- **Corrección:** `Regex.Replace(..., _ => value, ...)` para tratar el valor como
  literal (`$&`, `$1`, `$$` ya no se interpretan ni lanzan excepción).

### F-10 — Opciones CLI inválidas (MEDIO, corregido)

- **Ubicación:** `CliCommandLine.ParseOptions`.
- **Evidencia previa:** `--velocidad 9` y `--cultura fr` se ignoraban sin aviso.
- **Corrección:** `Invalid<T>` informa del valor descartado para todas las opciones
  con valor; se mantienen los valores por defecto. Prueba:
  `ParseOptions_ReportsInvalidValues`.

### F-11 — Comodines en `LIKE` (BAJO, corregido)

- **Ubicación:** `LocalStore.GetSettingKeys`.
- **Corrección:** `ESCAPE '\'` y escape de `\`, `%` y `_`. Prueba:
  `GetSettingKeys_TreatsPrefixLiterally`.

## Revisado y NO encontrado

| Ámbito | Resultado |
|---|---|
| Inyección SQL | No: `SqliteConnectionStringBuilder` + parámetros en todas las sentencias. |
| Zip slip | No: solo lectura de entradas; nunca se extrae a disco. |
| XXE | No: `XmlResolver = null`, `DtdProcessing.Ignore`, entidades HTML conocidas. |
| Bomba de descompresión | Acotada por entrada (50 MB ZIP/XML, 100 MB por stream PDF), por documento (50 MB) y por presupuesto global compartido de 64 M caracteres (`ImportBudget`). |
| Ejecución de código del usuario | No: analizador puramente léxico. |
| Inyección SSML | No: APIs de texto plano. |
| Secretos | No: búsqueda exhaustiva sin coincidencias reales. |
| Permisos Android | Sin permiso `INTERNET`; `targetSdk=36` actualizado con el SDK instalado. |
| Archivos temporales | `Guid.NewGuid()` + `FileOptions.DeleteOnClose` + limpieza; sin colisiones previsibles. |

## Recomendaciones pendientes

1. `System.Speech` sigue en 8.0.0 (sin CVE conocida): valorar 10.0.15 o versión
   alineada con `net10.0` cuando se confirme compatibilidad. Lock files y SDK ya
   están fijados (`global.json`, `packages.lock.json`).
   **Resuelto:** actualizado a 10.0.15 (ver F-08).
2. Workloads `maui-android`/`maui-windows`, JDK 17 y Android SDK instalados
   (2026-12-07). Pendiente: ejecutar pruebas reales en dispositivo/emulador
   (silencios inter-fragmento, persistencia de voz, audio continuo). El ejecutable
   Windows *unpackaged* requiere el Windows App Runtime en el sistema.

*Ya resueltas (histórico): presupuesto global de caracteres (`ImportBudget`) y
mensajes de error estables con detalle en log local (`UserFacingErrors`).*

## Resultado de la segunda auditoría (estado verificado 2026-12-06)

- **419/419 pruebas superadas** (321 + 78 + 20), 0 errores y 0 advertencias de
  compilación en Core/Infrastructure/CLI tras limpiar `bin/` y `obj/`.
- Hallazgos ALTO: 2 → **0 abiertos** (2 corregidos).
- Hallazgos MEDIO: 4 → **0 abiertos** (F-03, F-04, F-05 y F-10 corregidos; F-04
  cerrado con `ImportBudget.cs`).
- Hallazgos BAJO: 3 → **0 abiertos** (F-06, F-07 y F-11 corregidos; F-07 cerrado
  con `UserFacingErrors.cs`).
- INFORMATIVO: 2 → **1 corregido** (F-09), 1 parcial (F-08: lock files y `global.json`
  resueltos; `System.Speech 8.0.0` sigue pendiente).
- **Conclusión:** el proyecto es seguro para su uso previsto (offline, local) tras las
  correcciones. Los trabajos restantes son mantenimiento de dependencias y
  verificación en plataforma, no vulnerabilidades explotables confirmadas.

## Actualización de plataforma (2026-12-07)

- **`Lector.App` compila** para `net10.0-android` y `net10.0-windows10.0.19041.0`
  con **0 errores y 0 advertencias** usando `-warnaserror`.
- Se generó el APK firmado de Android y el ejecutable Windows.
- La app Windows arranca el proceso, pero el ejecutable *unpackaged* necesita el
  **Windows App Runtime** instalado (no forma parte del SDK de compilación).
- **Sigue pendiente** la prueba de audio real en dispositivo/emulador; no hay
  dispositivo Android conectado.

> Nota: la antigua validación «solo por inspección estática» de `Lector.App` quedó
> superada por estas compilaciones reales. Las limitaciones restantes son de
> ejecución en dispositivo y del runtime de Windows, no de compilación.

## Auditoría integral de seguridad y robustez (2026-12-19)

Informe completo: [`docs/informes/auditoria-integral-seguridad-2026-12-19.md`](docs/informes/auditoria-integral-seguridad-2026-12-19.md).

Auditoría completa (SAST, SCA, privacidad/permisos, fuzz determinista) sobre el árbol
vigente. No se encontraron secretos, red/telemetría ni paquetes vulnerables
(`dotnet list package --vulnerable --include-transitive` en 9 proyectos). Se corrigieron
17 hallazgos de producto con pruebas de regresión, entre ellos:

> **Corrección (2026-12-21):** el SCA de NuGet no inspecciona la versión de SQLite
> embebida en el binario nativo. El proyecto distribuía `e_sqlcipher` de
> `SQLitePCLRaw.bundle_e_sqlcipher` 2.1.11 con SQLite 3.39.2 (verificado en Windows
> x64 y Android arm64), afectado por CVE-2025-6965; cerrado el 2026-12-23 con
> SQLite3MC 2.8.0 y SQLite 3.54.1. Ver la sección final (R-11).

- **S-01 (ALTA):** desbordamiento de entero en `RtfTextExtractor` con `\binN` enorme
  (`IndexOutOfRangeException` con un RTF diminuto), descubierto por el fuzz nuevo.
- **S-04 (ALTA):** `voces`/`voz`/`--voz` bloqueaban el prompt durante la reproducción
  (en pausa, hasta el timeout de 30 min) en la CLI.
- **S-03 (MEDIA):** `--guardar` podía sobrescribir el documento de origen.
- **S-13 (MEDIA):** eventos tardíos de la sesión de audio anterior cerraban la nueva.
- **S-14/S-15/S-16:** reglas de extracción Android (D2D/backup), permiso
  `ACCESS_NETWORK_STATE` retirado y barrido de temporales/copias del selector.
- **S-17:** `PRAGMA secure_delete=ON` en cada conexión SQLite.

El árbol de trabajo llegaba roto por artefactos a cero (cortes de energía): dos
`packages.lock.json`, metadatos de `coverlet.collector` y `obj/bin`, además de un XML
inválido en `tests/Directory.Build.props` y una prueba que no compilaba. Reparado.

| Comprobación | Resultado |
|---|---|
| `dotnet test` Core / Infrastructure / CLI / App | ✅ **728 + 191 + 96 + 145 = 1160/1160** |
| Integración Core (clase A) | ✅ 21/21 |
| `Lector.App` Windows / Android `-warnaserror` | ✅ 0 errores, 0 advertencias |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 |
| SCA (`--vulnerable`, transitivas incluidas) | ✅ 0 paquetes vulnerables (metadatos NuGet; no cubre el binario nativo, ver corrección 2026-12-21) |

Riesgos residuales documentados (no corregidos): ventana de pausa al inicio de fragmento
(R-01), espera sin cota del worker al detener (R-02), copias de seguridad que conservan
historial borrado (R-05), base sin cifrar en reposo (R-06, decisión) y validación en
dispositivo Android real (R-10, sin hardware).

## Cierre de riesgos residuales R-01, R-02 y R-05 (2026-12-21)

Los tres riesgos residuales corregibles de la auditoría anterior quedaron cerrados con
pruebas de regresión. El registro detallado, con las cifras de cada sección, está en
[`docs/estado-de-etapas.md`](docs/estado-de-etapas.md):

- **R-01 (pausa al inicio de fragmento):** la transición a `Playing` ya no invierte una
  pausa pedida durante la preparación, y las salidas nativas aplican la pausa justo
  después de arrancar el reproductor.
- **R-02 (espera sin cota del worker al detener):** la espera está acotada
  (`WorkerStopTimeout`, 15 s); si expira, el worker queda en cuarentena y se rechazan
  lecturas nuevas hasta que termine, sin dejar dos dueños del sintetizador.
- **R-05 (copias con historial borrado):** borrar o vaciar el historial elimina también
  las copias `.bak-*`, que se regeneran en la próxima apertura.

| Comprobación | Resultado |
|---|---|
| Suites rápidas Core / Infrastructure / CLI / App / Integración Core | ✅ **761 + 196 + 96 + 146 + 21 = 1220/1220** |
| Integración Windows (SAPI y MediaPlayer reales, clases B/D) | ✅ 31/31 |

Sigue abierto R-10 (validación en Android real, sin hardware), además de la
evaluación perceptual con escucha humana.

## Cifrado en reposo (R-06) y selector de lenguaje (2026-12-21)

- **R-06 cerrado.** El almacén local (`LocalStore`) usa SQLCipher
  (`SQLitePCLRaw.bundle_e_sqlcipher`): base, WAL y copias de seguridad quedan
  cifrados con AES-256. La clave de 32 bytes se guarda protegida, nunca en claro:
  DPAPI del usuario en Windows (`lector.key`, app y consola) y Keystore del
  sistema en Android (`SecureStorage`). Las bases existentes se migran en la
  primera apertura (`sqlcipher_export` a un temporal, verificación y sustitución
  del original); al cifrar se borran las copias internas en claro y se regeneran
  ya cifradas. Un testigo HMAC distingue una clave equivocada de una base
  corrupta: con clave equivocada no se pone nada en cuarentena ni se renombra el
  archivo del usuario. Se mantienen `secure_delete=ON` y la clave cruda (sin KDF
  repetido en cada conexión).
- El tema claro/oscuro sigue en el almacén propio de la interfaz: es un dato no
  sensible y no pasa por la base.
- **Selector de lenguaje de programación** en la app («Automático» o lenguaje
  forzado): solo cambia cómo se narra el código; el código del usuario nunca se
  ejecuta.

| Comprobación | Resultado |
|---|---|
| Suites rápidas Core / Infrastructure / CLI / App / Integración Core | ✅ **761 + 202 + 96 + 148 + 21 = 1228/1228** |
| `Lector.App` Windows Release `-warnaserror` | ✅ 0 errores, 0 advertencias |
| `Lector.App` Android `-warnaserror` | ✅ 0 errores, 0 advertencias |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 |

## Cierre de pendientes internos, revisión profunda y setters SAPI (2026-12-21)

Segunda parte del cierre del 2026-12-21. Detalle y evidencia en
[`docs/informes/cierre-pendientes-2026-12-21.md`](docs/informes/cierre-pendientes-2026-12-21.md);
registro cronológico en [`docs/estado-de-etapas.md`](docs/estado-de-etapas.md).

- **I-09 (cola de preferencias sin tope y cierre a 5 s frente a `busy_timeout` de 30 s):**
  canal acotado (64; el productor espera hueco con `WriteAsync`) y `FlushTimeout` =
  `busy_timeout` + 5 s, consumido por la app y por el adaptador al liberarse.
- **I-06 e I-05 (extractor PDF):** máquina de estados de operandos (solo se narra el texto
  mostrado por `Tj`, `TJ`, `'` y `"`; se saltan comentarios e imágenes en línea) y
  recursos `/Font` por página con herencia de `/Resources`; el mapa global queda como
  reserva para PDF sin árbol de páginas.
- **B-08:** `SymbolProcessor` consulta el catálogo una sola vez por token.
- **M-03 (debounce de las estadísticas del editor):** no adoptado; la memoización por
  versión del texto ya evita el recálculo (decisión documentada).
- **Revisión profunda de la CLI y del code-behind de la App:** se corrigieron la parada
  pedida antes de que la lectura llegara al motor (podía esperar hasta el timeout de
  30 min, misma familia que S-04), el código de salida 0 con opción inválida, `-h`
  consumido como valor, el barrido de copias que el historial reabre, la espera de
  cierre en el hilo de UI, Shell y páginas reutilizados al recrear la Activity,
  `LaunchMode`, rutas y fechas fuera de rango.
- **Setters de SAPI bajo la compuerta:** `SetRate`/`SetVolume` ya no escriben en
  `SpeechSynthesizer` fuera de la compuerta; guardan el valor deseado y se aplican al
  inicio de cada síntesis o lectura. Cierra la carrera latente que el informe de cierre
  listaba como no adoptada (se corrigió después, en `f053833`); no tiene prueba
  determinista nueva porque retener la compuerta exigiría una costura de prueba en el
  adaptador.

| Comprobación | Resultado |
|---|---|
| Suites rápidas Core / Infrastructure / CLI / App / Integración Core | ✅ **761 + 206 + 99 + 148 + 21 = 1235/1235** (re-ejecutadas en esta máquina) |
| `Lector.Integration.Windows` (clases B/D, SAPI y MediaPlayer reales) | ✅ 31/31 (re-ejecutado en esta máquina) |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 |
| `Lector.App` Windows Release `-warnaserror` | ✅ 0 errores, 0 advertencias (re-verificado en esta máquina) |
| `Lector.App` Android Debug `-warnaserror` | ✅ 0 errores, 0 advertencias (registrado en `docs/informes/cierre-pendientes-2026-12-21.md`) |

Riesgos residuales vigentes: R-03 y R-04 (carreras de baja probabilidad, aceptadas),
R-07 (traza de diagnóstico completa a `stderr`), R-08 (timeout fijo de 30 min por
lectura y heurística de voz «Online»; no adoptado) y R-10 (validación en Android real y
evaluación perceptual, sin hardware ni escucha humana). R-09 quedó cerrado al fijar
las acciones de CI por SHA (`43c0596`) y R-11 el 2026-12-23 (ver la sección final).
Tampoco se implementan modelos TTS locales, recursos de voz importables ni handoff
nativo sin hueco, declarados en
[`docs/multiplataforma-voces.md`](docs/multiplataforma-voces.md) y en
[`docs/arquitectura/ADR-0003-sistema-de-audio.md`](docs/arquitectura/ADR-0003-sistema-de-audio.md).

## Corrección: SQLite cifrado y CVE-2025-6965 (2026-12-21)

**R-11 — Motor SQLite vulnerable en el almacén cifrado, antes documentado como
corregido (ALTA documental; riesgo de explotación bajo hoy; abierto el 2026-12-21 y
cerrado el 2026-12-23).** Detalle en
[`docs/informes/correccion-sqlite-cve-2025-6965-2026-12-21.md`](docs/informes/correccion-sqlite-cve-2025-6965-2026-12-21.md).

- **Evidencia:** los binarios nativos distribuidos contienen SQLite **3.39.2**:
  `e_sqlcipher.dll` (Windows x64) y `libe_sqlcipher.so` (Android arm64), aportados por
  `SQLitePCLRaw.lib.e_sqlcipher` 2.1.11 y `SQLitePCLRaw.lib.e_sqlcipher.android`
  2.1.11. **CVE-2025-6965** afecta a SQLite < 3.50.2 (corrupción de memoria cuando el
  número de términos agregados supera el de columnas; CVSS 3.1: 7.7, ALTA) y se
  corrigió en 3.50.2.
- **Causa:** al activar el cifrado en reposo (R-06) se sustituyó `e_sqlite3` por
  `SQLitePCLRaw.bundle_e_sqlcipher` 2.1.11 (su última versión en NuGet, publicada el
  2025-03-07, marcada como obsoleta «Legacy» y con binarios descritos por el propio
  paquete como «unofficial and unsupported»). Las afirmaciones de F-08 y de la
  auditoría del 2026-12-19 sobre `e_sqlite3` 3.53.3 y la CVE corregida eran falsas
  para el binario realmente distribuido.
- **Riesgo real:** bajo hoy. Las consultas del proyecto son fijas y parametrizadas,
  sin SQL controlado por el usuario; la CVE exige una consulta agregada malformada.
  Lo grave es que la auditoría afirmaba algo falso y que el SCA de NuGet
  (`dotnet list package --vulnerable`) no inspecciona la versión embebida en el
  binario nativo. El paquete está obsoleto y sin mantenimiento.
- **Corrección documental aplicada (2026-12-21):** F-08, las notas de las auditorías
  anteriores, el comentario de `Lector.Infrastructure.csproj`, `ADR-0001`,
  `docs/estado-de-etapas.md` y `docs/cambios-aplicados.md` se alinearon con el binario
  real. No se cambió la dependencia en esta pasada.
- **Resuelto (2026-12-23):** R-11 se cerró con `SQLite3MC.PCLRaw.bundle` 2.8.0
  (SQLite 3.54.1), manteniendo el formato SQLCipher 4; ver la sección siguiente.

| Comprobación | Resultado |
|---|---|
| `e_sqlcipher.dll` win-x64 (bundle 2.1.11) | 3.39.2 |
| `libe_sqlcipher.so` Android arm64 (bundle 2.1.11) | 3.39.2 |
| CVE-2025-6965 (NVD) | afecta a SQLite < 3.50.2; corregida en 3.50.2 |
| Última versión de `SQLitePCLRaw.bundle_e_sqlcipher` en NuGet | 2.1.11 (2025-03-07; obsoleta «Legacy») |

## Cierre de R-11: SQLite3MC 2.8.0 y SQLite 3.54.1 (2026-12-23)

**R-11 — CERRADO.** El almacén cifrado usa `SQLite3MC.PCLRaw.bundle` **2.8.0**, que
embebe SQLite **3.54.1** (posterior a 3.50.2) en Windows y Android, y conserva el formato
SQLCipher 4 de las bases existentes. Detalle en
[`docs/informes/cierre-r11-sqlite3mc-2026-12-23.md`](docs/informes/cierre-r11-sqlite3mc-2026-12-23.md).

| Comprobación | Resultado |
|---|---|
| `SQLite3MC.PCLRaw.bundle` / `.lib` / `.provider` (lock de Infrastructure) | 2.8.0; sin `bundle_e_sqlcipher` ni `e_sqlcipher` |
| `SQLitePCLRaw.core` resuelto | 3.0.2 |
| `sqlite3mc.dll` win-x64 y `libsqlite3mc.so` Android (arm64, arm, x64, x86) | cadena de versión **3.54.1** |
| CVE-2025-6965 | afecta a SQLite < 3.50.2; 3.54.1 no está afectada |
| Formato | SQLCipher 4 (`PRAGMA cipher = 'sqlcipher{legacy=4}'`, clave cruda de 32 bytes); bases existentes sin migración |
| Guardas en pruebas | `NativeEngine_IsAtLeastTheVersionThatFixesCve2025_6965` (`sqlite_version()` ≥ 3.50.2) y `EncryptedStore_UsesSqlCipherFourFormat` (cifrado `sqlcipher`, `legacy` 4) |
| Verificación 2026-12-23/24 | suites rápidas + Integración Core: **1250/1250** (Core 762, Infrastructure 213, CLI 99, App 155, Integración Core 21); Integración Windows clase B 22/22; `comprobar-capas.ps1` EXIT=0; `Lector.App` Windows y Android Debug `-warnaserror` con 0 errores y 0 advertencias |

R-11 deja de figurar entre los riesgos residuales abiertos. Quedan R-03 y R-04 (carreras
de baja probabilidad, aceptadas), R-07 (traza a `stderr`), R-08 (timeout fijo y heurística
de voz «Online»; no adoptado) y R-10 (validación en Android real y evaluación perceptual).
La guarda de versión se ejecuta en cada pasada de `Lector.Infrastructure.Tests` (también en
CI); `dotnet list package --vulnerable` sigue sin inspeccionar la versión nativa embebida.
