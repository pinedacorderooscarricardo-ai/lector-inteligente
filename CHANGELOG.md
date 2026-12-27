# Changelog

Todos los cambios notables se documentan aquí. El formato sigue
[Keep a Changelog](https://keepachangelog.com/es-ES/1.1.0/) y el proyecto usa
fechas UTC en formato ISO.

## [Unreleased]

### Seguridad

- Recuperación explícita cuando la clave del almacén no coincide: se lanza
  `StorageKeyMismatchException` sin tocar archivos y la app ofrece apartar la
  base (con testigo y copias) a `lector.db.keymismatch-<fecha>` sin borrarla.
  Nuevo contrato `IStorageRecovery`, `LocalStoreRecovery`, pantalla de
  recuperación y pruebas de regresión (2026-12-22).
- Motor nativo del almacén actualizado a SQLite3MC 2.8.0 (SQLite 3.54.1),
  cerrando R-11 y la CVE-2025-6965 del antiguo `e_sqlcipher` 3.39.2.
- Requisito mínimo del instalador alineado con la app: `MinVersion=10.0.19041`
  (antes 10.0.17763).
- Fallos de clave normalizados con `StorageKeyAccessException` y
  `StorageKeyFailureKind` (`MalformedKey`, `KeyMismatch`, `AccessDenied`,
  `TemporarilyUnavailable`, `ProviderUnavailable`): solo los dos primeros son
  recuperables apartando el almacén; permisos, indisponibilidad temporal o fallo
  del proveedor ofrecen reintentar o salir sin tocar archivos. La pantalla de
  recuperación muestra un diagnóstico saneado copiable al portapapeles.
- Diagnóstico local opcional en Release (`LECTOR_DIAGNOSTICS=1` o archivo
  `diagnostics.enabled` en el directorio privado de la app): líneas JSON con
  rotación de cinco archivos de 1 MiB y saneado de rutas y tokens; nunca
  registra texto de documentos ni claves.

### Corregido

- CI: los trabajos `maui-windows` y `maui-android` restauran en modo bloqueado con el
  mismo `AppTargetFramework` que compilan; el análisis de vulnerabilidades NuGet incluye
  `Lector.App` por framework (`-IncludeApp -AppFramework`) y falla ante error del
  escáner o JSON inválido.
- CLI: el tiempo máximo de lectura (30 min por defecto, configurable con
  `LECTOR_CLI_TIMEOUT_MINUTES`) se distingue de finalización, cancelación o parada
  manual; en modo no interactivo devuelve código `1` y no imprime `[lectura terminada]`.
- `StorageConnectionFactory` libera la conexión SQLite si falla la apertura, la clave o
  los PRAGMA.
- Voces: el nombre «Online» de SAPI es solo una pista para excluir del modo offline;
  la etiqueta de voz local verificada sigue exigiendo una síntesis de prueba real.
- Diagnósticos CLI: salida breve redactada por defecto y detalle técnico solo con
  `LECTOR_CLI_DIAGNOSTICO_DETALLADO`; los errores públicos también redactan rutas y
  secretos.
- La app Windows arranca sin Windows App Runtime ni `DOTNET_ROOT` en la
  publicación: `WindowsAppSDKSelfContained=true` para el TFM de Windows.
- Comando de publicación del instalador sin `-r win-x64` global (rompía la
  restauración del TFM de Android).
- El cifrado de una base en claro trabaja sobre copia temporal verificada en
  SQLCipher 4 y conserva los datos si falla.

### Cambiado

- `PdfTextExtractor`, `RtfTextExtractor` y `StatementNarrator` divididos en
  fachada y colaboradores internos por responsabilidad (`Documents/Pdf/`,
  `RtfScanner`/`RtfCodePages`/`RtfTextNormalizer`, `CodeAnalysis/Narration/`)
  sin cambiar sus firmas ni las pruebas; ADR-0005 (2026-12-25).
- `LocalStore` dividido en fachada y colaboradores internos
  (`Database/`, `Security/`, `Repositories/`) sin cambiar su contrato público.
- `SecureValueKeyProvider` movido a `Lector.Core/Storage/` para que el adaptador de
  plataforma de la app no dependa de Infrastructure.
- Nueva documentación raíz: `ARCHITECTURE.md`, `SECURITY.md`, `TESTING.md`,
  `RELEASE.md`, `DATABASE.md`, `CHANGELOG.md`; ADR-0004.
- `scripts/publicar-windows.ps1` genera la publicación, el instalador opcional,
  la firma Authenticode opcional y la huella SHA-256 del artefacto.
- Nuevo `scripts/comprobar-vulnerabilidades.ps1` para el SCA NuGet de los
  proyectos con lock file, integrado en CI y en `scripts/verificar.ps1`.
- `scripts/empaquetar.ps1` usa una lista positiva de contenido fuente en una
  carpeta temporal de staging, excluye `.git`, `.vs`, `bin`, `obj`,
  `TestResults`, `tests/artifacts`, logs y binarios, y verifica el contenido del
  ZIP antes de entregarlo.
- `Lector.App` tiene `packages.lock.json` para sus TFM Android y Windows; CI y
  `scripts/verificar.ps1` lo restauran con `--locked-mode`.
- `TestResults/LEEME-HISTORICO.txt` separa los TRX recientes de la raíz de los
  históricos movidos a `TestResults/historico-2026-12-06/`.

### Añadido

- `scripts/crear-keystore-android.ps1`: genera el keystore PKCS12 de firma de
  releases Android (RSA 4096, validez de 30 años) pidiendo la contraseña por
  consola en SecureString sin persistirla, y se niega a sobrescribir un
  keystore existente salvo `-Force` (2026-12-26).
- `scripts/publicar-android.ps1`: publica y firma `Lector.App` para
  `net10.0-android` con restauración en modo bloqueado (APK y/o AAB con
  `AndroidPackageFormats`), verifica la firma de forma independiente
  (`apksigner verify` / `jarsigner -verify`) y copia a la raíz
  `LectorInteligente-android.apk`/`.aab` con huella SHA-256 (2026-12-26).
- Pruebas de recuperación de clave en infraestructura y presentación; prueba de
  que la clave inválida no crea cuarentena.
- Pruebas de `StorageKeyEncoding`, `SecureValueKeyProvider` (clave válida,
  ausente, malformada, permisos, indisponibilidad y proveedor caído) y
  `LocalFileDiagnosticsSink` (rotación, saneado y ausencia de contenido privado).
- `SECURITY.md`: inventario de datos, modelo de amenazas, controles con pruebas
  representativas y política del diagnóstico local.

## [1.0.0] - 2026-12-23

Primera versión funcional completa del lector offline (Android y Windows) con
procesamiento lingüístico, lectura de código, sistema de voces, reproducción
continua y almacén local cifrado. El detalle histórico de etapas está en
`docs/estado-de-etapas.md` y los informes fechados en `docs/informes/`.
