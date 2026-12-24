# Base de datos local

El almacén de Lector Inteligente es una base SQLite cifrada (SQLCipher 4) con
tres tablas: ajustes, perfiles de voz e historial de lectura. La fachada pública
es `LocalStore` (`src/Lector.Infrastructure/Storage/LocalStore.cs`); el resto de
piezas son internas.

## Esquema (versión 3)

| Tabla | Columnas | Uso |
|---|---|---|
| `Settings` | `Key TEXT PRIMARY KEY`, `Value TEXT NOT NULL` | Preferencias serializadas en JSON. `GetSetting<T>` tolera JSON corrupto y registra solo la clave. |
| `VoiceProfiles` | `Id`, `Name`, `VoiceId`, `EngineId`, `Rate REAL`, `Volume REAL`, `Pitch REAL` | Perfiles de voz. Al leer se descartan filas con tipos inesperados o rangos inválidos. |
| `ReadingHistory` | `Id`, `Title`, `SourcePath`, `Format`, `IsCode INTEGER`, `AddedAtUtc INTEGER` | Historial de documentos, máximo 50 entradas, deduplicado por ruta sin distinguir mayúsculas. |

La versión del esquema se guarda en `PRAGMA user_version` y
`LocalStore.CurrentSchemaVersion` es 3. Las migraciones son pasos aditivos e
idempotentes (`SchemaMigrator`), cada uno en una transacción junto con el
aumento de versión; si un paso falla, esquema y versión revierten. Antes de
migrar se crea una copia `.bak-*`. Una base con versión superior a la admitida
no se degrada: se avisa y se usa tal cual.

## Conexiones y concurrencia

`StorageConnectionFactory` abre cada conexión, aplica la clave con
`PRAGMA cipher = 'sqlcipher{legacy=4}'` y `PRAGMA key = "x'<hex>'"` antes de
cualquier otra sentencia, y fija:

- `PRAGMA secure_delete=ON` para que borrar filas no deje su contenido en
  páginas libres;
- `PRAGMA busy_timeout=30000` y `DefaultTimeout=30 s` para escritores
  concurrentes (WAL permite leer mientras se escribe).

Las transacciones de escritura usan `BEGIN IMMEDIATE`. `SetSettings` y
`DeleteSettings` agrupan varias claves en una sola transacción.

## Cifrado y clave

- Formato: SQLCipher 4 con clave cruda de 32 bytes (sin KDF repetido por
  conexión). Las bases antiguas en claro se cifran al abrirse sobre una copia
  temporal verificada; después se borran sus copias internas.
- Windows: `DpapiStorageKeyProvider` protege la clave con DPAPI del usuario.
- Android: `SecureStorageKeyProvider` usa el Keystore del sistema.
- `StorageKeyCheck` guarda un HMAC-SHA256 de la clave en `<base>.keycheck`. Si
  no coincide, se lanza `StorageKeyMismatchException` **antes** de abrir o mover
  nada. Sin testigo, una base cifrada que no se abre con la clave actual se
  trata como clave no válida salvo que alguna copia se valide con esa clave.
- `LocalStoreRecovery.QuarantineUnreadableStore()` aparta base, `-wal`, `-shm`,
  `-journal`, testigo y copias a `lector.db.keymismatch-<fecha>` sin borrarlos.

## Copias y recuperación

- `BackupManager` crea copias consistentes con `VACUUM INTO` como máximo una vez
  al día; conserva las 3 más recientes (`LocalStore.MaxBackups`).
- Ante corrupción (`DatabaseCorruptionException` o códigos SQLite 11/26) se
  mueve la base dañada a `.corrupt-<fecha>`, se intenta restaurar la copia
  válida más reciente y se recrea una base vacía si no hay ninguna.
- Borrar o vaciar el historial elimina también las copias `.bak-*`, que se
  regeneran en la próxima apertura.
- Un fallo de copia o de borrado de copia no impide abrir el almacén: se
  registra en `IDiagnosticsSink`.

## Organización del código

```
src/Lector.Infrastructure/Storage/
  LocalStore.cs              Fachada pública y secuencia de arranque
  LocalStoreRecovery.cs      Cuarentena por clave no válida (IStorageRecovery)
  StorageFiles.cs            Utilidades de archivo (borrado, cabecera SQLite)
  Database/
    StorageConnectionFactory.cs
    SchemaMigrator.cs
    BackupManager.cs
    DatabaseCommand.cs
  Security/
    StorageKeyCheck.cs
    StoreEncryption.cs
  Repositories/
    SettingsRepository.cs
    VoiceProfileRepository.cs
    ReadingHistoryRepository.cs
```

## Pruebas

```powershell
dotnet test tests/Lector.Infrastructure.Tests/Lector.Infrastructure.Tests.csproj
```

Cubren migraciones v1→v3, copia previa y rollback, rotación de copias,
restauración desde copia válida, cuarentena por corrupción, cifrado de bases
antiguas, clave incorrecta sin pérdida de archivos, cuarentena por clave no
válida, concurrencia de dos instancias y liberación idempotente.
