# Cierre de R-11: SQLite3MC 2.8.0 y SQLite 3.54.1 (2026-12-23)

**Proyecto:** Lector Inteligente (`C:\Users\cordero\Desktop\proyecto de texto`)
**Tipo:** cierre documental y verificación del riesgo R-11 (motor SQLite nativo del almacén cifrado).
**Estado:** **R-11 cerrado** en código, pruebas y documentación vigente. R-10 (validación en Android real y evaluación perceptual) sigue pendiente.

---

## 1. Resumen

- El 2026-12-21 se documentó R-11: el almacén cifrado en reposo (R-06) usaba
  `SQLitePCLRaw.bundle_e_sqlcipher` 2.1.11, cuyo binario nativo embebe SQLite **3.39.2**,
  afectado por CVE-2025-6965 (corregida en 3.50.2).
- La migración en el árbol de trabajo sustituyó ese bundle por
  `SQLite3MC.PCLRaw.bundle` **2.8.0**, que embebe SQLite **3.54.1** y conserva el formato
  SQLCipher 4 y la clave cruda de 32 bytes: las bases existentes se abren sin migración.
- Esta pasada no cambia código de producto: ejecuta la verificación completa del árbol,
  alinea los documentos vigentes (que todavía describían R-11 como abierto) y registra el
  cierre. Los informes fechados del 2026-12-21 y del 2026-12-22 conservan su estado
  histórico.

## 2. Dependencia y evidencia

| Comprobación | Resultado |
|---|---|
| `Lector.Infrastructure.csproj` | `Microsoft.Data.Sqlite.Core` 10.0.15 + `SQLite3MC.PCLRaw.bundle` 2.8.0 (sin `SQLitePCLRaw.bundle_e_sqlcipher`) |
| `packages.lock.json` de Infrastructure | `SQLite3MC.PCLRaw.bundle`, `.lib` y `.provider` 2.8.0; `SQLitePCLRaw.core` 3.0.2; ningún `e_sqlcipher` |
| `sqlite3mc.dll` win-x64 de `SQLite3MC.PCLRaw.lib` 2.8.0 | cadena de versión **3.54.1** |
| `libsqlite3mc.so` Android `arm64`, `arm`, `x64` y `x86` del mismo paquete | cadena de versión **3.54.1** |
| CVE-2025-6965 | afecta a SQLite < 3.50.2; corregida en 3.50.2; 3.54.1 no está afectada |
| Paquete `SQLite3MC.PCLRaw.bundle` 2.8.0 | actualiza a SQLite3MC 2.8.0 y SQLite 3.54.1; incluye la corrección de colisión de símbolos con libsodium (GHSA-r3rv-3mw2-rv5c) |

El proveedor nativo lo aporta el bundle en lugar de `e_sqlite3`; los dos bundles no deben
convivir en el mismo proceso (`Lector.Infrastructure.csproj` lo documenta).

## 3. Compatibilidad de formato y contrato

- `LocalStore` fija `PRAGMA cipher = 'sqlcipher{legacy=4}';` antes de aplicar la clave con
  `PRAGMA key = "x'…'"` (clave cruda de 32 bytes). Es el mismo formato SQLCipher 4 que
  usaba el bundle 2.1.11: las bases cifradas existentes se abren sin migración de datos y
  la versión anterior de la aplicación puede abrir las nuevas.
- Las bases en claro siguen migrándose en la primera apertura: se cifran sobre una copia
  temporal con `PRAGMA rekey`, se verifica y se sustituye el original; las copias internas
  en claro se borran. La recuperación ante clave no coincidente (2026-12-22) no cambia.
- Dos pruebas nuevas en `tests/Lector.Infrastructure.Tests/EncryptedStoreTests.cs` fijan el
  contrato en cada ejecución de la suite (también en CI, que corre
  `Lector.Infrastructure.Tests`):
  - `NativeEngine_IsAtLeastTheVersionThatFixesCve2025_6965`: `SELECT sqlite_version()` del
    motor nativo cargado debe ser ≥ 3.50.2.
  - `EncryptedStore_UsesSqlCipherFourFormat`: `SELECT sqlite3mc_config('cipher')` debe ser
    `sqlcipher` y `PRAGMA legacy` debe ser `4`.
