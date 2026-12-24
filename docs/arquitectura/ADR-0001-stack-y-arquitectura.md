# ADR-0001: Stack tecnológico y arquitectura general

- **Estado:** Aceptado
- **Fecha:** 2026-11-21
- **Contexto:** Documento maestro "Lector Inteligente" v1.0

## Contexto

Se requiere una aplicación de lectura de texto a voz para Android y Windows,
con procesamiento lingüístico inteligente, interpretación de código fuente,
funcionamiento sin conexión y arquitectura modular, testeable y escalable.

El entorno de desarrollo inicial no dispone de .NET SDK, Visual Studio,
Android Studio ni JDK (ver `docs/entorno/analisis-inicial.md`).

## Decisión

1. **Lenguaje y framework:** C# con .NET y .NET MAUI (código compartido Android + Windows).
2. **Versión objetivo:** .NET 10 LTS (canal instalado y mantenido, 10.0.404).
   Se revisó .NET 8 en la auditoría inicial; al estar próximo al fin de soporte se
   alinearon todos los TFM con .NET 10 (FASE 10). Las bibliotecas compilan y las
   pruebas pasan con el SDK 10. La compilación MAUI sigue pendiente de workloads.
3. **Arquitectura:** "Clean Architecture" adaptada, en capas:
   - `Lector.Core`: lógica pura, sin dependencias de plataforma ni de UI.
   - `Lector.Infrastructure`: adaptadores (TTS, almacenamiento, documentos, plataforma).
   - `Lector.App`: UI (Views, ViewModels, Components) con MVVM.
   - `Lector.Shared`: contratos y modelos compartidos entre capas.
4. **Inversión de dependencias:** el núcleo define interfaces (`ISpeechEngine`,
   `ITextProcessor`, `ICodeReadingEngine`, `INumberProcessor`, `ISymbolProcessor`,
   `IEmojiProcessor` y los contratos de audio) y la infraestructura las implementa.
   La UI nunca accede directamente a la infraestructura. No se define `IRepository`:
   el almacenamiento se encapsula en `LocalStore` (infraestructura).
5. **Base de datos:** SQLite local (Microsoft.Data.Sqlite) para configuración,
   historial, posiciones y biblioteca. Sin servicios remotos.
6. **Pruebas:** xUnit en proyectos separados; el núcleo se prueba sin hardware ni plataforma.

## Alternativas consideradas

- **Avalonia / Uno Platform:** multiplataforma, pero el documento exige .NET MAUI.
- **Xamarin.Forms:** obsoleto, reemplazado por MAUI.
- **Servicios TTS en nube (Azure/AWS/Google):** descartados; requisito obligatorio
  de funcionamiento sin Internet.

## Consecuencias

- Positivo: núcleo 100% testeable en cualquier SO con solo el SDK de .NET.
- Positivo: sustituir un motor de voz no afecta al procesador de texto ni de código.
- Negativo: MAUI requiere workloads adicionales (Android/Windows) y, para Android, JDK.
- Negativo: la verificación completa queda condicionada a instalar dichas herramientas.

## Notas de implementación

- El proyecto `Lector.Core` NO referencia a MAUI: es una biblioteca de clases estándar.
- Solo `Lector.App` y los adaptadores de plataforma referencian MAUI.
- Se prioriza la fluidez de lectura: la segmentación nunca divide palabras ni
  introduce pausas artificiales.

## Actualización (2026-12-09)

Notas posteriores que no cambian la decisión original (el documento vigente es
[`ARQUITECTURA.md`](ARQUITECTURA.md)):

- Los contratos de aplicación viven en `Lector.Core.Abstractions` (`IVoiceCatalog`,
  `IPreferencesStore`, `IDocumentImportService`, `IVoiceProfileStore`): Core actúa como
  dominio y capa de aplicación al no existir un proyecto Application separado.
- «La UI nunca accede directamente a la infraestructura» se cumple salvo en la raíz de
  composición (`MauiProgram.cs`), que registra los adaptadores.
- `Lector.App` incluye adaptadores nativos de voz y audio tras `#if WINDOWS`/`#if ANDROID`.
- La base de datos también guarda perfiles de voz; `VoiceProfile` es un modelo de
  `Lector.Shared`.

## Actualización (2026-12-13)

- La presentación MVVM se separó de la app MAUI en `Lector.Presentation` (net10.0).
  Depende solo de Core y Shared; `Lector.App` aporta Views y adaptadores nativos.
  Las pruebas de presentación referencian el ensamblado real, no su fuente.
- `Lector.App` recibe una factoría `Func<AppShell>` en lugar del contenedor de
  servicios: la creación del shell sigue siendo diferida, sin localizador.

## Actualización (2026-12-14)

- `Lector.Presentation` deja de declarar paquetes MAUI: el portapapeles, el selector de
  archivos y el despacho al hilo de UI entran por `IClipboardService`,
  `IFilePickerService` e `IUiDispatcher` (implementados en `Lector.App/Platform`), y los
  comandos usan un `ICommand` propio (`ViewModelCommand`).
- `MainViewModel` delega en coordinadores de presentación (`Coordination/`) y
  `VoiceManager` en colaboradores de registro, verificación, catálogo y persistencia.
- Se añadió `.editorconfig` (solo sugerencias de estilo, sin supresiones) y una pasada de
  análisis `Recommended` separada de `-warnaserror`; los hallazgos restantes quedan
  documentados en [`../informes/auditoria-deuda-tecnica-final.md`](../informes/auditoria-deuda-tecnica-final.md).

## Actualización (2026-12-21)

- **Almacén cifrado en reposo (R-06):** `LocalStore` usa cifrado SQLCipher 4
  (`SQLite3MC.PCLRaw.bundle` 2.8.0, con SQLite 3.54.1) y la clave de 32 bytes se
  guarda protegida, nunca en claro: DPAPI del usuario en Windows (app y consola) y
  Keystore del sistema en Android vía `SecureStorage`. Base, WAL y copias de
  seguridad quedan cifrados.
  **R-11 cerrado (2026-12-23):** se sustituyó `SQLitePCLRaw.bundle_e_sqlcipher`
  2.1.11 (SQLite 3.39.2, afectado por CVE-2025-6965) por `SQLite3MC.PCLRaw.bundle`
  2.8.0, que embebe SQLite 3.54.1 y mantiene el formato SQLCipher 4 de las bases
  existentes. El resumen vigente está en
  [`../../SECURITY_AUDIT.md`](../../SECURITY_AUDIT.md), el registro en
  [`../estado-de-etapas.md`](../estado-de-etapas.md) y el detalle en
  [`../informes/cierre-r11-sqlite3mc-2026-12-23.md`](../informes/cierre-r11-sqlite3mc-2026-12-23.md).
- **Compilación MAUI verificada:** `Lector.App` compila para Windows y Android con
  `-warnaserror` (0 errores, 0 advertencias). La nota de la decisión original sobre
  workloads pendientes describe el entorno del 2026-11-21; la ejecución en
  dispositivo/emulador y la medición de audio real siguen pendientes (R-10).

