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

### Corregido

- La app Windows arranca sin Windows App Runtime ni `DOTNET_ROOT` en la
  publicación: `WindowsAppSDKSelfContained=true` para el TFM de Windows.
- Comando de publicación del instalador sin `-r win-x64` global (rompía la
  restauración del TFM de Android).
- El cifrado de una base en claro trabaja sobre copia temporal verificada en
  SQLCipher 4 y conserva los datos si falla.

### Cambiado

- `LocalStore` dividido en fachada y colaboradores internos
  (`Database/`, `Security/`, `Repositories/`) sin cambiar su contrato público.
- Nueva documentación raíz: `ARCHITECTURE.md`, `SECURITY.md`, `TESTING.md`,
  `RELEASE.md`, `DATABASE.md`, `CHANGELOG.md`; ADR-0004.
- Nuevo `scripts/publicar-windows.ps1` para publicación, instalador opcional,
  firma Authenticode opcional y huella SHA-256 del artefacto.
- Nuevo `scripts/comprobar-vulnerabilidades.ps1` para el SCA NuGet de los
  proyectos con lock file, integrado en CI y en `scripts/verificar.ps1`.

### Añadido

- Pruebas de recuperación de clave en infraestructura y presentación; prueba de
  que la clave inválida no crea cuarentena.

## [1.0.0] - 2026-12-23

Primera versión funcional completa del lector offline (Android y Windows) con
procesamiento lingüístico, lectura de código, sistema de voces, reproducción
continua y almacén local cifrado. El detalle histórico de etapas está en
`docs/estado-de-etapas.md` y los informes fechados en `docs/informes/`.
