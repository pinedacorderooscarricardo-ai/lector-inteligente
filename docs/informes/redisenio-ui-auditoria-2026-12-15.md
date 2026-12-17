# Rediseño integral de UI/UX — Fase 1: auditoría (2026-12-15)

Encargo: rediseño integral de la interfaz de Lector Intelligente (paleta nueva,
pantalla principal centrada en lectura, navegación por secciones, Voces,
Configuración por categorías, sistema de diseño, adaptabilidad Windows/Android),
sin romper el motor ni simular capacidades inexistentes.

## 1. Estructura y framework (verificado en el árbol de trabajo)

- **.NET MAUI 10.0.110**, `net10.0-android` + `net10.0-windows10.0.19041.0`,
  SingleProject en `src/Lector.App`. SDK 10.0.404 en el perfil del usuario
  (no está en el PATH por defecto; hay que anteponer
  `%LOCALAPPDATA%\Microsoft\dotnet`).
- Capas limpias ya establecidas: `Lector.Shared` (modelos/enums),
  `Lector.Core` (motor puro), `Lector.Presentation` (net10.0 sin MAUI:
  `MainViewModel` + 5 coordinadores), `Lector.Infrastructure` (SQLite, voces,
  documentos), `Lector.App` (solo UI y adaptadores de plataforma). **No hay
  nada que sustituir aquí.**
- Shell con **una sola ruta** (`inicio`, `AppShell.xaml`). `SettingsPage` se
  abre como **modal** con `PushModalAsync` compartiendo el mismo
  `MainViewModel` singleton.
- `MainPage.xaml` (535 líneas): 6 `DataTemplate` (Editor, Modos, Voz,
  Perfiles, Avanzado, Reproductor) instanciadas en código (`AssignTemplates`)
  en dos layouts: ancha ≥1120 px (barra lateral roja + centro + panel derecho
  + reproductor inferior) y estrecha (columna desplazable + reproductor fijo).
  Hack de medición a mano en `MainPage.xaml.cs` (`OnSizeAllocated` fija el
  ancho de la columna central) porque la medición inicial empujaba el panel
  derecho fuera de la ventana.
- Tema claro/oscuro por `AppThemeBinding`; el conmutador vive en code-behind
  en tres sitios (MainPage ancha, MainPage estrecha, SettingsPage) y **no se
  persiste** (`UserAppTheme` solo en memoria).

## 2. Comunicación UI ↔ motor

`MainViewModel` (997 líneas, contrato enlazado por XAML intacto) → coordinadores
→ `ReadingCoordinator`/`ISpeechPlaybackEngine` (solo
`Play/Pause/Resume/StopAsync`) e `IVoiceCatalog`. Estado por eventos
`StatusChanged` → `Status`, `Progress` (fracción), `CurrentText` (fragmento en
curso, mostrado como etiqueta: el `Editor` de MAUI no admite resaltado).
Preferencias vía `ReaderSettingsCoordinator` → `IPreferencesStore` → SQLite
(tabla `Settings` + `VoiceProfiles`, `LocalStore` v1).

## 3. Qué existe de verdad y qué pide el encargo

| Capacidad pedida | Estado real |
|---|---|
| Reproducir/pausar/detener, velocidad, volumen, tono | ✅ Real (`TogglePlaybackCommand`, `StopCommand`, sliders persistidos) |
| Barra de progreso + estado | ✅ Real (fracción y texto de estado) |
| Tiempo transcurrido/total | ⚠️ `PlaybackStatus` trae `Position`/`Duration` de la salida de audio; el ViewModel los descarta. Mostrables sin tocar el motor |
| Retroceder/avanzar (seek) | ❌ **No existe API**: `ISpeechPlaybackEngine` no tiene seek ni skip por fragmento. Añadirlo = tocar ambos motores de audio |
| Resaltado sincronizado en el editor | ❌ El `Editor` MAUI es texto plano; hoy el fragmento se muestra en el reproductor (`CurrentText`) |
| Limpiar contenido | ❌ Sin comando; trivial en el ViewModel (`Text = ""`) |
| Pegar / importar documentos | ✅ Real (`PasteCommand`, `ImportCommand`: TXT/código/DOCX/EPUB/RTF/PDF) |
| Zoom de letra persistido | ✅ Real (`ReaderZoom`, A−/A+) |
| Tipografía configurable | ❌ Sinselector ni persistencia de familia de fuente |
| Selector de voz en barra superior | ⚠️ Existe en la tarjeta «Voz y reproducción», no en cabecera |
| Modo código / símbolos independientes | ✅ Reales, persistidos, independientes |
| Voces: lista, activa, idioma/estado | ✅ Real (`VoiceOption.Label`, `SelectedVoiceDetails`, estado verificado-offline real) |
| «Instaladas» | ⚠️ `SpeechVoice.IsInstalled` es nullable (la plataforma puede no informarlo) |
| Muestras de voz | ❌ Sin API de preview (la verificación offline sintetiza internamente, sin exponer reproducción) |
| Importar voces propias | ❌ El motor no lo soporta en ninguna plataforma. El botón actual «+ Agregar tus propias voces» abre perfiles, **no importa voces: nombre engañoso a corregir** |
| Almacenamiento ocupado por voz | ❌ Ningún modelo expone tamaño |
| Perfiles de voz (guardar/aplicar) | ✅ Real (CRUD persistido) |
| Historial | ❌ No existe almacén ni tabla; la UI actual lo omitió deliberadamente |
| Indicador sin conexión | ✅ Real (`OfflinePillText`, modo offline-only verificado con síntesis) |

