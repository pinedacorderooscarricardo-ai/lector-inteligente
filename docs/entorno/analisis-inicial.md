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

## Limitaciones conocidas

- La instalación requiere conexión a Internet y permisos de administrador.
- El workload de Android y el JDK ocupan varios GB.
- Si alguna herramienta no puede instalarse, se documentará la limitación y se
  continuará con la parte verificable (núcleo + pruebas), sin simular resultados.
