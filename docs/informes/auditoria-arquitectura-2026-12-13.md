# Auditoría de arquitectura y correcciones — 2026-12-13

**Alcance:** solución completa (`.sln`, `.csproj`, composition roots, contratos,
guards de capas, CI y documentación). **Método:** lectura directa del árbol y
verificación con compilación y pruebas reales; no se declara nada que no se haya
ejecutado.

## Resumen

La dirección de dependencias del núcleo era correcta, pero la capa de presentación
no existía como ensamblado: el ViewModel vivía en `Lector.App` y la suite de
pruebas lo compilaba enlazando su archivo fuente. Se extrajo `Lector.Presentation`
(net10.0), se eliminó el enlace de fuente, se cerró el localizador de servicios de
`App`, se alineó un contrato que había divergido de su implementación y se
unificó la versión de `System.Speech`. Los guards de capas, la solución, el CI y la
documentación se actualizaron con la nueva capa.

## Hallazgos y correcciones

| ID | Hallazgo | Gravedad | Corrección aplicada |
|---|---|---|---|
| ARQ-1 | La presentación no era un ensamblado: `MainViewModel` vivía en `Lector.App` y `tests/Lector.App.Tests` lo compilaba con `<Compile Include="..\..\src\Lector.App\ViewModels\MainViewModel.cs">`, duplicando los paquetes MAUI. Las pruebas no ejercitaban el mismo ensamblado que la app y la capa no tenía frontera verificable. | Alta | Nuevo `src/Lector.Presentation` (net10.0) con `MainViewModel`; `Lector.App` y `Lector.App.Tests` lo referencian por `ProjectReference`. Se eliminaron el enlace de fuente y los paquetes MAUI duplicados de las pruebas. |
| ARQ-2 | `App` recibía `IServiceProvider` y resolvía `AppShell` con `GetRequiredService`: localizador de servicios en la raíz de composición. | Media | `App` recibe `Func<AppShell>`; `MauiProgram` registra la factoría diferida. Se conserva la creación tardía (recursos de `App.xaml` ya cargados) sin exponer el contenedor. |
| ARQ-3 | `IVoiceCatalog.SelectAvailableAsync(voice, requireVerified, persist, ct)` y `VoiceManager.SelectAvailableAsync(voice, requireVerified, ct, persist)` tenían el orden de parámetros invertido; el adaptador lo compensaba con una llamada posicional y un comentario. Dos booleanos contiguos hacen fácil intercambiarlos. | Media | La implementación usa el mismo orden que el contrato; el adaptador delega sin reordenar. Se actualizó la llamada interna de `SelectDefaultAsync`. |
| ARQ-4 | `MainViewModel` usaba `ConfigureAwait(false)` en rutas que después actualizan propiedades enlazadas (`VoiceStatus`), dejando la afinidad de hilo de la UI a la red de seguridad de `OnPropertyChanged`. | Media | Se retiró `ConfigureAwait(false)` de las rutas de presentación; las continuaciones vuelven al contexto de UI. `PersistAsync` conserva el cambio de contexto porque no toca estado enlazado. |
| ARQ-5 | `Lector.Cli` referenciaba `System.Speech` 8.0.0 mientras `Lector.App` usaba 10.0.15 sobre el mismo TFM net10.0: dos ensamblados distintos para la misma API. | Baja | `Lector.Cli` usa `System.Speech` 10.0.15; `packages.lock.json` regenerado. |
| ARQ-6 | Solución, guards, CI y pruebas de límites no conocían la capa de presentación; el guard solo recorría `src/Lector.App`. | Media | `comprobar-capas.ps1` comprueba también `src/Lector.Presentation` y su grafo; `verificar.ps1` y CI restauran/compilan el proyecto; `LayerBoundariesTests` valida sus referencias; README y `ARQUITECTURA.md` actualizados. |

## Deuda restante (no tocada en esta pasada)

- `MainViewModel` sigue concentrando preferencias, voces, perfiles, reproducción,
  importación y presentación en ~1 100 líneas. Es un candidato a extraer
  colaboradores con estado propio, pero hacerlo a ciegas sin pruebas de UI
  aportaría más riesgo que beneficio inmediato. Queda documentado, no oculto.
- `MainPage.xaml.cs` conserva lógica de medición y anchos de la vista ancha. Es
  código de vista y no se modificó porque no hay dispositivo/emulador para
  validar el resultado visual.
- `tests/Lector.App.Tests` conserva el nombre aunque prueba
  `Lector.Presentation`; renombrarlo afecta a la solución, CI y documentación y
  no aporta comportamiento.

## Verificación

Ejecutado en este equipo el 2026-12-13 (SDK 10.0.404). Sin dispositivo ni emulador:
la compilación no sustituye la prueba de audio real.

| Comprobación | Resultado |
|---|---|
| `dotnet build` de `Lector.Presentation`, `Lector.Cli` y las cuatro suites con `-warnaserror` | ✅ 0 errores, 0 advertencias en los seis proyectos |
| `dotnet test` de las cuatro suites | ✅ 465 + 151 + 25 + 86 = **727/727** |
| `dotnet build src/Lector.App -f net10.0-windows10.0.19041.0 -warnaserror` | ✅ 0 errores, 0 advertencias |
| `dotnet build src/Lector.App -f net10.0-android -warnaserror` | ⚠️ El reintento del 2026-12-13 agotó 20 minutos en la fase de empaquetado sin emitir errores; no se declara re-verificado. Última compilación Android correcta registrada: 2026-12-11. |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0: capas de UI, presentación y CLI, y grafo de referencias |
| `dotnet restore --locked-mode` (9 proyectos con lock) | ✅ |

Android no se pudo cerrar en esta pasada por el tiempo de empaquetado, no por un
error de compilación: `Lector.App.dll` y todas las capas net10.0 se generaron antes
del timeout. Queda pendiente repetir esa compilación con más margen o en CI.

## Conclusión

La frontera que faltaba —presentación separada de la app MAUI y de los
adaptadores— ya existe como proyecto y está cubierta por los guards. La app sigue
siendo la única que compone adaptadores nativos y vistas; el ViewModel compila y
se prueba como el mismo ensamblado que usa la app.
