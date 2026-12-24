# Auditoría integral de seguridad y robustez (2026-12-19)

**Proyecto:** Lector Inteligente (`C:\Users\cordero\Desktop\proyecto de texto`)
**Alcance:** `Lector.Shared`, `Lector.Core`, `Lector.Infrastructure`, `Lector.Presentation`,
`Lector.Cli`, `Lector.App` (MAUI Android/Windows), pruebas, scripts e instalador.
**Tipo:** revisión estática completa (SAST), análisis de dependencias (SCA), búsqueda de
secretos, revisión de privacidad/permisos, pruebas dinámicas controladas y fuzz testing
determinista sobre entradas no confiables.
**Entorno:** .NET SDK 10.0.404, TFM `net10.0`, workloads MAUI 10.0.110, Windows x64.
**Estado:** auditoría ejecutada y correcciones aplicadas con pruebas de regresión.

> **Corrección posterior (2026-12-21):** la sección 7 daba por corregida CVE-2025-6965
> citando `e_sqlite3` 3.53.3. El proyecto cifra con `SQLitePCLRaw.bundle_e_sqlcipher`
> 2.1.11, cuyo binario nativo contiene SQLite 3.39.2, afectado por esa CVE.
> `dotnet list package --vulnerable` no inspecciona el binario nativo. Ver
> [`../../SECURITY_AUDIT.md`](../../SECURITY_AUDIT.md) (R-11) y el informe
> [`correccion-sqlite-cve-2025-6965-2026-12-21.md`](correccion-sqlite-cve-2025-6965-2026-12-21.md).

---

## 1. Resumen ejecutivo

El proyecto llega a esta auditoría ya endurecido por revisiones anteriores. No se
encontraron secretos expuestos, transmisiones de red, telemetría ni vulnerabilidades
conocidas en las dependencias analizadas (`dotnet list package --vulnerable
--include-transitive`: sin paquetes vulnerables en los cinco proyectos principales y en
las cuatro suites unitarias).

Sí se encontraron y corrigieron defectos reales, uno de ellos **ALTO**:

- un **desbordamiento de entero en el parser RTF** (`\binN` enorme) que producía
  `IndexOutOfRangeException` con un RTF diminuto (crashedel importador). Lo descubrió el
  fuzz determinista añadido en esta auditoría.
- un **bloqueo del prompt de la CLI** al listar o cambiar voces durante una lectura
  (en pausa podía quedar bloqueado hasta el tiempo máximo de sesión).
- el riesgo de que `--guardar` **sobrescribiera el documento de origen**.
- eventos tardíos de una sesión de audio anterior que podían **cerrar la sesión nueva**.
- varios defectos de validación y códigos de salida en la CLI, tolerancia incompleta a
  objetos liberados en SAPI, y limpiezas de datos/permisos en Android.

Además, la línea base del árbol de trabajo estaba **rota por artefactos corruptos con
bytes NUL** (residuo documentado de los cortes de energía del equipo): `obj/`,
`bin/`, dos `packages.lock.json` y metadatos de la caché NuGet. Se reparó y se verificó
después.

## 2. Método y herramientas

- Lectura estática del código fuente de todas las capas (excluidos `bin`, `obj`, `.git`).
- Búsqueda de patrones de riesgo: operaciones de archivo, capturas de excepción,
  `Path.*`, temporales, `HttpClient`/sockets/telemetría, permisos, secretos.
- SCA con `dotnet list package --vulnerable --include-transitive` en 9 proyectos.
- Pruebas dinámicas: suites reales del proyecto y fuzz determinista con semilla fija
  (`DocumentRobustnessTests`) sobre RTF, PDF, CMap, contenedores ZIP y el importador.
- Tres sub-auditorías independientes de solo lectura (CLI, motor de reproducción,
  privacidad/permisos), con cada hallazgo re-verificado contra el código antes de
  corregirlo o documentarlo.
- Recomendación de reparación de artefactos seguida: limpieza de `bin/obj`, borrado del
  paquete NuGet dañado y restauración forzada de los lock corruptos.

## 3. Línea base del entorno (hallazgos de infraestructura)

