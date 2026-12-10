# Auditoría y reestructuración del sistema de voces (PROMPT 02)

**Fecha:** 2026-12-09
**Alcance:** `VoiceManager`, `VoiceCatalogAdapter`, `MainViewModel`, `MainPage.xaml`,
adaptadores nativos de voz y almacenamiento de preferencias.
**Validación:** pruebas automatizadas + compilación Windows y Android. Sin prueba de
audio en dispositivo (no hay hardware conectado).

## 1. Diagnóstico del sistema actual

- Descubrimiento: `VoiceManager.GetVoicesAsync` enumera los motores registrados
  (`ISpeechEngine`), deduplica por motor+voz y clasifica cada voz.
- Selección: `SelectAvailableAsync`/`SelectDefaultAsync` aplican la voz al motor y
  persisten `DefaultVoiceId`/`DefaultEngineId` en SQLite.
- Disponibilidad offline: no se declara por estar listada, sino tras sintetizar una
  muestra real (`ProbeText` = «hola») y validarla con `AudioProbe`; resultado cacheado
  con TTL (10 min éxito / 1 min audio inválido) y restauración del estado del motor.
- Aplicación de parámetros: la reproducción crea un `PlaybackRequest` con
  velocidad/volumen/tono; el motor los aplica por fragmento.
- Persistencia: claves JSON en la tabla `Settings` de SQLite; la UI las recupera al
  arrancar.
- Errores: eventos `ErrorOccurred` + `UserFacingErrors` (mensajes estables).
- Incompleto: los **perfiles** existían en `VoiceManager`/`LocalStore` pero no había
  contrato en Core, ni CRUD completo, ni UI, y `ApplyProfile()` solo guardaba el id.

## 2. Problemas encontrados

| # | Problema | Gravedad |
|---|---|---|
| V-01 | `ApplyProfile()` no aplicaba nada al motor: ni voz ni velocidad/tono/volumen | Alta |
| V-02 | `VoiceProfile` vivía en `Lector.Infrastructure.Storage`: la UI no podía usarlo sin violar las capas | Media |
| V-03 | No existía contrato de perfiles en Core (`IVoiceProfileStore`) | Media |
| V-04 | Sin eliminación ni duplicación de perfiles | Media |
| V-05 | Sin validación de perfiles (voz vacía, parámetros fuera de rango) | Media |
| V-06 | Un perfil activo borrado dejaba `ActiveProfileId` apuntando a la nada | Baja |
| V-07 | Volumen y tono no estaban expuestos: los perfiles no podían surtir efecto completo | Media |
| V-08 | La UI no permitía gestionar perfiles | Media |

## 3. Causas raíz

- **V-01:** `ApplyProfile` era una operación de persistencia (`SetSettings`), no de
  aplicación; además los parámetros numéricos viajan en el `PlaybackRequest`, no en el
  motor, así que el perfil debía llegar a la UI que construye la petición.
- **V-02/V-03:** el modelo de perfil nació en la capa de almacenamiento y nunca se
  promovió a un contrato compartido.
- **V-07:** `ReadingPreferences` solo transportaba la velocidad.

## 4. Arquitectura implementada

```
Lector.Shared  ── VoiceProfile (modelo de datos)
Lector.Core    ── IVoiceCatalog (descubrimiento/selección)
               └─ IVoiceProfileStore (perfiles: CRUD + aplicación)
Lector.Infrastructure ── VoiceManager : IVoiceProfileStore
                        VoiceCatalogAdapter : IVoiceCatalog, IVoiceProfileStore
Lector.App     ── MainViewModel consume ambos contratos; MauiProgram cablea
                  una única instancia del adaptador.
```

- `IVoiceProfileStore` se separa de `IVoiceCatalog` (segregación de interfaces).
- `ApplyProfileAsync` selecciona la voz en el motor real, fija velocidad, volumen y
  tono, y solo entonces persiste perfil activo y voz por defecto (todo o nada).
- La UI refleja lo aplicado: voz seleccionada, velocidad, volumen y tono.

