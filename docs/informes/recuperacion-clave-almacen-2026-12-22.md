# Recuperación cuando la clave del almacén no coincide (2026-12-22)

**Proyecto:** Lector Inteligente (`C:\Users\cordero\Desktop\proyecto de texto`)
**Tipo:** corrección de hallazgo de severidad alta (recuperación de arranque).
**Estado:** corregido y verificado en pruebas automatizadas; falta validar la pantalla en un dispositivo real.

---

## 1. Resumen

Si el archivo de la clave del almacén se pierde o se reemplaza (por ejemplo, `lector.key` en
Windows o la entrada de `SecureStorage` en Android), la aplicación genera una clave nueva en
silencio. La base cifrada existente deja de poder abrirse con esa clave y `LocalStore` lanzaba
`InvalidDataException` en su constructor. La aplicación resolvía el almacén al crear la ventana,
así que fallaba en **cada arranque** hasta que el usuario borraba archivos a mano.

Ahora ese caso se captura al arrancar y se muestra una pantalla que explica el problema y
permite **apartar la base y empezar de cero sin borrarla**. Los archivos se mueven a una carpeta
hermana `lector.db.keymismatch-<fecha>` y siguen intactos por si el usuario recupera la clave.
La pantalla también permite salir sin cambiar nada y reintentar si apartar falla (por ejemplo,
si otro proceso mantiene la base bloqueada).

## 2. Evidencia del problema

- `DpapiStorageKeyProvider` (Windows) y `SecureStorageKeyProvider` (Android) crean una clave
  nueva cuando no encuentran la anterior; no avisan ni conservan la relación con la base.
- `LocalStore` compara el testigo HMAC `.keycheck` con la clave actual y lanzaba
  `InvalidDataException` antes de abrir la base.
- `App` resolvía `AppShell` y `IPreferencesStore` (que construyen `LocalStore`) en
  `CreateWindow` sin capturar esa excepción; la CLI ya imprimía el error y terminaba con
  código 1.
- El efecto era un fallo reproducible en todos los arranques de la app sin una salida desde
  la propia interfaz.

## 3. Cambios realizados

| Capa | Cambio |
|---|---|
| Shared | Nuevo `StorageKeyMismatchException` (deriva de `InvalidOperationException`; `InvalidDataException` es sellado en .NET 10). `UserFacingErrors.Describe` conserva su mensaje, como hace con `SpeechEngineBusyException`. |
| Core | Nuevo contrato `IStorageRecovery` con `QuarantineUnreadableStore()`. |
| Infrastructure | `LocalStore` lanza `StorageKeyMismatchException` al fallar el testigo de clave. Si falta el testigo y la base cifrada no se abre, solo se aparta como corrupta cuando alguna copia de seguridad se valida con la clave actual; si no, se informa como clave no válida (conservando los archivos). Tras recuperar de una copia se reescribe el testigo. |
| Infrastructure | Nuevo `LocalStoreRecovery` (implementa `IStorageRecovery`): cierra el pool de SQLite y mueve la base, `-wal`, `-shm`, `-journal`, `.keycheck` y las copias `.bak-*` a una carpeta `lector.db.keymismatch-<UTC yyyyMMddHHmmss>` junto a la base (sufijo `-2`, `-3`… si coincide). Si algo falla a medias, devuelve a su sitio lo ya movido y propaga el error; nunca borra archivos para deshacer. |
| Presentation | Nuevo `StorageRecoveryViewModel`: textos en español que explican el problema, `RecoverCommand` (aparta fuera del hilo de UI y avisa al host), `ExitCommand` (salir sin cambios), estado ocupado y mensajes de error con reintento. |
| App | `App` resuelve las preferencias de forma diferida y captura `StorageKeyMismatchException` en `CreateWindow` para mostrar `RecoveryPage` como raíz de la ventana. Tras apartar la base se resuelven de nuevo el Shell y las preferencias (con un almacén nuevo) y se sustituye la página de la ventana. `MauiProgram` registra `IStorageRecovery` y `Func<IPreferencesStore>`; el resto de `Lector.App` solo conoce el contrato de Core. |
| App | Nueva `Views/RecoveryPage.xaml` (+ code-behind) con la tarjeta de explicación, indicador de actividad, error y botones «Apartar la base y empezar de cero» y «Salir sin cambiar nada». |

La CLI no necesitó cambios: ya captura cualquier excepción de arranque, muestra
`UserFacingErrors.Describe(ex)` (que ahora conserva el mensaje de clave) y termina con código 1.

## 4. Garantías de no pérdida de datos

- Una clave equivocada **no** aparta la base al abrir: la excepción se lanza antes de tocar
  archivos, y el usuario decide desde la pantalla de recuperación.
- Al apartar no se borra nada: los archivos se mueven con su nombre original a la carpeta de
  cuarentena. Las copias `.bak-*` dejan de estar en la carpeta de datos, así que el almacén
  nuevo no las ve ni las rota.
