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
se puede descifrar.** Si la clave actual no corresponde al testigo HMAC de la
base, `LocalStore` lanza `StorageKeyMismatchException` sin mover ni borrar
archivos. La app muestra una pantalla de recuperación que solo aparta la base
(con sus WAL, diario, testigo y copias) a una carpeta hermana
`lector.db.keymismatch-<fecha>` si el usuario lo confirma; los archivos se
conservan para poder recuperarlos con la clave antigua.

Detalle técnico: [`DATABASE.md`](DATABASE.md).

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

- Los proyectos con lock file se restauran con `--locked-mode`; los archivos
  `packages.lock.json` se versionan. `Lector.App` queda fuera del lock porque las
  versiones de MAUI siguen al workload instalado (decisión documentada en
  `Directory.Build.props`); se fija la versión de `Microsoft.Maui.Controls` y del
  resto de paquetes en el `.csproj`.
- Las acciones de GitHub se fijan por SHA (R-09 cerrado).
- La revisión de vulnerabilidades NuGet se hace con
  `scripts/comprobar-vulnerabilidades.ps1` (también se ejecuta en el job `net10`
  de CI). El script consulta todos los proyectos con lock file y falla si
  `dotnet list package --vulnerable --include-transitive` declara algún aviso:

  ```powershell
  powershell -File scripts/comprobar-vulnerabilidades.ps1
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