## 5. Archivos modificados

- `src/Lector.Infrastructure/Storage/LocalStore.cs` (modelo movido, `DeleteProfile`)
- `src/Lector.Infrastructure/Voice/VoiceManager.cs` (contrato, validación, CRUD, aplicación real)
- `src/Lector.Infrastructure/Adapters/VoiceCatalogAdapter.cs` (delega también perfiles)
- `src/Lector.Infrastructure/Composition/LectorComposition.cs` (tipo concreto del adaptador)
- `src/Lector.Core/Reading/ReadingRequestFactory.cs` (volumen/tono en la petición)
- `src/Lector.App/MauiProgram.cs` (registro de `IVoiceProfileStore`)
- `src/Lector.App/ViewModels/MainViewModel.cs` (perfiles, volumen/tono, comandos)
- `src/Lector.App/Views/MainPage.xaml` (tarjeta de perfiles y sliders)
- `tests/Lector.Infrastructure.Tests/InfrastructureTests.cs`
- `tests/Lector.Core.Tests/ReadingRequestFactoryTests.cs`

## 6. Archivos nuevos

- `src/Lector.Shared/Models/VoiceProfile.cs`
- `src/Lector.Core/Abstractions/VoiceProfileStore.cs`
- `docs/multiplataforma-voces.md`
- `docs/informes/auditoria-sistema-voces-2026-12-09.md` (este informe)

## 7. Proveedores TTS compatibles

- Windows: voces instaladas vía `Windows.Media.SpeechSynthesis` (App) y SAPI 5 (consola).
- Android: motor TTS del sistema vía `Android.Speech.Tts.TextToSpeech`, incluidos
  motores de terceros instalados.
- Extensión: cualquier proveedor que implemente `ISpeechEngine` y se registre con
  `RegisterEngine`/`RegisterEngines`.

## 8. Formatos de voces admitidos

No hay importación de archivos de voz: no existe un formato portable estándar y los
paquetes de voz los gestiona el sistema operativo. Se admiten las voces ya instaladas
en el sistema (ver `docs/multiplataforma-voces.md`). Los modelos TTS locales
(Piper, eSpeak…) no están implementados.

## 9. Estado de funcionamiento offline

- Una voz solo se marca offline tras síntesis real válida, nunca por aparecer en el
  catálogo.
- Las voces que declaran requerir red se excluyen de la selección offline.
- Perfiles y preferencias se persisten localmente y sobreviven al reinicio (probado).

## 10. Pruebas ejecutadas y resultados

| Comprobación | Resultado |
|---|---|
| `Lector.Core.Tests` | ✅ 426/426 |
| `Lector.Infrastructure.Tests` | ✅ 135/135 |
| `Lector.Cli.Tests` | ✅ 23/23 |
| **Total** | ✅ **584/584** |
| `Lector.App` Windows `-warnaserror` | ✅ 0 errores, 0 advertencias |
| `Lector.App` Android `-warnaserror` | ✅ 0 errores, 0 advertencias |

Pruebas nuevas destacadas: aplicación real del perfil al motor (voz y parámetros),
rechazo de perfiles inválidos, motor ausente sin persistir, borrado del perfil activo,
duplicación con Id independiente, persistencia tras reabrir el almacén, y propagación
de volumen/tono a la petición de reproducción.

## 11. Funcionalidades pendientes

- Escuchar una muestra de voz desde la UI (requiere reproducir una síntesis corta).
- Filtro de voces por idioma en la interfaz.
- Prueba en dispositivo de la tarjeta de perfiles y de los sliders.
- Pruebas unitarias de `MainViewModel` (el proyecto `Lector.App.Tests` corresponde al PROMPT 04).

## 12. Limitaciones específicas de Android y Windows

Detalladas en `docs/multiplataforma-voces.md`: voces Android que pueden exigir red,
ausencia de tono en SAPI 5, síntesis a archivo en Android frente a stream en memoria
en Windows y latencias de preparación distintas. No se declara equivalencia de
experiencia entre plataformas sin medición en hardware.
