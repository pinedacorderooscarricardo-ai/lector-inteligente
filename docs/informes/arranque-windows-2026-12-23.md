# Arranque de la app Windows sin Windows App Runtime (2026-12-23)

**Proyecto:** Lector Inteligente (`C:\Users\cordero\Desktop\proyecto de texto`)
**Tipo:** corrección de despliegue y primera ejecución real de la app de Windows.
**Estado:** corregido y verificado hasta la apertura de la ventana. El contenido de la
interfaz no se pinta en este equipo por una limitación del entorno (reproducida con la
plantilla oficial de MAUI); la verificación visual sigue pendiente en un Windows soportado.

---

## 1. Resumen

- La app de Windows **no arrancaba**: al iniciar terminaba con `0xE0434352` por una
  `COMException 0x80040154` («clase no registrada») en el `DeploymentManager` del
  Windows App SDK. Aunque el Windows App Runtime 1.8 está instalado por usuario en la
  máquina, el DDLM exige registro con elevación o licencia de desarrollador.
- **Cambio:** `WindowsAppSDKSelfContained=true` para el TFM de Windows en
  `src/Lector.App/Lector.App.csproj`. La app embebe el Windows App SDK y deja de
  depender del runtime instalado. El instalador ya publicaba .NET autocontenido
  (`--self-contained true`), así que la publicación queda autónoma.
- **Verificado en esta máquina:** con el cambio, la ventana «Lector Inteligente»
  (1202×660) aparece y el proceso permanece vivo; antes el proceso moría al arrancar.
- **Artefacto del instalador verificado:** la publicación Release autocontenida arranca
  sin `DOTNET_ROOT` y carga todo el Windows App SDK desde su propia carpeta. Se corrigió
  el comando del instalador: `-r win-x64` global rompía la restauración (el TFM de
  Android pedía el runtime Mono de win-x64); sin `-r` el TFM de Windows resuelve
  win-x64 en hosts x64.
- **Limitación del entorno (no de la app):** el contenido MAUI no se pinta en este
  equipo. Se reprodujo con una app nueva de `dotnet new maui` compilada igual: la
  ventana queda vacía. La causa más probable es el sistema operativo de esta máquina,
  **Windows 10 Enterprise LTSC build 17763**, por debajo del mínimo declarado por el
  proyecto (`10.0.19041.0`), sobre una máquina virtual.

## 2. Evidencia del fallo previo

Registro de eventos de Windows (`Application`, 2026-12-23 07:13):

```
Application: Lector.App.exe
Description: The process was terminated due to an unhandled exception.
Exception Info: System.Runtime.InteropServices.COMException (0x80040154): Clase no registrada
   at WinRT.ActivationFactory.Get(String typeName)
   at Microsoft.Windows.ApplicationModel.WindowsAppRuntime.DeploymentInitializeOptions..ctor()
   at Microsoft.Windows.ApplicationModel.WindowsAppRuntime.DeploymentManagerCS.AutoInitialize.AccessWindowsAppSDK()
   at Microsoft.Windows.ApplicationModel.WindowsAppRuntime.Common.AutoInitialize.InitializeWindowsAppSDK()
```

Código de salida del proceso: `-532462766` = `0xE0434352`.

## 3. Cambio aplicado

```xml
<!-- src/Lector.App/Lector.App.csproj -->
<WindowsAppSDKSelfContained Condition="$([MSBuild]::GetTargetPlatformIdentifier('$(TargetFramework)')) == 'windows'">true</WindowsAppSDKSelfContained>
```

- Solo afecta al TFM de Windows; Android no cambia.
- Es la opción de despliegue documentada por Microsoft para apps *unpackaged*: los
  binarios del Windows App SDK viajan con la app y no se usa el `DeploymentManager`.
