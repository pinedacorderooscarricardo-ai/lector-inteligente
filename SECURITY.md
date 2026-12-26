# Política de seguridad de Lector Inteligente

## Modelo de seguridad

Lector Inteligente es una aplicación **offline y local**:

- No usa red, telemetría, cuentas ni servicios en la nube; el código del usuario
  nunca se ejecuta (el análisis es puramente léxico).
- El almacén local (preferencias, perfiles e historial) se cifra en reposo con
  SQLite3MC en formato SQLCipher 4 (AES-256) cuando el host entrega una clave.
  - Windows: clave de 32 bytes protegida con DPAPI del usuario (`lector.key`).
  - Android: clave protegida por el Keystore del sistema vía `SecureStorage`.
- La clave nunca se escribe junto a la base en claro. El binario nativo
  distribuido es SQLite 3.54.1 (SQLite3MC 2.8.0), no el antiguo `e_sqlcipher`.
- Los documentos importados se procesan con presupuestos de tamaño y de
  caracteres; los mensajes al usuario se sanean con `UserFacingErrors`.

### Regla de recuperación de clave

**Nunca se genera ni se sobrescribe silenciosamente una clave cuando la base no
se puede descifrar.** Los fallos al obtener o validar la clave se normalizan en
`StorageKeyAccessException` con un motivo `StorageKeyFailureKind` y conservan la
excepción original como `InnerException`:

| Motivo | Origen típico | ¿Se ofrece apartar el almacén? |
|---|---|---|
| `MalformedKey` | Blob DPAPI ilegible, Base64/longitud inválida en SecureStorage | Sí, tras explicar las consecuencias |
| `KeyMismatch` | El testigo HMAC de la base no corresponde a la clave | Sí, tras explicar las consecuencias |
| `AccessDenied` | `UnauthorizedAccessException` | No: reintentar o revisar permisos |
| `TemporarilyUnavailable` | `IOException` o cancelación del proveedor | No: reintentar |
| `ProviderUnavailable` | Fallo del Keystore/almacén seguro no clasificable | No: reintentar o salir |

Solo `MalformedKey` y `KeyMismatch` son recuperables apartando la base (con sus
WAL, diario, testigo y copias) a una carpeta hermana
`lector.db.keymismatch-<fecha>` si el usuario lo confirma; los archivos se
conservan para poder recuperarlos con la clave antigua y la pantalla de
recuperación permite copiar un diagnóstico saneado antes de actuar. Permisos,
indisponibilidad temporal y fallos del proveedor nunca se tratan como corrupción
de la clave.

Detalle técnico: [`DATABASE.md`](DATABASE.md).

## Inventario de datos y modelo de amenazas

Lector Inteligente es una aplicación offline: **ningún dato sale del
dispositivo** (sin red, sin cuentas, sin telemetría, sin permisos de red en
Android). Los activos y sus controles son:

| Dato | Dónde vive | Retención / borrado | Controles | Pruebas representativas |
|---|---|---|---|---|
| Documentos importados y texto extraído | Memoria durante la sesión; metadatos, perfiles e historial en la base local cifrada | El documento original no se copia; el historial se conserva hasta que el usuario lo borra | Presupuestos de tamaño, caracteres, profundidad ZIP y cancelación; base cifrada con SQLCipher 4; la UI recibe mensajes saneados por `UserFacingErrors` | `EncryptedStoreTests`, pruebas de extractores PDF/ZIP/EPUB/RTF y `UserFacingErrorsTests` |
| Clave SQLCipher | Windows: blob DPAPI del usuario (`lector.key`). Android: `SecureStorage` del Keystore | Mientras exista el almacén | Nunca se escribe junto a la base en claro ni en diagnósticos; no se reemplaza si la lectura falla | `SecureValueKeyProviderTests`, `DpapiStorageKeyProviderTests`, `EncryptedStoreTests` |
| Preferencias, perfiles e historial | Base SQLite/SQLCipher en el directorio privado de la app | Hasta que el usuario los borra o aparta la base | Cifrado en reposo, WAL y copias verificadas; recuperación explícita sin borrado automático | `EncryptedStoreTests`, `StorageRecoveryViewModelTests` |
| Audio temporal | Directorio temporal privado de la aplicación | Se elimina al terminar, cancelar o fallar la sesión | Nombres aleatorios, sin almacenamiento compartido; presupuesto de cola acotada | Pruebas de `SpeechPlaybackEngine` con salida de audio falsa |
| Diagnósticos | Log de depuración del host y, si el usuario lo activa, `diagnostics/` privada de la app | Cinco archivos de 1 MiB como máximo | Desactivado por defecto en Release; sin texto de documentos, claves ni rutas completas | `LocalFileDiagnosticsSinkTests` |

Amenazas consideradas y controles:

- **Robo del dispositivo con la app cerrada**: la base está cifrada y la clave
  está protegida por DPAPI o el Keystore; el riesgo residual aceptado es que un
  atacante con control del usuario desbloqueado pueda leer los datos, igual que
  la propia app.
- **Usuario de Windows distinto o permisos cambiados**: se informa como
  `AccessDenied` o `ProviderUnavailable`, sin destruir ni apartar archivos
  automáticamente.
- **Clave perdida o dañada**: nunca se sobrescribe en silencio; la única acción
  destructiva (apartar) exige confirmación y conserva los archivos originales.
- **Documentos hostiles** (ZIP bomba, PDF malformado, rutas internas
  sospechosas, extensiones falsas): presupuestos globales de bytes, caracteres,
  páginas, anidación y entradas; el código importado se analiza léxicamente y
  nunca se ejecuta.
