# Diseño de interfaz — Lector Inteligente (borrador v1)

> Propuesta para revisar y confirmar. Fecha: 2026-11-28.
> Estado: **borrador histórico**; la interfaz se implementó y luego se rediseñó (ver
> actualizaciones).
>
> **Actualización 2026-12-07:** la app MAUI ya compila para Android y Windows con
> 0 advertencias (`-warnaserror`); las afirmaciones de «no se puede compilar» de este
> borrador son históricas. La prueba visual y de audio en dispositivo sigue pendiente.
>
> **Actualización 2026-12-20 (estado real):** la Fase A de este borrador se implementó y
> después la interfaz se rediseñó dos veces: el 2026-12-11 (rojo/dorado, siguiendo la
> imagen de referencia) y el 2026-12-15 (rediseño minimalista azul sobre grises azulados,
> commit `297e42a`), que es el vigente. La app actual tiene cinco rutas en `AppShell`
> (Leer, Voces, Código, Configuración, Historial) con sus páginas en `Views/`, plantillas
> compartidas en `Resources/Styles/Templates.xaml`, tema claro/oscuro
> (`AppThemeHelper`) y compila para Android y Windows con `-warnaserror` (Windows
> Release re-verificado el 2026-12-20). La paleta de la §3, la maqueta de la §4 y las
> cifras de pruebas de este documento quedan como propuesta e instantáneas históricas;
> el estado vigente está en `docs/estado-de-etapas.md` y
> `docs/arquitectura/pruebas.md`.

## 1. Revisión del proyecto

**Qué es:** aplicación .NET MAUI (Android + Windows) que lee texto y código en voz alta,
100 % sin conexión. El núcleo (`Lector.Core`) y la infraestructura están verificados
(compilación sin errores; 230 + 46 + 14 pruebas, instantánea del 2026-11-28). Cuando se
escribió este borrador la app MAUI no se podía compilar aquí porque faltaban los
workloads `maui`/`android` y el JDK; hoy compila para Android y Windows con
`-warnaserror` (ver la actualización del encabezado y `estado-de-etapas.md`).

**UI actual (`src/Lector.App`):**

- `App.xaml`: solo dos colores en línea: primario `#2E5C6E` (azul oscuro) y fondo `#F7F7F7` (gris).
- `AppShell.xaml`: una sola ruta (`inicio`); barra de navegación por defecto.
- `Views/MainPage.xaml`: un único `ScrollView` con ~78 líneas: editor, botones
  Pegar/Importar, cuatro bloques de ajustes (modo código, símbolos, emojis, números,
  voz, idioma, velocidad), botones Leer/Pausar/Reanudar/Detener, barra de progreso y estado.
- `ViewModels/MainViewModel.cs`: expone comandos y propiedades; toda la lógica ya está
  implementada y marshaleada a `MainThread`.

### Hallazgos de usabilidad

| Hallazgo | Impacto |
|---|---|
| Todos los controles comparten el mismo peso visual | No se distingue la acción principal (Leer) de los ajustes opcionales. |
| Ajustes avanzados siempre visibles dentro de un scroll largo | La pantalla de inicio se siente densa; hay que desplazarse mucho para llegar a "Leer". |
| Pausar/Reanudar/Detener siempre presentes | Botones inactivos la mayor parte del tiempo; solo se deshabilitan, sin explicación. |
| Selector de voz con etiquetas técnicas (`PlugIn · Windows · local`) | Información útil, pero mezclada en el control y difícil de leer. |
| Paleta fría y gris, sin estilos reutilizables | Aspecto utilitario; cambiar un color obliga a editar cada control. |
| Sin estados visuales propios (foco, error, progreso) | El feedback depende casi solo de texto pequeño en gris. |
| Sin fuentes ni iconos propios | Se pueden usar glifos del sistema para no añadir dependencias (importante: la app es offline). |

## 2. Principios de la nueva interfaz

1. **Una acción principal por pantalla**: reproducir. Todo lo demás es secundario.
2. **Capas de complejidad**: lo esencial arriba; los ajustes avanzados, plegados y agrupados.
3. **Pastel con contraste**: fondos suaves, pero texto oscuro y botones saturados para leer bien.
4. **Fácil de tocar**: objetivos mínimos de 44 × 44 pp, etiquetas siempre visibles junto a los iconos.
5. **Feedback claro**: estado legible ("Listo", "Preparando…", "Reproduciendo 2 de 8"), error en rojo pastel con mensaje.
6. **Cero dependencias nuevas**: se usa XAML, estilos MAUI y glifos del sistema; sin CommunityToolkit ni paquetes de iconos.

## 3. Sistema visual propuesto

### Paleta (roles)

