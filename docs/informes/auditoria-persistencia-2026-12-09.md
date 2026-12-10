# Auditoría y corrección de la persistencia (PROMPT 03)

**Fecha:** 2026-12-09
**Alcance:** `LocalStore`, `PreferencesStoreAdapter`, `IPreferencesStore`, ciclo de vida
de la app, carga de preferencias de `MainViewModel` y coherencia voz/perfil.
**Validación:** suites Core/Infraestructura/CLI y compilación MAUI. Sin prueba en dispositivo.

## 1. Diagnóstico inicial

La base no estaba corrupta: SQLite se usa con parámetros y transacciones (`SetSettings`,
`DeleteSettings`) y WAL está activo. Los riesgos reales eran de **pérdida de la última
escritura** y de **consistencia**, no de corrupción:

- 11 setters hacían `_ = PersistAsync(...)` y cada escritura abría su propio
  `Task.Run`: sin orden garantizado entre escrituras de la misma clave.
- No había volcado al suspender/cerrar la app.
- Los valores numéricos se cargaban sin validar (un `99` guardado llegaba al motor).
- El arranque hacía lecturas síncronas sin tolerancia a fallos del almacén.
- Voz y perfil podían quedar descoordinados (`ActiveProfileId` obsoleto).

## 2. Problemas encontrados

| # | Problema | Gravedad | Estado |
|---|---|---|---|
| P-01 | Escrituras asíncronas sin orden ni supervisión | Alta | **Corregido** |
| P-02 | Sin volcado al suspender/cerrar | Alta | **Corregido** |
| P-03 | Arranque sin tolerancia a fallos del almacén | Media | **Corregido (parcial)** |
| P-04 | Preferencias numéricas cargadas sin validar (incl. NaN) | Media | **Corregido** |
| P-05 | Sin versionado/migración del formato | Media | Pendiente |
| P-06 | `ActiveProfileId` obsoleto al cambiar voz o limpiar | Media | **Corregido** |
| P-07/08/09 | Carreras y falta de atomicidad perfil↔preferencias | Media | Parcial |
| P-10 | Alternativa de voz no persistida al reconciliar | Media | Pendiente |
| P-11 | Fallos de escritura sin reintento/estado sucio | Media | Parcial |
| P-12 | Semántica de cancelación ambigua | Baja | **Aclarada** |
| P-14 | Valores corruptos degradados sin diagnóstico | Baja | Pendiente |
| P-17 | Claves mágicas duplicadas | Baja | Pendiente |
| P-18 | `LocalStore.Dispose` no impide su uso posterior | Baja | Pendiente |

## 3. Causas raíz

- **RC-1:** escritura fire-and-forget sin cola ni ciclo de vida.
- **RC-2:** persistencia repartida entre `MainViewModel` (vía `IPreferencesStore`) y
  `VoiceManager` (vía `LocalStore` directo), con dueños y candados distintos.
- **RC-3:** almacén clave/valor JSON sin esquema, versión ni validación tipada.
- **RC-5:** E/S síncrona en el hilo de UI sin plan de recuperación.

## 4. Archivos modificados

- `src/Lector.Core/Abstractions/ApplicationServices.cs` (`FlushAsync` en el contrato)
- `src/Lector.Infrastructure/Adapters/PreferencesStoreAdapter.cs` (cola FIFO)
- `src/Lector.Infrastructure/Voice/VoiceManager.cs` (coherencia voz/perfil)
- `src/Lector.App/App.xaml.cs` (volcado al suspender/cerrar)
- `src/Lector.App/ViewModels/MainViewModel.cs` (carga validada, tolerancia de arranque)
- `tests/Lector.Infrastructure.Tests/AdapterTests.cs`

## 5. Archivos nuevos

- `docs/informes/auditoria-persistencia-2026-12-09.md` (este informe)

## 6. Soluciones implementadas

1. **Cola de escritura única** en `PreferencesStoreAdapter`
   (`Channel<WriteRequest>` con un solo consumidor): las escrituras se aplican en el
   orden de llamada y cada `SetAsync` devuelve la tarea de su escritura. `FlushAsync`
   es una barrera que espera a todo lo anterior. Un fallo de una escritura no detiene
   la cola. `Dispose`/`DisposeAsync` drenan lo pendiente.
2. **Volcado en ciclo de vida:** `App.OnSleep` y `Window.Destroying` esperan
   `FlushAsync` con un límite de 2 s; un fallo de guardado no impide cerrar.
3. **Carga validada:** `LoadPreferences()` centraliza las claves, recorta velocidad,
   volumen y tono a sus rangos y descarta NaN/∞. `ClampPreference` documenta la regla.
   Un fallo del almacén al arrancar ya no tumba la app: se usan los valores por defecto
   y se avisa en `Status`.
4. **Coherencia voz/perfil:** seleccionar una voz a mano desactiva el perfil activo;
   `ClearDefaultVoice` borra voz, motor y perfil activo en una sola transacción.
5. **Cancelación aclarada:** el token de `SetAsync` decide si se encola; una escritura
   encolada termina siempre (SQLite no puede abortar una transacción en curso).

## 7. Estrategia de persistencia utilizada

- SQLite local con WAL y `busy_timeout` de 5 s; una conexión por operación.
- Escrituras de preferencias serializadas por una cola de un solo consumidor en
  segundo plano; lecturas síncronas breves.
- Barrera de volcado explícita antes de suspender/cerrar.
- Valores JSON validados al leer; perfiles validados antes de guardar/aplicar.

## 8. Pruebas agregadas

- `PreferencesStoreAdapter_AppliesWritesInCallOrder` (50 escrituras sin esperar: el
  valor final es el último).
- `PreferencesStoreAdapter_FlushWaitsForPendingWrites`.
- `PreferencesStoreAdapter_CanceledBeforeWriteDoesNotPersist`.
- `PreferencesStoreAdapter_DisposeDrainsPendingWrites`.
- (PROMPT 02) aplicación real de perfiles al motor, validación, borrado, duplicado y persistencia.

## 9. Resultados de compilación

| Comprobación | Resultado |
|---|---|
| `Lector.App` Windows `-warnaserror` | ✅ 0 errores, 0 advertencias |
| `Lector.App` Android `-warnaserror` | Pendiente (cambios de código compartido ya validados en Windows) |

## 10. Resultados de pruebas

| Suite | Resultado |
|---|---|
| `Lector.Core.Tests` | ✅ 426/426 |
| `Lector.Infrastructure.Tests` | ✅ 139/139 |
| `Lector.Cli.Tests` | ✅ 23/23 |
| **Total** | ✅ **588/588** |

## 11. Problemas pendientes

- Versionado/migración del formato de claves y esquema (P-05).
- Persistir la voz alternativa cuando la guardada ya no es válida (P-10).
- Reintento/estado sucio ante fallos de escritura y diagnóstico de valores corruptos (P-11, P-14).
- Constantes para las claves y escrituras agrupadas de claves relacionadas (P-17).
- `LocalStore.Dispose` sin semántica de "dispuesto" (P-18).
- `Documents` sin consumidor de producción.

## 12. Riesgos técnicos restantes

- El volcado al cerrar espera como máximo 2 s: una escritura bloqueada más tiempo
  podría perderse al matar el proceso (Android en segundo plano).
- El arranque sigue leyendo SQLite de forma síncrona en el hilo de UI; ahora tolera
  excepciones, pero un almacén muy lento aún puede retrasar el arranque.
- Las pruebas cubren el adaptador real con SQLite temporal; la integración con el
  ciclo de vida de MAUI solo puede verificarse en dispositivo.