- La suite `EncryptedStoreTests` completa (13 pruebas, incluidas las dos guardas) se
  ejecutó el 2026-12-23: **13/13**.

## 4. Documentos alineados

- `SECURITY_AUDIT.md`: resumen ejecutivo, F-08, nota de la auditoría del 2026-12-19,
  riesgos residuales y nueva sección final de cierre.
- `docs/estado-de-etapas.md`: fila 10 de la tabla de fases, índice y nueva sección final.
- `docs/arquitectura/ADR-0001-stack-y-arquitectura.md`: actualización del almacén cifrado.
- `docs/cambios-aplicados.md`: entrada de la FASE 10.
- `README.md`: fechas y conteo vigente de verificación.
- `docs/informes/README.md`: alta de este informe.

No se reescribieron los informes fechados del 2026-12-19, 2026-12-21 ni 2026-12-22: son
instantáneas históricas.

## 5. Verificación (2026-12-23)

Ejecución de `scripts/verificar.ps1` (2026-12-23, completada el 2026-12-24 tras un
reinicio del entorno; el resto de integración se relanzó sobre los mismos binarios):

| Comprobación | Resultado |
|---|---|
| `dotnet --version` | 10.0.404 |
| Restauración `--locked-mode` (14 proyectos con lock) | ✅ todos |
| Compilaciones `-warnaserror` (Shared, Core, Infrastructure, Presentation, CLI) | ✅ 0 errores, 0 advertencias |
| `Lector.App` Windows Debug `-warnaserror` | ✅ 0 errores, 0 advertencias (3 min 35 s) |
| `Lector.App` Android Debug `-warnaserror` | ✅ 0 errores, 0 advertencias (17 min 24 s) |
| `Lector.Core.Tests` | ✅ 762/762 |
| `Lector.Infrastructure.Tests` | ✅ **213/213** (antes 211; +2 guardas de R-11) |
| `Lector.Cli.Tests` | ✅ 99/99 |
| `Lector.App.Tests` | ✅ 155/155 |
| `Lector.Integration.Core` (clase A) | ✅ 21/21 |
| Total suites rápidas + integración Core | ✅ **1250/1250** (antes 1248; +2, ninguna eliminada) |
| `Lector.Integration.Windows` (clase B, SAPI real) | ✅ 22/22 |
| `dotnet workload list` | ✅ `maui-android` y `maui-windows` 10.0.110 |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 (límites de UI, Presentation y CLI, pureza y grafo de referencias correctos) |

Nota de ejecución: la primera pasada se interrumpió por un reinicio del entorno y
`tests/Lector.Integration.Support/obj` quedó con archivos generados llenos de bytes NUL
(el problema conocido de este equipo). Se borraron `bin/` y `obj/` de los tres proyectos
de integración y se repitieron sus pruebas y los guards; el resto de resultados son de la
misma pasada del 2026-12-23. Los TRX quedan en `TestResults/`.

## 6. Riesgos residuales

- **R-11 cerrado.** El motor distribuido es SQLite 3.54.1 (posterior a 3.50.2) en Windows
  x64 y en las cuatro ABI Android.
- **SCA:** `dotnet list package --vulnerable` no inspecciona la versión de SQLite embebida
  en el binario nativo. La guarda unitaria de versión cubre el motor que carga la suite en
  Windows; los binarios Android se comprobaron por inspección de cadenas en este informe.
- **R-10 sigue abierto:** no hay dispositivo ni emulador Android en este equipo; la
  compilación MAUI y las pruebas de ViewModel cubren la app hasta ahí. La evaluación
  perceptual del audio también requiere escucha humana.
- Siguen vigentes los riesgos aceptados o no adoptados ya documentados en
  `SECURITY_AUDIT.md`: R-03 y R-04 (carreras de baja probabilidad, aceptadas), R-07 (traza
  de diagnóstico a `stderr`) y R-08 (timeout fijo de 30 min por lectura y heurística de voz
  «Online»; no adoptado).