| ID | Hallazgo | Evidencia | Gravedad | Estado |
|---|---|---|---|---|
| E-01 | `tests/Directory.Build.props` tenía un comentario XML con `--` (`--collect`), XML inválido que rompía la restauración de **todas** las suites (`NETSDK1013: TargetFramework ""`). | `dotnet msbuild ... -getProperty:TargetFramework` → MSB4024 | ALTA (bloquea todo) | Corregido |
| E-02 | `PlaybackConcurrencyHardeningTests.cs:21` no compilaba: `Timeout.Infinite` se resolvía sobre un campo `TimeSpan` (`CS1061`). | Compilación de la suite Core | MEDIA | Corregido (`System.Threading.Timeout.Infinite`) |
| E-03 | `PlaybackInternalsTests` esperaba 15 ms de media para (10, 30, −5) ms; el valor correcto con el contrato implementado (negativo acotado a 0) es 40/3 ≈ 13,33 ms. La expectativa era aritméticamente imposible. | Ejecución de la suite Core | BAJA | Prueba corregida y documentada |
| E-04 | Archivos a cero con bytes NUL por cortes de energía: `tests/Lector.Cli.Tests/packages.lock.json`, `tests/Lector.App.Tests/packages.lock.json`, `installer/publish-final.log`, `installer/publish3.log`, y el paquete `coverlet.collector/10.1.1` de la caché NuGet global. | Restauración y lectura binaria (`0x00 is an invalid start of a value`) | ALTA (bloquea todo) | Lock regenerados con `--force-evaluate`; paquete borrado y re-descargado; artefactos limpiados |

Los dos logs de publicación cero no se pudieron recuperar; no aportan al producto y no se
tocaron.

## 4. Hallazgos de seguridad y robustez

Gravedad: ALTA (crash/DoS o pérdida de datos explotable con entrada pequeña), MEDIA
(incorrección funcional/privacidad acotada), BAJA (higiene), INFO (decisión).

| ID | Hallazgo | Gravedad | Estado |
|---|---|---|---|
| S-01 | RTF: `\bin2147483647` desborda `index + N` → índice negativo → `IndexOutOfRangeException` (crash del importador). | **ALTA** | Corregido + fuzz |
| S-02 | EPUB/DOCX: un XML inválido tras el saneado se filtraba como `XmlException` («error inesperado» al usuario). | MEDIA | Corregido |
| S-03 | CLI `--guardar` podía sobrescribir el documento de origen (pérdida de datos). | MEDIA | Corregido |
| S-04 | CLI: `voces`, `voz` y `--voz` esperan al sintetizador si hay lectura activa; en pausa el prompt quedaba bloqueado sin poder escribir `reanudar`. | **ALTA** | Corregido |
| S-05 | CLI: el apóstrofo se trataba como comilla a mitad de token y corrompía rutas (`C:\Users\O'Brien\...`). | MEDIA | Corregido |
| S-06 | CLI: `--guardar ""` / `--voz ""` se ignoraban en silencio. | BAJA | Corregido |
| S-07 | CLI: una línea con opciones inválidas y sin comando salía con código 0. | MEDIA | Corregido |
| S-08 | CLI: `voz NoExiste` (y `--voz NoExiste`) informaba pero salía con éxito. | MEDIA | Corregido |
| S-09 | CLI: `archivo` usaba solo el primer token e ignoraba el resto de la ruta. | BAJA | Corregido |
| S-10 | CLI: `salir` precedido de opciones no terminaba el bucle interactivo. | BAJA | Corregido |
| S-11 | SAPI: velocidad/volumen internos se actualizaban aunque el motor rechazara el cambio (estado mentido). | BAJA | Corregido |
| S-12 | SAPI: callbacks de cancelación no toleraban `ObjectDisposedException`; el registro del token quedaba fuera del `try/finally`; faltaba re-comprobar el dispose tras la compuerta. | MEDIA | Corregido |
| S-13 | `PlaybackSession`: eventos tardíos de la sesión anterior podían completar la sesión nueva con el terminal viejo. | MEDIA | Corregido |
| S-14 | Android: `allowBackup=false` no impide la transferencia directa entre dispositivos (Android 12+) sin reglas de extracción. | BAJA | Corregido |
| S-15 | Android: `ACCESS_NETWORK_STATE` declarado y no usado. | BAJA | Corregido |
| S-16 | Android: WAV de respaldo `lector-out-*` sin barrido de huérfanos y copia del documento en la caché del selector retenida indefinidamente. | MEDIA | Corregido |
| S-17 | Persistencia: los borrados (historial, preferencias) dejaban contenido recuperable en páginas libres. | BAJA | Corregido (`secure_delete=ON`) |

