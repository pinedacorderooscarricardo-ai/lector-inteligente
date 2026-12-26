# Corrección de la auditoría técnica (2026-12-26)

**Proyecto:** Lector Inteligente (`C:\Users\cordero\Desktop\proyecto de texto`)
**Tipo:** aplicación incremental del plan de corrección de la auditoría técnica.
**Estado:** correcciones P1 (CI/SCA) y P2/P3 de código aplicadas y probadas en lo que
permite este entorno; las validaciones que exigen dispositivo Android real o Windows
10 build 19041+ siguen pendientes y no se declaran aprobadas.

---

## 1. Alcance y reglas

- Se conserva la arquitectura por capas existente y el árbol de trabajo con cambios
  locales previos; no se creó `Lector.Application` ni se reescribieron componentes.
- Se siguió el orden del plan: CI y análisis de dependencias; timeout de la CLI;
  liberación de conexiones SQLite; revisión del ciclo de vida; voces y diagnósticos;
  empaquetado; y verificación final.
- La refactorización gradual de `Lector.Core` (sección 11 del plan) no se inició: su
  propia regla exige CI y validaciones de plataforma en verde, y estas últimas están
  bloqueadas por falta de hardware/sistema compatible.

## 2. Cambios aplicados

### 2.1 P1 — CI MAUI con el mismo framework y SCA de dependencias

- `.github/workflows/ci.yml`: los trabajos `maui-windows` y `maui-android` usan
  `AppTargetFramework` tanto en `dotnet restore --locked-mode` como en
  `dotnet build --no-restore` (`net10.0-windows10.0.19041.0` y `net10.0-android`).
- `scripts/comprobar-vulnerabilidades.ps1`: admite `-IncludeApp` con `-AppFramework`
  obligatorio; reutiliza una única función de consulta JSON
  (`dotnet list package --vulnerable --include-transitive --no-restore --format json`),
  falla si el comando devuelve error, si el JSON no se interpreta, si faltan proyectos
  o si hay vulnerabilidades, y resuelve `dotnet` en Windows y Linux.
- CI ejecuta el escaneo de `Lector.App` en cada trabajo MAUI después de la restauración
  bloqueada y antes de compilar, con el framework correspondiente. Esos trabajos solo
  restauran la app, así que usan `-OnlyApp` para no intentar consultar los catorce
  proyectos con lock file que no tienen assets en ese job.

### 2.2 P2 — Timeout de la CLI

- `PlaybackSession` usa un límite total de 30 minutos desde el inicio de la lectura
  (también si queda pausada). Se configura con `LECTOR_CLI_TIMEOUT_MINUTES` en minutos
  decimales positivos (cultura invariante); vacío usa 30, y un valor inválido, cero,
  negativo o desbordado lanza `ArgumentOutOfRangeException` al iniciar.
- La sesión distingue el motivo real con `PlaybackResult` y
  `PlaybackCompletionReason`: `Completed`, `Idle`, `Cancelled`, `StoppedByUser`,
  `TimedOut` y `Failed`. `CliPlaybackService` y `CliReadingService` propagan el
  resultado; `leer`/`archivo` no interactivos devuelven código `1` solo cuando la
  lectura se detuvo por tiempo máximo, sin imprimir `[lectura terminada]`. En modo
  interactivo se muestra `[lectura detenida: se superó el tiempo máximo]` y la consola
  sigue admitiendo comandos.
- El evento `StatusChanged` se desuscribe siempre al terminar la espera.

### 2.3 P2 — Liberación de conexiones SQLite

- `StorageConnectionFactory.OpenConnection()` envuelve apertura, aplicación de clave y
  PRAGMA en un `try`/`catch` que ejecuta `connection.Dispose()` y relanza con `throw;`
  si falla la inicialización.
- Pruebas nuevas en `tests/Lector.Infrastructure.Tests/StorageConnectionFactoryTests.cs`
  y regresión de integridad de preferencias e historial en `AdapterTests.cs`.

### 2.4 P2 — Revisión del vaciado de preferencias al suspender/cerrar

- Se revisó `src/Lector.App/App.xaml.cs`: mantiene la espera acotada de 5 s en
  `OnSleep` y `FlushTimeout` (35 s) al cerrar, y observa con `ContinueWith` los fallos
  tardíos de la tarea abandonada. No se eliminó ni sustituyó la estrategia.
- Medición con el adaptador real sobre SQLite en un arnés temporal (20 repeticiones):
  - `SetAsync` + `FlushAsync` normal: mínimo 19,4 ms, mediana 69,0 ms, máximo 137,5 ms.
  - `FlushAsync` sin escrituras pendientes: máximo 0,07 ms.
  - Con la base bloqueada 2 s: el volcado termina en 2134 ms.
  - Con la base bloqueada 6 s y espera de 5 s (tipo `OnSleep`): `Wait(5 s)` devuelve
    `false` a los 4996 ms (no bloquea la UI más de lo acotado) y el volcado completa a
    los 6181 ms, quedando observado por la continuación de fallos.
