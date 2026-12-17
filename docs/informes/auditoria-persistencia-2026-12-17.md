# Sistema de persistencia e integridad de datos

**Fecha:** 2026-12-17
**Alcance:** `LocalStore` (SQLite), `PreferencesStoreAdapter`, `VoicePersistence`,
historial de lectura, guardado de texto de la CLI y temporales de audio.
**Método:** auditoría primero, implementación después y verificación al final.

## 1. Diagnóstico inicial

La persistencia ya era razonablemente sólida (SQLite con parámetros y transacciones,
WAL, `busy_timeout` de 5 s, cuarentena de bases corruptas y cola FIFO de escrituras),
pero la auditoría encontró huecos reales:

| # | Hallazgo | Gravedad |
|---|---|---|
| P-01 | `BEGIN` diferido en escrituras: bajo concurrencia SQLite falla con `database is locked` sin aplicar el `busy_timeout` (la prueba `Store_SupportsConcurrentReadsAndWrites` fallaba en la línea base) | Alta |
| P-02 | Sin verificación de integridad al abrir: la corrupción solo se descubría cuando SQLite lanzaba, no con `quick_check` | Media |
| P-03 | Sin copias de seguridad ni política de rotación; una base corrupta se apartaba pero no se recuperaba nada | Alta |
| P-04 | Sin migraciones reales: solo se estampaba `user_version`; un esquema viejo se marcaba como nuevo sin crear lo que faltaba | Media |
| P-05 | Cualquier `SqliteException` provocaba cuarentena, incluida una base bloqueada o inaccesible | Media |
| P-06 | Un valor JSON corrupto se degradaba en silencio, sin diagnóstico de qué clave falló | Baja |
| P-07 | `LocalStore.Dispose` no impedía reabrir la base tras liberarla | Baja |
| P-08 | El `--save` de la CLI escribía directo sobre el destino: un corte dejaba el archivo truncado | Media |

Datos persistentes identificados: preferencias y selección de voz/perfil (críticos),
perfiles de voz guardados (críticos), historial de lectura (recuperable), tema de la
interfaz (preferencia cosmética, en `Preferences` nativo de MAUI) y temporales de
audio (desechables, con limpieza).

## 2. Causas raíz

- **RC-1:** las transacciones de escritura empezaban en modo diferido; el paso de
  lectura a escritura no admite el manejador de espera de SQLite.
- **RC-2:** no existía una capa que verificara la base antes de usarla; el manejo de
  errores era reactivo y sin distinguir el tipo de fallo.
- **RC-3:** no había estrategia de copias ni de migración: el esquema se daba por
  bueno a partir de `user_version`.
- **RC-4:** los diagnósticos se perdían en los caminos de degradación silenciosa.
- **RC-5:** la escritura de archivos de texto no usaba temporal + reemplazo.

## 3. Arquitectura de persistencia anterior

- SQLite local (`lector.db` en `FileSystem.AppDataDirectory`), WAL, una conexión por
  operación, `busy_timeout` de 5 s.
- Esquema creado con `CREATE TABLE IF NOT EXISTS`; `user_version` solo se estampaba.
- Cuarentena de la base ante cualquier excepción de SQLite al arrancar.
- Preferencias serializadas por una cola FIFO con volcado al suspender/cerrar.
- `--save` de la CLI con `File.WriteAllTextAsync` directo.

## 4. Arquitectura nueva

- **Apertura verificada:** `PRAGMA quick_check` antes de migrar o usar la base.
- **Migraciones versionadas:** un paso por versión destino, cada uno en su propia
  transacción junto con `user_version` (esquema y versión revierten juntos).
- **Copias consistentes:** `VACUUM INTO` (instantánea coherente aunque haya WAL),
  rotación acotada a las tres últimas y como máximo una diaria.
- **Recuperación:** corrupción → cuarentena del archivo original (nunca se borra) →
  restauración de la copia válida más reciente (validada antes y después) → si no
  hay copia válida, base vacía.
- **Escrituras concurrentes:** `BEGIN IMMEDIATE` en todo bloque de escritura.
- **Escritura atómica de texto:** temporal en el mismo directorio, descarga a disco
  y reemplazo por rename con reintentos acotados.
- **Diagnóstico sin datos privados:** se registra la clave que falló, nunca su valor.

## 5. Archivos modificados

- `src/Lector.Infrastructure/Storage/LocalStore.cs`
- `src/Lector.Cli/Program.cs`
- `tests/Lector.Infrastructure.Tests/InfrastructureTests.cs` (la versión de esquema esperada pasa a ser la constante `CurrentSchemaVersion`)

## 6. Archivos nuevos

- `src/Lector.Core/IO/AtomicFile.cs`
- `tests/Lector.Core.Tests/AtomicFileTests.cs`
- `tests/Lector.Infrastructure.Tests/PersistenceIntegrityTests.cs`
- `docs/informes/auditoria-persistencia-2026-12-17.md` (este informe)

## 7. Estrategia de recuperación

