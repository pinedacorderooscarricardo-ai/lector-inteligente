# Análisis inicial del entorno de desarrollo

**Fecha:** 2026-11-21
**Motivo:** Requisitos 1–4 del documento maestro ("analiza el entorno antes de programar").

## Resultado de las comprobaciones

| Elemento | Comando / ruta | Resultado |
|---|---|---|
| Sistema operativo | — | Windows, perfil `C:\Users\cordero` |
| SDK de .NET en PATH | `dotnet --info` | ❌ no reconocido |
| SDK de .NET (ruta estándar) | `C:\Program Files\dotnet\dotnet.exe` | ❌ no existe |
| SDK de .NET (ruta x86) | `C:\Program Files (x86)\dotnet\dotnet.exe` | ❌ no existe |
| Visual Studio 2022 | `C:\Program Files\Microsoft Visual Studio\2022` | ❌ no instalado |
| Android Studio | `C:\Program Files\Android\Android Studio` | ❌ no instalado |
| JDK / Java | `C:\Program Files\Java`, `Eclipse Adoptium` | ❌ no instalado |
| Directorio del proyecto | `C:\Users\cordero\Desktop\proyecto de texto` | ✅ existe, vacío |

## Decisión del usuario

Seleccionó: **instalar el SDK y verificar** (instalar .NET SDK + workloads de
MAUI/Android para poder compilar y ejecutar pruebas reales).

## Plan de instalación

1. Verificar conectividad y gestor de paquetes (winget/choco).
2. Instalar .NET 8 SDK.
3. Instalar workloads de MAUI (`maui`, `android`) y las herramientas de Windows.
4. Instalar JDK compatible con Android (Microsoft OpenJDK 17).
5. Verificar con `dotnet --info`, `dotnet workload list` y `java -version`.
6. Crear la solución y compilar en cada etapa.

## Resultado de la instalación

- Se descargó `dotnet-install.ps1` con `curl.exe` (Invoke-WebRequest se colgó).
- Se instaló **.NET SDK 10.0.404** (canal LTS) en
  `C:\Users\cordero\AppData\Local\Microsoft\dotnet` (sin permisos de administrador).
- `dotnet --version` → `10.0.404`.
- Falta verificar: workloads de MAUI/Android, JDK y compilación de la solución.

## Actualización (2026-12-07)

- Workloads instalados: **`maui-android`** y **`maui-windows` 10.0.110**.
- **Microsoft OpenJDK 17.0.14** en `C:\Users\cordero\AppData\Local\Microsoft\jdk-17`.
- **Android SDK 36.1.118** en `C:\Users\cordero\AppData\Local\Android\Sdk`
  (platform `android-36`, build-tools `36.0.0`, cmdline-tools `19.0`).
- Variables de usuario: `JAVA_HOME`, `ANDROID_HOME`, `ANDROID_SDK_ROOT`,
  `DOTNET_ROOT` y las rutas de `dotnet`, JDK, `platform-tools` y `cmdline-tools`
  en `PATH`.
- `Lector.App` compila para `net10.0-android` y
  `net10.0-windows10.0.19041.0` con **0 advertencias y 0 errores** (`-warnaserror`).
- Pendiente: no hay dispositivo/emulador Android conectado. El ejecutable Windows
  es *unpackaged* y requiere el **Windows App Runtime** instalado en el sistema
  (no forma parte del SDK de compilación).

## Limitaciones conocidas

- La instalación requiere conexión a Internet y permisos de administrador.
- El workload de Android y el JDK ocupan varios GB.
- Si alguna herramienta no puede instalarse, se documentará la limitación y se
  continuará con la parte verificable (núcleo + pruebas), sin simular resultados.