- **Fuga por diagnósticos**: el sink local está desactivado por defecto, sanea
  rutas, secretos de conexión, tokens hexadecimales/Base64 y caracteres de control,
  y limita el tamaño de cada campo. La CLI escribe por defecto en `stderr` una línea
  breve redactada (con `[ruta]`/`[dato]`) y solo añade el detalle técnico de las
  excepciones si se activa expresamente `LECTOR_CLI_DIAGNOSTICO_DETALLADO`; los
  mensajes públicos de error pasan por `CliErrorPresenter` y nunca muestran rutas
  locales ni secretos.
- **Cadena de suministro**: lock files versionados (incluido `Lector.App`),
  acciones de CI fijadas por SHA, revisión de vulnerabilidades NuGet y versión
  del motor SQLite verificada por prueba.

Riesgos aceptados: no hay firma obligatoria de artefactos en este entorno (es
opcional y depende de un certificado externo), la validación en Android real y
visual de Windows está pendiente de hardware/sistema soportado, y las
limitaciones del análisis de código son las de un analizador léxico.

## Diagnóstico local opcional

- Se activa de forma explícita con la variable de entorno
  `LECTOR_DIAGNOSTICS=1` o creando el archivo `diagnostics.enabled` en el
  directorio de datos privado de la aplicación (`FileSystem.AppDataDirectory`).
  En Release está desactivado por defecto.
- Escribe líneas JSON en `<AppData>/diagnostics/lector-diagnostics.log` con
  fecha UTC, nivel, módulo, mensaje saneado, plataforma, versión y, si existe,
  tipo y mensaje saneado de la excepción.
- Rotación: como máximo cinco archivos de 1 MiB (`lector-diagnostics.log`,
  `lector-diagnostics.1.log` … `lector-diagnostics.4.log`); el más antiguo se
  descarta al rotar.
- Saneado: se eliminan caracteres de control, se sustituyen rutas de Windows,
  UNC y Unix por `[ruta]`, y secuencias hexadecimales/Base64 largas por `[dato]`;
  cada campo se trunca (500 caracteres el mensaje, 80 el módulo).
- Prohibido registrar texto de documentos, contenido de archivos, claves,
  contraseñas, tokens, datos de cuenta o audio. Un fallo del sink nunca
  interrumpe la operación en curso.
- La pantalla de recuperación permite copiar el diagnóstico saneado al
  portapapeles para compartirlo voluntariamente; no se envía nada por red.

## Informar de una vulnerabilidad

No publiques exploits, datos de usuario ni credenciales en un issue público.
Comunica el hallazgo de forma privada al responsable del repositorio (por
ejemplo, mediante un aviso privado de seguridad del alojamiento del proyecto) con:

1. versión o commit afectado y plataforma;
2. pasos mínimos de reproducción;
3. impacto observado y, si procede, propuesta de corrección.

No hay un plazo de respuesta garantizado por ser un proyecto local, pero todo
aviso se registra y se contrasta con el historial de `SECURITY_AUDIT.md`.

## Versiones soportadas

| Componente | Soporte |
|---|---|
| .NET SDK | 10.0.404 (fijado en `global.json`) |
| Windows | 10.0.19041 o superior (mínimo de app e instalador) |
| Android | API 21+ para compilar; validación en dispositivo real pendiente (R-10) |

## Dependencias y cadena de suministro

- Todos los proyectos versionan su `packages.lock.json` (incluido `Lector.App`
  para Android y Windows) y se restauran con `--locked-mode`. Antes de aceptar
  un cambio de dependencias hay que revisar el diff del lock file.
- Las acciones de GitHub se fijan por SHA (R-09 cerrado).
- La revisión de vulnerabilidades NuGet se hace con
  `scripts/comprobar-vulnerabilidades.ps1` (también se ejecuta en el job `net10`
  de CI). El script consulta todos los proyectos con lock file y falla si
  `dotnet list package --vulnerable --include-transitive` declara algún aviso.
  En los trabajos MAUI de CI, que solo restauran `Lector.App`, se invoca con
  `-IncludeApp -OnlyApp -AppFramework <tfm>`.

  ```powershell
  powershell -File scripts/comprobar-vulnerabilidades.ps1
  # Lector.App se consulta por cada TFM ya restaurado (los trabajos MAUI de CI
  # anaden -OnlyApp porque alli solo se restaura Lector.App):
  powershell -File scripts/comprobar-vulnerabilidades.ps1 -IncludeApp -AppFramework net10.0-android
  powershell -File scripts/comprobar-vulnerabilidades.ps1 -IncludeApp -AppFramework net10.0-windows10.0.19041.0
  ```

  El SCA de NuGet **no** inspecciona la versión de SQLite embebida en el binario
  nativo: esa versión se guarda con una prueba de regresión en
  `tests/Lector.Infrastructure.Tests`.

- La publicación Windows y la huella SHA-256 están en [`RELEASE.md`](RELEASE.md);
  la firma Authenticode es opcional y requiere un certificado del entorno de
  publicación (no se versiona ninguno).

## Historial de auditoría

El estado acumulativo de SAST, SCA, secretos, fuzzing y riesgos residuales está
en [`SECURITY_AUDIT.md`](SECURITY_AUDIT.md). Los informes fechados están en
[`docs/informes/`](docs/informes/). Antes de tocar entradas hostiles, persistencia
o audio, revisa ese historial y añade una prueba de regresión con nombre.