1. Al abrir se ejecuta `quick_check`; cualquier anomalía se trata como corrupción.
2. El archivo dañado (con sus `-wal` y `-shm`) se mueve a `lector.db.corrupt-<fecha>`.
3. Se enumeran las copias de la más reciente a la más antigua y se valida cada una
   con `quick_check` en modo solo lectura.
4. La primera válida se copia al destino y se vuelve a abrir con verificación; si
   falla, el error se propaga (no se declara una recuperación sin comprobarla).
5. Si no hay copia válida, se crea una base vacía y se conserva la dañada.
6. Un bloqueo o un problema de permisos **no** provoca cuarentena: solo la
   corrupción real (`SQLITE_CORRUPT`/`SQLITE_NOTADB`).

## 8. Estrategia de copias de seguridad

- Se crean con `VACUUM INTO` al abrir la base cuando la más reciente supera 24 h.
- Antes de cualquier migración se crea una copia obligatoria del estado previo.
- Rotación: se conservan las 3 más recientes (`LocalStore.MaxBackups`).
- Una copia ilegible se ignora y se prueba la siguiente.
- Un fallo al copiar no impide arrancar: se registra como advertencia.

## 9. Migraciones implementadas

| Versión | Contenido |
|---|---|
| v1 | Tablas `Settings` y `VoiceProfiles` |
| v2 | Tabla `ReadingHistory` |
| v3 | Índices `IX_ReadingHistory_AddedAtUtc` y `IX_ReadingHistory_SourcePath` |

- Son idempotentes y aditivas: nunca eliminan datos.
- Una base con `user_version` mayor que la admitida **no** se degrada: se avisa y se usa tal cual, para no perder columnas que esta versión no conoce.
- Una migración fallida revierte esquema y versión; la copia previa queda intacta.

## 10. Pruebas añadidas

Persistencia (`PersistenceIntegrityTests`, 9):
migración real desde v1 conservando datos; rotación de copias; restauración desde la copia más reciente; copia más reciente inválida → se usa la anterior válida; JSON corrupto diagnosticado sin exponer el valor; versión futura no degradada; migración fallida con rollback y copia; `Dispose` idempotente y sin uso posterior; dos instancias escribiendo a la vez sin perder escrituras.

Escritura atómica (`AtomicFileTests`, 6):
creación y reemplazo; creación de directorios; UTF-8 sin BOM; fallo que conserva el destino y limpia el temporal; cancelación sin temporales; escritores concurrentes con un archivo final completo.

Además se corrigió la prueba existente de versión de esquema (ahora contrasta con la constante) y la prueba de concurrencia preexistente pasa a verde con el arreglo de `BEGIN IMMEDIATE`.

## 11. Resultados de compilación

| Comprobación | Resultado |
|---|---|
| `dotnet build src/Lector.Infrastructure` (`TreatWarningsAsErrors`) | ✅ 0 errores, 0 advertencias |
| `dotnet build src/Lector.App` Windows `-warnaserror` | ✅ 0 errores, 0 advertencias (2 m 57 s) |
| `scripts/comprobar-capas.ps1` | ✅ límites de capas, pureza de presentación y grafo de referencias correctos |

CLI, Presentación, Shared y las suites de prueba compilan como parte de `dotnet test`.
La compilación Android no se ejecutó en esta ronda; los cambios son de código
compartido y multiplataforma (SQLite y `System.IO`), ya validados en Windows.

## 12. Resultados de pruebas

| Suite | Línea base | Ahora |
|---|---|---|
| `Lector.Core.Tests` | 629 | ✅ **635/635** (+6 de `AtomicFile`) |
| `Lector.Infrastructure.Tests` | 169 (1 fallaba) | ✅ **178/178** (+9 de persistencia) |
| `Lector.Cli.Tests` | 34 | ✅ **34/34** |
| `Lector.App.Tests` | 145 | ✅ **145/145** |
| **Total** | **977** | ✅ **992/992** |

Sin eliminar ninguna prueba previa. El fallo de concurrencia de la línea base quedó
corregido en el código, no desactivando la prueba.

## 13. Riesgos restantes

- **Cierre en Android:** el volcado al suspender espera como máximo 5 s; si el
  proceso se mata antes, la última escritura puede perderse (la copia diaria limita
  el daño a esa sesión).
- **Downgrade de versión:** abrir con una versión antigua de la app una base nueva
  no se detecta por esta versión (solo se protege al revés); distribuir siempre
  versiones hacia delante.
- **Carreras entre procesos:** dos instancias iniciando exactamente a la vez pueden
  competir al crear/rotar copias; la rotación borra las más antiguas, nunca la recién
  creada, y una copia inválida se descarta al restaurar.
- **Permisos y disco lleno:** no se simulan en las pruebas automáticas; una escritura
  fallida revierte su transacción y se reporta al llamador.
- **Validación en dispositivo:** la integración con el ciclo de vida MAUI
  (suspensión/cierre) solo puede probarse en dispositivo real.
- **Tema de la interfaz:** sigue en `Preferences` nativo de MAUI por ser una
  preferencia cosmética recuperable; no se duplica en SQLite a propósito.