| Rol | Color | Uso |
|---|---|---|
| Fondo de la app | `#FBF9FC` | Fondo general, crema-lavanda muy claro |
| Superficie | `#FFFFFF` | Tarjetas y editor |
| Superficie suave | `#F3EFF9` | Cabeceras de tarjeta, áreas plegadas |
| Primario pastel | `#D9CFF2` | Rellenos suaves, activos, resaltados |
| Primario fuerte | `#6E5A9C` | Botón principal y títulos (blanco encima) |
| Menta pastel / fuerte | `#CDEBDD` / `#2F6B56` | Éxito, voz verificada offline |
| Durazno pastel / fuerte | `#FBE0D0` / `#9E4A2F` | Advertencias, badges informativos |
| Error pastel / texto | `#FCEAEA` / `#9E3F3F` | Mensajes de error |
| Texto principal | `#3A3650` | Cuerpo y títulos (no negro puro) |
| Texto secundario | `#726D88` | Ayudas, metadatos |
| Borde / divisor | `#E8E1F0` | Bordes de tarjetas y separadores |

> Los textos siempre usan las variantes "fuertes" sobre fondos pastel, para mantener
> contraste ≥ 4,5:1. El pastel se reserva para superficies y acentos, no para letras.

### Tipografía y forma

- Fuente del sistema (Segoe UI en Windows, Roboto en Android): sin fuentes descargadas.
- Tamaños: título 24–28, sección 16–18, cuerpo 15–16, ayuda 12–13; nunca por debajo de 12.
- Espaciado: 8 / 12 / 16 / 20; márgenes laterales 16–20.
- Tarjetas: esquinas redondeadas 14–16, borde 1 px `#E8E1F0`, relleno 16.
- Botones: píldora (radio 24) los de acción; radio 12 los secundarios.
- Sin sombras fuertes: se prefiere borde suave para evitar rendimiento y ruido visual.

### Iconografía

Glifos del sistema: `▶` reproducir, `❚❚` pausar, `■` detener, `⌘` pegar,
`↥` importar, `⚙` ajustes. Siempre acompañados de texto o
`AutomationProperties.Name` para accesibilidad.

## 4. Estructura de pantallas

### Fase A (recomendada primero): una sola pantalla, jerarquía clara

```
┌────────────────────────────────────────┐
│  Lector Inteligente            [⚙]     │  Cabecera: título + acceso a ajustes
│  Escucha tu texto, sin conexión        │
├────────────────────────────────────────┤
│  TU TEXTO                             │  Tarjeta principal
│  ┌──────────────────────────────────┐  │
│  │ Pega aquí tu texto o código…    │  │  Editor (mín. 180 pp, texto 16)
│  │                                  │  │
│  └──────────────────────────────────┘  │
│  [Pegar]  [Importar archivo]          │  Botones secundarios (ghost)
├────────────────────────────────────────┤
│  VOZ                                  │  Tarjeta compacta
│  Voz  [ Selecciona una voz ▾ ]        │
│  · es-ES · local                      │  Detalle en texto secundario
│  Solo voces locales        [toggle]   │
│  Velocidad  ─────●─────  1.0×         │
│  [Actualizar voces]                   │  Botón de texto, estado al lado
├────────────────────────────────────────┤
│  LECTURA INTELIGENTE          [▾]      │  Panel plegable, cerrado por defecto
│  (al abrir: modo código, narración,   │
│   símbolos, emojis, números, idioma)  │
├────────────────────────────────────────┤
│  ▓▓▓▓▓▓▓░░░░░░░░  2 de 8             │  Progreso + estado
│  ❚❚  ■                               │  Botón principal play/pausa + detener
│  Reproduciendo: “fragmento actual…”   │  Texto actual, una línea
└────────────────────────────────────────┘
```

El reproductor queda **fijo abajo** (dentro de un `Grid` con `ScrollView` encima),
para que Leer/Pausar esté siempre a mano. Un único botón principal alterna
Reproducir → Pausar → Reanudar según el estado; el botón Detener es secundario.

### Fase B (opcional, después de validar la Fase A)

`AppShell` con `TabBar`: **Leer** y **Ajustes**. Los ajustes se sacan a
`SettingsViewModel` + `SettingsPage`, manteniendo `MainViewModel` enfocado en lectura.
Se registran en `MauiProgram.cs`. Solo si la Fase A resulta insuficiente.

### Fase C ( Ideas futuras)

Biblioteca de documentos recientes, tema claro/oscuro pastel, atajos de teclado en
Windows, indicador de fragmento ya leído.

## 5. Mapa de controles → ViewModel