## 4. Problemas de la UI actual

1. **Paleta rojo granate/dorada/crema** (imagen de referencia 2026-12-11)
   exactamente la que este encargo proscribe como dominante; el tema oscuro es
   burdeos cálido. Hay hex sueltos fuera de `Colors.xaml` (`#33FFFFFF` en
   botones sobre la banda roja) y gradientes en barra lateral y cabeceras.
2. **Sin tokens de diseño**: espaciados, radios y tamaños van escritos en cada
   XAML (`Padding="14,10"`, radios 12/14/16/20/24/26… mezclados). `Colors.xaml`
   y `Styles.xaml` existen, pero las páginas los contradicen a menudo.
3. **Iconos emoji** como pictogramas (📄📂📋🎤🏠📁⚙ⓘ📶🌙☀) en vez de
   iconografía coherente; mezcla con glifos de texto (▶ ❚❚ ■ Ω).
4. **Controles duplicados**: voz, velocidad/volumen/tono, modos y perfiles
   aparecen en `MainPage` **y** en `SettingsPage` modal con el mismo binding
   (consistente por singleton, pero duplica XAML y mantenimiento).
5. **Navegación**: una sola ruta Shell; en ancho la «barra lateral» tiene
   Inicio/Mis Archivos/Configuración/Acerca de, pero no son secciones: son
   scroll, importar y un modal. En móvil todo es una columna larga.
6. **Tema duplicado en code-behind ×3** y no persistido.
7. `MainPage.xaml.cs` corrige la medición del Grid a mano (frágil).
8. Sin sistema de estados más allá de `FocusableButton` (normal/pressed/
   hover/disabled/focused sí están; falta error en campos).

## 5. Pruebas existentes (línea base medida hoy)

- `Lector.App.Tests`: **134/134** ✅ (contra `Lector.Presentation` con fakes; no hay pruebas de XAML/UI real).
- `Lector.App` Windows `-warnaserror`: ✅ 0/0 (3 min).
- Resto de suites según README/`estado-de-etapas.md` 2026-12-15: 894/894 en
  total; no se reejecutan si no se toca Core/Infrastructure.
- ⚠️ La app no se puede arrancar en este equipo (Windows App Runtime 1.8 sin
  registrar a nivel de máquina, ya documentado): la verificación visual en
  ejecución queda pendiente como hasta ahora; se compilan ambas plataformas.

## 6. Plan por fases (cada una con compilación + pruebas antes de seguir)

1. **Fase 1** ✅ esta auditoría.
2. **Fase 2 — Sistema de diseño**: reescribir `Colors.xaml` con la paleta
   pedida (oscuro: fondo `#10141D`, superficie `#191F2B`, elevada `#232C3A`,
   primario `#5685F5`, texto `#F1F4FA`/`#9AA6B8`, éxito `#42B883`; claro
   coherente derivado) **manteniendo las claves existentes** para no romper
   bindings, y añadir claves semánticas nuevas; revisar `Styles.xaml`
   (radios/espaciados consistentes, sin dorados). Mover los 6 `DataTemplate`
   de `MainPage` a un diccionario compartido para reutilizarlos en páginas.
3. **Fase 3 — Pantalla principal (Leer)**: barra superior (identidad,
   documento actual, voz, ajustes, sin-conexión), editor, panel de
   reproducción y herramientas rápidas conectados a los comandos reales;
   nuevo comando real «Limpiar»; tiempo posición/duración desde
   `PlaybackStatus`; quitar el botón engañoso de «Agregar tus propias voces».
4. **Fase 4 — Navegación**: secciones Leer/Voces/Modo de código/
   Configuración como rutas Shell (lateral en Windows vía Shell, pestañas en
   Android), compartiendo el mismo `MainViewModel`. Historial: ver decisión.
5. **Fase 5 — Voces**: página de voces con lista real (activa, idioma,
   estado, instalada si se informa), selección, refresco, perfiles; sin
   muestras ni importación si el motor no las soporta.
6. **Fase 6 — Configuración** por categorías (Lectura, Voces, Símbolos, Modo
   de código, Apariencia, Sistema) reutilizando bindings y persistencia
   existentes; tema persistido.
7. **Fase 7 — Adaptabilidad**: verificar ancha/estrecha en XAML, objetivos
   táctiles ≥44, sin la corrección manual de medición si el nuevo layout
   la hace innecesaria.
8. **Fase 8 — Validación**: builds Windows+Android `-warnaserror`, las 4
   suites, `scripts/comprobar-capas.ps1`, informe final en
   `docs/informes/` y actualización de `docs/estado-de-etapas.md`.

## 7. Riesgos

- Árbol de trabajo con **muchos cambios sin commitear** (refactors del
  2026-12-13/15): se trabaja sobre ellos, sin `checkout` ni limpieza.
- Sin ejecución visual posible en este equipo: los cambios de layout se
  verifican por compilación, no por captura.
- Tocar el motor para seek resucitaría deuda de audio ya cerrada: no se hace
  sin decisión expresa.