- El comando de publicación del `installer/LectorInteligente.iss` se corrigió para
  quitar `-r win-x64`: al ser el proyecto multi-TFM, ese RID global hacía que la
  restauración del TFM de Android pidiera `Microsoft.NETCore.App.Runtime.Mono.win-x64`,
  que no existe (`NU1102`). Sin `-r`, el TFM de Windows resuelve win-x64 en hosts x64
  y la publicación termina correctamente.

## 4. Verificación

| Comprobación | Resultado |
|---|---|
| `dotnet build src/Lector.App -f net10.0-windows10.0.19041.0 -c Debug -warnaserror` | ✅ 0 errores, 0 advertencias |
| `dotnet build src/Lector.App -f net10.0-android -c Debug -warnaserror` (tras limpiar `bin/obj`) | ✅ 0 errores, 0 advertencias (11:57 min) |
| Arranque de `Lector.App.exe` (antes) | ❌ Proceso terminado con `0xE0434352` / `0x80040154` |
| Arranque de `Lector.App.exe` (después) | ✅ Ventana «Lector Inteligente» 1202×660; proceso vivo y respondiendo |
| Contenido de la interfaz en pantalla | ⚠️ No se pinta: árbol UIA con solo la barra de título; isla de contenido (`DesktopChildSiteBridge`) presente y vacía; captura de la ventana en negro |
| App plantilla `dotnet new maui` (control) | ⚠️ Mismo síntoma con el mismo método de captura y UIA: es del entorno |
| Sistema operativo | Windows 10 Enterprise LTSC 10.0.17763 (< mínimo declarado 10.0.19041.0) |
| Instrumentación temporal del arranque MAUI (revertida) | `HandlerChanged: WindowHandler`; `Created: page.Handler=PageHandler, page.Parent=Window`; `Activated: Page=ContentPage`: MAUI enlaza correctamente la página |
| Publicación del instalador (`dotnet publish -f net10.0-windows10.0.19041.0 -c Release --self-contained true -p:WindowsPackageType=None`) | ✅ Termina en `bin\Release\net10.0-windows10.0.19041.0\win-x64\publish\` |
| Arranque del artefacto publicado, sin `DOTNET_ROOT` | ✅ Ventana «Lector Inteligente»; los **10** módulos del Windows App SDK cargados (`Microsoft.WindowsAppRuntime.dll`, `Microsoft.UI.Xaml.dll`, …) provienen de la carpeta publicada, no del runtime del sistema |

La instrumentación temporal (registro a archivo de handlers y excepciones) se usó solo
para el diagnóstico y se revirtió; `App.xaml.cs` quedó idéntico al original.

## 5. Cobertura medida (dato colateral de la sesión)

`scripts/cobertura.ps1`, 2026-12-23 (artefactos en
`tests/artifacts/cobertura/20261223-064626/`):

| Módulo | Líneas | % | Ramas % |
|---|---:|---:|---:|
| Lector (CLI) | 738/1037 | 71.2 | 61.1 |
| Lector.Core | 8453/9845 | 85.9 | 26.8 |
| Lector.Infrastructure | 2463/2823 | 87.2 | 38.7 |
| Lector.Presentation | 1023/1088 | 94.0 | 80.0 |
| Lector.Shared | 173/190 | 91.1 | 47.2 |
| **Total** | **12863/15024** | **85.6** | |

Suites rápidas en la misma ejecución: Core 762, Infrastructure 213, CLI 99,
App 155 (todas correctas). El módulo de producción con menor cobertura es la CLI
(71.2 %); dentro de él, `CliCommandLine` (64.9 %) es la clase pura más débil y
`SapiSpeechEngine` (44.7 %) depende de SAPI real.

## 6. Límites y pendientes

- La verificación visual de la interfaz de Windows requiere un equipo con Windows
  10.0.19041 o superior. En este equipo la ventana abre, pero el contenido no se
  pinta incluso con la plantilla oficial de MAUI.
- La validación en dispositivo Android real sigue pendiente (R-10): no hay
  dispositivo ni emulador conectado.
- La evaluación perceptual del audio sigue pendiente: requiere escucha humana.