### Evidencia y corrección de los principales

**S-01 (ALTA).** `RtfTextExtractor.HandleEscape` hacía `Math.Min(rtf.Length, index + value)`;
con `\bin2147483647` la suma desborda a negativo y el bucle principal indexa con un valor
negativo. Reproducido por `DocumentRobustnessTests.RtfTextExtractor_FuzzedDocuments_NeverThrows`
en la iteración 0 (semilla 20261219). Corrección: `value > rtf.Length - index ? rtf.Length
: index + value`, idéntica en `SkipFallback`. Prueba: el fuzz y la regresión dirigida pasan (9/9).

**S-02 (MEDIA).** `ZipTextExtractor.LoadSafe` reintentaba el XML saneado y dejaba escapar
la segunda `XmlException`. Ahora se normaliza a `InvalidDataException` («El XML del
documento no es válido»), que el usuario recibe como formato no válido y no como error
inesperado. Verificado por el fuzz de `DocumentImporter` sobre DOCX/EPUB aleatorios.

**S-03 (MEDIA).** `FileCommand` compara rutas completas y rechaza `--guardar` cuando el
destino es el propio documento; antes `AtomicFile` lo reemplazaba.

**S-04 (ALTA).** `CliPlaybackService.IsActive` expone reproducción activa; los comandos de
voz y el bloque `--voz` responden «usa 'detener' antes…» sin esperar la compuerta del
motor. Antes, con la lectura en pausa, el prompt esperaba hasta el timeout de 30 minutos.

**S-13 (MEDIA).** `PlaybackSession` captura la generación vigente antes de suscribirse y
descarta eventos con generación ≤ base (la generación 0 se sigue aceptando para motores
que no la informan).

**S-14/S-15/S-16 (Android).** Se añadió `data_extraction_rules.xml` (excluye copia y
transferencia para todos los dominios) y `fullBackupContent="false"` para Android ≤ 11; se
retiró `ACCESS_NETWORK_STATE`; se barre `lector-out-*` al arrancar; las copias del selector
se mueven a `lector-imports` con barrido diario acotado. Verificado en el manifiesto
fusionado de Debug: `dataExtractionRules="@xml/data_extraction_rules"`,
`fullBackupContent="false"` y sin `ACCESS_NETWORK_STATE`. `Lector.App` compila para
Android con 0 advertencias.

**S-17.** Cada conexión SQLite ejecuta `PRAGMA secure_delete=ON` antes de usar la base.

## 5. Controles verificados (sin hallazgo)

| Ámbito | Resultado |
|---|---|
| Inyección SQL | No: conexión con `SqliteConnectionStringBuilder` y parámetros en todas las sentencias. |
| Ejecución de código del usuario | No: analizador léxico; no se ejecuta el documento. |
| Zip slip | No: solo lectura de entradas; nunca se extraen a disco. |
| XXE | No: `XmlResolver = null`, `DtdProcessing.Ignore`.
| SSML / inyección en TTS | No: APIs de texto plano.
| Red/telemetría | No: sin `HttpClient`, sockets ni analytics en `src`. El manifiesto fuente de Android no declara `INTERNET`; el fusionado de **Debug** sí lo incluye (compilación depurable del toolchain). El fusionado de Release no se verificó en esta pasada. |
| Permisos | Tras S-15 el manifiesto fuente no declara ningún permiso propio (verificado además en el fusionado de Debug: `ACCESS_NETWORK_STATE` ya no aparece). |
| Secretos | No: búsqueda de claves privadas, tokens (`ghp_`, `xox`, `sk-`, `AIza`, `AKIA`) y contraseñas sin coincidencias reales.
| Contenido en logs | Los motores registran generación/contadores; el importador solo el nombre del archivo; `LocalStore` nunca registra valores.
| Temporales de audio | Borrado al liberar + `DeleteOnClose` + seguimiento de huérfanos y barrido al arrancar (`lector-tts-` y `lector-out-`).
| Presupuesto de importación | Global por caracteres (`ImportBudget`), por entrada y por documento.

## 6. Archivos modificados en esta auditoría

Correcciones de producto:

- `src/Lector.Infrastructure/Documents/RtfTextExtractor.cs` (S-01)
- `src/Lector.Infrastructure/Documents/ZipTextExtractor.cs` (S-02)
- `src/Lector.Infrastructure/Storage/LocalStore.cs` (S-17)
- `src/Lector.Cli/CliCommandLine.cs` (S-05, S-06, S-07)
- `src/Lector.Cli/CliApplication.cs` (S-04, S-07, S-08)
- `src/Lector.Cli/CliState.cs`, `Commands/ExitCommand.cs` (S-10)
- `src/Lector.Cli/Commands/FileCommand.cs` (S-03, S-09)
- `src/Lector.Cli/Commands/VoiceCommand.cs`, `Commands/VoicesCommand.cs`, `Services/CliVoiceService.cs` (S-04, S-08)
- `src/Lector.Cli/Services/CliPlaybackService.cs` (S-04, tolerancia de cierre)
- `src/Lector.Cli/PlaybackSession.cs` (S-13)
- `src/Lector.Cli/SapiSpeechEngine.cs` (S-11, S-12)
- `src/Lector.App/Platforms/Android/AndroidManifest.xml` y `Platforms/Android/Resources/xml/data_extraction_rules.xml` (S-14, S-15)
- `src/Lector.App/Speech/AndroidAudioOutput.cs`, `Speech/AndroidSpeechSynthesizer.cs` (S-16)
- `src/Lector.App/Platform/MauiPlatformServices.cs` (S-16)

Reparación del árbol de trabajo:

- `tests/Directory.Build.props` (E-01)
- `tests/Lector.Core.Tests/PlaybackConcurrencyHardeningTests.cs` (E-02)
- `tests/Lector.Core.Tests/PlaybackInternalsTests.cs` (E-03)
- `tests/Lector.Cli.Tests/packages.lock.json`, `tests/Lector.App.Tests/packages.lock.json` (E-04, regenerados)

## 7. Dependencias

`dotnet list package --vulnerable --include-transitive` sobre Shared, Core,
Infrastructure, Presentation, CLI y las cuatro suites unitarias: **sin paquetes
vulnerables**. Versiones principales: `Microsoft.Data.Sqlite 10.0.15` (la nota original
decía «SQLite con CVE-2025-6965 corregida»; **era falsa** para el motor cifrado realmente
usado, ver corrección del 2026-12-21), `System.Speech 10.0.15` (ya actualizado
desde la recomendación anterior), `Microsoft.Maui.Controls 10.0.110`. No se actualizó
ningún paquete en esta pasada: no había motivo de seguridad.

## 8. Pruebas nuevas

- `tests/Lector.Infrastructure.Tests/DocumentRobustnessTests.cs` (9 casos): fuzz determinista de
  `PdfCMap`, `PdfTextExtractor`, `RtfTextExtractor` y `DocumentImporter` (archivos PDF,
  DOCX, EPUB, RTF, TXT y código aleatorios), presupuesto agotado y cancelación.
- CLI (12 nuevas): apóstrofo en tokens, valor vacío, conteo de errores, salida con opciones
  inválidas, voz inexistente, voz/voces durante reproducción, unión de argumentos de
  `archivo`, colisión `--guardar`/origen, salida tras opciones y generación obsoleta en
  `PlaybackSession`.

Ninguna prueba existente se eliminó. Las dos expectativas corregidas (E-02, E-03) eran
incorrectas y se documentan en el propio código.

## 9. Resultados de ejecución

| Comando | Antes (árbol recibido) | Después |
|---|---|---|
| `dotnet test Lector.Core.Tests` | ❌ no compilaba (E-02) | ✅ 728/728 |
| `dotnet test Lector.Infrastructure.Tests` | ❌ `deps.json` vacío (E-04) | ✅ 191/191 |
| `dotnet test Lector.Cli.Tests` | ❌ `assets.json` con NUL (E-04) | ✅ 96/96 |
| `dotnet test Lector.App.Tests` | ❌ `assets.json` con NUL (E-04) | ✅ 145/145 |
| Total suites unitarias | 0 ejecutables | ✅ **1160/1160** |
| `scripts/comprobar-capas.ps1` | — | ✅ EXIT=0 (UI, presentación, CLI y grafo) |
| SCA (`--vulnerable`) | — | ✅ 0 paquetes vulnerables (solo metadatos NuGet; no cubre el SQLite nativo, ver R-11) |
| `Lector.App` Windows `-warnaserror` | — | ✅ 0 errores, 0 advertencias (2026-12-19) |
| `Lector.App` Android `-warnaserror` | — | ✅ 0 errores, 0 advertencias (2026-12-19) |