| Control | Propiedad / comando existente | Cambio necesario en el VM |
|---|---|---|
| Editor | `Text` | Ninguno |
| Pegar / Importar | `PasteCommand`, `ImportCommand` | Ninguno |
| Voz, detalles, solo-local | `Voices`, `SelectedVoiceOption`, `SelectedVoiceDetails`, `OfflineOnly` | Ninguno |
| Velocidad | `ReadingRate` | Ninguno |
| Actualizar voces | `RefreshVoicesCommand`, `VoiceStatus` | Ninguno |
| Modo código y narración | `CodeModeEnabled`, `CodeReadingMode` | Ninguno |
| Símbolos / emojis / números / idioma | `SymbolsEnabled`, `SymbolMode`, `EmojiMode`, `NumberMode`, `ReadingCulture` | Ninguno |
| Progreso / estado / fragmento | `Progress`, `Status`, `CurrentText` | Ninguno |
| Botón único de reproducción | `PlayCommand`, `PauseCommand`, `ResumeCommand`, `_playback.State` | **Nuevo** `TogglePlaybackCommand` + `PlayButtonGlyph` y `PlayButtonLabel` |
| Panel plegable | — | **Nuevo** `IsAdvancedExpanded` y `ToggleAdvancedCommand` |
| Contador de caracteres | `Text` | **Nuevo** `CharacterCountText` |

La lógica de procesamiento, audio y voces **no se toca**. Los cambios en el VM son
puramente de presentación.

## 6. Plan de implementación (checklist)

1. [x] Crear `src/Lector.App/Resources/Styles/Colors.xaml` con la paleta anterior.
2. [x] Crear `src/Lector.App/Resources/Styles/Styles.xaml` con estilos: `Card`,
       `SectionTitle`, `FieldLabel`, `HelperText`, `PrimaryButton`, `SecondaryButton`,
       `GhostButton`, `PlayerButton`, `PastelPicker`, `PastelSwitch`, `PastelSlider`, `PastelEditor`.
3. [x] `App.xaml`: fusionar los diccionarios y quitar los colores en línea.
4. [x] `AppShell.xaml`: colores pastel de `Shell` (fondo, texto, título).
5. [x] `MainPage.xaml`: reestructurar en tarjetas, panel plegable y dock de reproducción.
6. [x] `MainViewModel.cs`: añadir `TogglePlaybackCommand`, `PlayButtonGlyph`,
       `PlayButtonLabel`, `IsAdvancedExpanded`, `ToggleAdvancedCommand` y `CharacterCountText`.
7. [x] Revisión de accesibilidad: nombres automatizados y tamaños táctiles ≥ 44 pp.
8. [x] Verificación de XML bien formado de los cinco archivos XAML (sin compilación MAUI).
9. [x] Verificación final con `scripts/verificar.ps1` y actualización de este documento.

## 7. Decisiones confirmadas

1. **Navegación:** una sola pantalla con panel plegable (Fase A). Se descarta `TabBar` por ahora.
2. **Familia cromática:** lavanda + menta + durazno sobre fondo crema-lavanda.
3. **Alcance:** implementar la Fase A ya; sin tocar el motor de audio ni el núcleo.

## 8. Estado de la implementación (Fase A)

Archivos modificados/creados:

- `src/Lector.App/Resources/Styles/Colors.xaml` (nuevo)
- `src/Lector.App/Resources/Styles/Styles.xaml` (nuevo)
- `src/Lector.App/App.xaml`, `AppShell.xaml`, `Views/MainPage.xaml`
- `src/Lector.App/ViewModels/MainViewModel.cs` (solo propiedades/comandos de presentación)

Corrección auxiliar necesaria para poder verificar: en
`src/Lector.Infrastructure/Documents/PdfTextExtractor.cs` se repararon dos llamadas
`StartsWith` con firma inválida (usando `AsSpan`) y el reescaneo O(n²) de delimitadores
sin cerrar que hacía fallar `DocumentImporter_MalformedPdfStreamDoesNotHang`.
Estos cambios son ajenos al diseño de UI pero bloqueaban la compilación y las pruebas.

### Evidencia de verificación (2026-11-28)

| Comando | Resultado |
|---|---|
| XML bien formado de los 5 archivos XAML | ✅ 5/5 |
| `scripts/verificar.ps1` — compilación núcleo / infraestructura / CLI | ✅ 0 errores, 0 advertencias |
| `dotnet test tests/Lector.Core.Tests` | ✅ 238/238 |
| `dotnet test tests/Lector.Infrastructure.Tests` | ✅ 49/49 |
| `dotnet test tests/Lector.Cli.Tests` | ✅ 15/15 (302 en total) |
| `dotnet workload list` | ⚠️ Sin cargas instaladas (ni `maui` ni `android`) |

> Nota histórica del 2026-11-28: entonces la app MAUI **seguía sin compilarse en este
> entorno**, sin workloads ni JDK, y la validación disponible era XML bien formado + las
> pruebas del núcleo, infraestructura y CLI (ninguna toca la UI). El aspecto visual y el
> audio real siguen requiriendo prueba en dispositivo; desde el 2026-12-20 la app compila
> para Android y Windows con `-warnaserror` (ver la actualización del encabezado).