- Prueba nueva `PreferencesStoreAdapter_FlushThenReopen_PreservesPreferencesAndHistory`:
  escrituras encoladas sin espera + historial → `FlushAsync` → reapertura conserva
  preferencias e historial.
- Limitación: no se pudo medir el bloqueo visible de UI ni el ciclo de vida real en
  Android/Windows soportado por no haber dispositivo/emulador autorizado ni sistema
  >= 19041.

### 2.5 P3 — Clasificación de voces locales/online

- `SpeechVoice.NameIndicatesOnline` (bool? opcional) representa solo la pista inferida
  del nombre; no certifica que una voz sea local.
- `VoiceCatalogReader` excluye de offline si `RequiresInternet == true`,
  `NameIndicatesOnline == true` o el motor requiere Internet;
  `VoiceVerificationService` omite la prueba solo en esos casos y la etiqueta
  `VerifiedOffline` sigue exigiendo una síntesis de prueba válida en el dispositivo.
- Adaptadores SAPI/WinRT (`WindowsSpeechSynthesizer`, `SapiSpeechEngine`) usan la pista
  de nombre sin `RequiresInternet` falso ni sufijos `[nube]`/`[local]` en el nombre
  mostrado por la CLI.
- Pruebas nuevas en `tests/Lector.Infrastructure.Tests/InfrastructureTests.cs`:
  pista online excluye sin probar; sin pista exige síntesis correcta para offline; una
  prueba de síntesis fallida nunca marca offline.

### 2.6 P3 — Diagnósticos y errores públicos

- `LocalFileDiagnosticsSink.Sanitize` se expuso como `Redact`/`RedactLines`; redacta
  rutas Windows/UNC/Unix (`[ruta]`), secretos de conexión, hexadecimal/Base64 largos
  (`[dato]`) y caracteres de control, conservando saltos solo en el detalle.
- `ConsoleDiagnosticsSink` escribe por defecto una línea breve en `stderr` con
  categoría/mensaje redactados y solo el tipo de la excepción. El detalle completo
  (pila e inner exceptions, también redactado) se añade únicamente si
  `LECTOR_CLI_DIAGNOSTICO_DETALLADO` tiene un valor afirmativo explícito (`1`, `true`,
  `yes`, `si`/`sí`).
- `CliErrorPresenter` normaliza los mensajes públicos a una línea y redacta rutas,
  secretos y control; `Program.cs` hace lo mismo en su captura final. No se registra
  texto de documentos, claves ni cadenas de conexión.
- Pruebas nuevas `ConsoleDiagnosticsSinkTests` y `CliErrorPresenterTests` verifican que
  la salida normal omite rutas/secretos/detalle y que el modo detallado conserva la
  información técnica necesaria para depurar.

### 2.7 P3 — Paquete fuente limpio

- `scripts/empaquetar.ps1` usa una lista positiva de contenido, staging temporal,
  exclusiones de `.git`/`bin`/`obj`/`TestResults`/artefactos binarios y verificación de
  secretos por patrones. Se ejecutó y sus resultados se registran en la sección 4.

### 2.8 Ajuste de límites de capas

- `SecureValueKeyProvider` (lógica pura de clave sobre `ISecureValueStore`) se movió de
  Infrastructure a `src/Lector.Core/Storage/` con namespace `Lector.Core.Storage`, y su
  prueba a `tests/Lector.Core.Tests/`. Así `SecureStorageKeyProvider` en
  `Lector.App/Platform` vuelve a depender solo de Core/Shared y
  `scripts/comprobar-capas.ps1` termina con código 0.

## 3. Validación pendiente/bloqueada (no declarada aprobada)

- **Android real:** sin dispositivo/emulador autorizado (`adb` sin dispositivo usable).
  Quedan pendientes TTS nativo, audio continuo, pausas, cambio de voz, modo sin
  conexión, memoria, vida útil y las métricas `TimeToFirstFragment`,
  `MaxInterFragmentGap`, `AverageInterFragmentGap` y `StopResponseTime`.
- **Windows real:** este equipo es Windows 10 build 17763, inferior al mínimo
  10.0.19041; la interfaz MAUI no se pinta (limitación reproducida con plantilla
  oficial). Falta validar visualmente la app y ejecutar instalación nueva/actualización
  con el instalador; Inno Setup (`ISCC.exe`) no está instalado.
- **Comportamiento con red desconectada:** no se pudo verificar en dispositivo.
- **Ejecución de GitHub Actions:** los cambios de CI se validaron localmente en sus
  comandos equivalentes; no se ejecutó el flujo real en GitHub desde este entorno.

## 4. Verificación final

<!-- VERIFICACION_PENDIENTE -->