## 10. Riesgos residuales y problemas pendientes

Documentados y no corregidos en esta pasada (ventana estrecha, decisiones de producto o
sin hardware para verificarlos):

| ID | Riesgo | Gravedad | Motivo |
|---|---|---|---|
| R-01 | Pausa solicitada justo al iniciar un fragmento: puede sonar un fragmento y el estado invertirse a `Playing`. | MEDIA | Ya documentado en la auditoría del motor de 2026-12-18; cerrar la ventana exige un protocolo de mano entre pausa y consumidor. |
| R-02 | `StopAsync`/`DisposeAsync` esperan al worker sin cota si un proveedor ignora la cancelación. | INFO | Riesgo conocido; acotar la espera exige decidir qué hacer con un worker abandonado. |
| R-03 | Actualización perdida de `_pauseGateVersion` si el hilo se expulsa entre dos instrucciones. | BAJA | No reproducido; requiere una carrera de planificación muy estrecha. |
| R-04 | Carrera entre `DisposeAsync` y una operación que espera en la compuerta de sesión. | BAJA | Carrera de apagado; algunas comprobaciones ya se añadieron en S-12. |
| R-05 | Las copias `.bak-*` y las bases en cuarentena conservan historial borrado. | BAJA | Se añadió `secure_delete`, pero borrar las copias de recuperación es una decisión de producto; documentado. |
| R-06 | Base de datos y preferencias sin cifrar en reposo. | INFO | Directorio privado del usuario; no hay credenciales, solo rutas, títulos y parámetros de voz. |
| R-07 | CLI: excepciones completas a stderr/`Trace` (incluye rutas absolutas). | INFO | Salida efímera; el mensaje al usuario sí está redactado. |
| R-08 | CLI: timeout fijo de 30 min por lectura; heurística de voz «Online»; rangos numéricos duplicados en mensajes; valor `fallback` muerto en el parser. | INFO | Decisiones de diseño o mantenibilidad sin impacto de seguridad demostrado. |
| R-09 | Acciones de CI referenciadas por etiqueta (`@v4`), no por SHA. | INFO | Recomendación de cadena de suministro; no se cambió para no alterar el CI sin ejecutarlo. |
| R-10 | Validación en dispositivo real (Android) y evaluación perceptual del audio. | INFO | Sin dispositivo/emulador; limitación ya conocida y declarada. |
| R-11 | Motor SQLite 3.39.2 en `SQLitePCLRaw.bundle_e_sqlcipher` 2.1.11 (Windows y Android), afectado por CVE-2025-6965. | ALTA documental; riesgo real bajo (consultas fijas y parametrizadas). | Descubierto y documentado el 2026-12-21: la auditoría lo daba por corregido. Documentación corregida; migración a SQLCipher de Zetetic o SQLite3MC/SQLCipher desde fuente pendiente. |

## 11. Comparación antes/después

- **Antes:** el árbol no permitía compilar ni ejecutar ninguna suite de pruebas (XML inválido, error de compilación, artefactos y locks a cero); el parser RTF caía con un RTF diminuto; la CLI podía bloquearse, sobrescribir el documento de origen y salir con éxito ante errores; Android retenía copias de documentos y podía transferir datos entre dispositivos.
- **Después:** 1160/1160 pruebas en verde, guardas de capas correctas, 0 dependencias vulnerables según NuGet (no cubre el SQLite 3.39.2 embebido en el binario nativo; ver R-11), compilación MAUI de Windows y Android con 0 advertencias, y las rutas de entrada hostiles cubiertas por fuzz determinista.
- Hallazgos corregidos: **17 de producto** (2 ALTA, 8 MEDIA, 7 BAJA) + **4 de entorno**.
- Hallazgos documentados: 10 (1 MEDIA acotada, 3 BAJA, 6 INFO/limitaciones).

## 12. Criterio de aceptación

La aplicación maneja ahora entradas inválidas, errores de plataforma, fallos de
almacenamiento y operaciones inesperadas sin comprometer la integridad de los datos ni
dejar el sistema en estados inconsistentes en lo corregido y verificado. Cada corrección
de producto tiene evidencia ejecutable (prueba de regresión o fuzz determinista). Lo que
no pudo verificarse en este entorno (Android real, audio perceptual) queda declarado como
pendiente, sin presentarse como terminado.