- La carpeta apartada conserva base, testigo y copias: abrirla con la clave antigua sigue
  funcionando (comprobado en pruebas).
- Si mover un archivo falla (bloqueo, permisos), se intenta deshacer lo movido, se elimina la
  carpeta vacía y se conserva el almacén original en su sitio; la pantalla muestra el error y
  permite reintentar.
- Tras apartar, el almacén nuevo se crea vacío con la clave actual; los datos antiguos no se
  mezclan ni se exponen.

## 5. Pruebas añadidas

En `tests/Lector.Infrastructure.Tests/EncryptedStoreTests.cs`:

- `EncryptedStore_WithWrongKey_FailsClearlyAndKeepsTheFile` (actualizada al nuevo tipo de
  excepción; comprueba que no se crea ninguna carpeta de cuarentena).
- `Quarantine_MovesDatabaseKeyCheckAndBackupsWithoutDeletingThem`.
- `Quarantine_WithoutStoreFiles_ReturnsEmpty`.
- `Quarantine_WhenAFileCannotBeMoved_KeepsTheStoreInPlace` (solo Windows).
- `EncryptedStore_WithoutKeyCheckAndWrongKey_ReportsKeyMismatchAndKeepsFiles`.
- `EncryptedStore_WithoutKeyCheckAndCorruptDatabase_RestoresValidBackupAndRewritesKeyCheck`.

En `tests/Lector.App.Tests/StorageRecoveryViewModelTests.cs`:

- `InitialState_ExplainsProblemAndOffersBothActions`.
- `Recover_QuarantinesAndOpensAppWithThePreservedLocation`.
- `Recover_WhenQuarantineFails_ShowsErrorAndAllowsRetry`.
- `Recover_WhenHostCannotOpenNewStore_ReportsItAfterQuarantine`.
- `Recover_IgnoresRepeatedExecutionsWhileBusy`.
- `Exit_LeavesTheStoreUntouchedAndInvokesTheExitAction`.
- `Exit_WithoutExitAction_DoesNothing`.

En `tests/Lector.Core.Tests/UserFacingErrorsTests.cs`:

- `KeepsStorageKeyMismatchMessage`.

## 6. Verificación

| Comprobación | Resultado |
|---|---|
| `Lector.Core.Tests` | ✅ 762/762 (antes 761; +1) |
| `Lector.Infrastructure.Tests` | ✅ 211/211 (antes 206; +5) |
| `Lector.Cli.Tests` | ✅ 99/99 |
| `Lector.App.Tests` | ✅ 155/155 (antes 148; +7) |
| `Lector.Integration.Core` | ✅ 21/21 |
| Total | ✅ **1248/1248** (antes 1235; +13, ninguna prueba eliminada) |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 |
| `Lector.App` Windows Release `-warnaserror` | ✅ 0 errores, 0 advertencias (2026-12-22) |
| `Lector.App` Android Debug `-warnaserror` | ✅ 0 errores, 0 advertencias (2026-12-22) |

Todas las suites y builds se ejecutaron en esta máquina el 2026-12-22. La compilación
MAUI incluye XamlC, por lo que valida los bindings compilados de `RecoveryPage.xaml`.

## 7. Archivos nuevos y modificados

- `src/Lector.Shared/Errors/StorageKeyMismatchException.cs` (nuevo).
- `src/Lector.Shared/Errors/UserFacingErrors.cs`.
- `src/Lector.Core/Abstractions/StorageRecovery.cs` (nuevo).
- `src/Lector.Infrastructure/Storage/LocalStore.cs`.
- `src/Lector.Infrastructure/Storage/LocalStoreRecovery.cs` (nuevo).
- `src/Lector.Presentation/ViewModels/StorageRecoveryViewModel.cs` (nuevo).
- `src/Lector.App/App.xaml.cs`.
- `src/Lector.App/MauiProgram.cs`.
- `src/Lector.App/Views/RecoveryPage.xaml` y `.xaml.cs` (nuevos).
- `tests/Lector.Infrastructure.Tests/EncryptedStoreTests.cs`.
- `tests/Lector.App.Tests/StorageRecoveryViewModelTests.cs` (nuevo).
- `tests/Lector.Core.Tests/UserFacingErrorsTests.cs`.
- `docs/estado-de-etapas.md`, `docs/informes/README.md`, `README.md` y este informe.

## 8. Límites y pendientes

- La pantalla se verificó por compilación y por pruebas del ViewModel; no se ejecutó en un
  dispositivo o emulador Android real (no hay dispositivo conectado en este equipo).
- Si el usuario pierde la clave, los datos apartados no se pueden descifrar sin ella; la
  carpeta se conserva para no destruirlos y poder recuperarlos si la clave aparece.
- R-11 (SQLite 3.39.2 en `SQLCipher` 2.1.11, CVE-2025-6965) sigue abierto y es independiente
  de esta corrección.
