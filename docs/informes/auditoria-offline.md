# Auditoría de funcionamiento sin Internet (FASE 3)

**Fecha:** 2026-11-21
**Método:** revisión estática de todo el código fuente y de los manifiestos de plataforma.

## 1. Problema identificado

El requisito de funcionamiento offline obligatorio podía verse comprometido por tres vías:
voces de red seleccionables, permisos/capacidades de red innecesarios y dependencias de
servicios remotos en código de ejecución.

## 2. Causa raíz

No hay una única causa: la aplicación ya estaba diseñada sin servicios remotos, pero la
selección de voces no distinguía con suficiente rigor entre "voz instalada" y "voz verificada
localmente", y el registro del motor fallaba, por lo que el recorrido offline no podía
completarse en la práctica.

## 3. Archivos afectados

- `src/Lector.Infrastructure/Voice/VoiceManager.cs`
- `src/Lector.App/Speech/AndroidSpeechSynthesizer.cs`
- `src/Lector.App/Speech/WindowsSpeechSynthesizer.cs`
- `src/Lector.App/MauiProgram.cs`
- `src/Lector.App/Platforms/Android/AndroidManifest.xml`
- `src/Lector.App/Platforms/Windows/Package.appxmanifest`

## 4. Verificación y solución implementada

| Recorrido | Resultado de la revisión |
|---|---|
| Llamadas de red en código | No hay `HttpClient`, `WebClient`, `WebRequest`, sockets ni APIs REST. Las únicas URLs del árbol son namespaces XAML/XML y manifiestos (no se descargan). |
| Síntesis Windows | `Windows.Media.SpeechSynthesis` con voces instaladas (`AllVoices`), sin servicios remotos. |
| Síntesis Android | `TextToSpeech.SynthesizeToFile` en caché local. `IsNetworkConnectionRequired` excluye voces de red de la selección y de la adjudicación como offline. |
| Permisos Android | No se solicita `android.permission.INTERNET`. Solo `ACCESS_NETWORK_STATE` (informativo). |
| Capacidades Windows | El manifiesto no declara `internetClient` ni `internetClientServer`. |
| Importación de documentos | `FilePicker` + extractores locales; sin descargas. |
| Persistencia | SQLite local (`Microsoft.Data.Sqlite`) y preferencias en la misma base; sin sincronización remota. |
| Verificación de voz | Probe real de 5 s con síntesis y disposición del audio; nunca se marca una voz como local solo por la afirmación del motor. |

Si no existe ninguna voz local verificada, `MainViewModel` muestra
"No hay voces locales verificadas en este dispositivo" y no intenta conectarse.

## 5. Pruebas realizadas

- `VoiceManager_RejectsRemoteVoicesAsDefault`: una voz de red nunca puede ser voz por defecto.
- `VoiceManager_MarksOfflineOnlyAfterSuccessfulSynthesis`: una voz declarada local pero que falla la síntesis no se marca como offline.
- `VoiceManager_ProbeRestoresPreviousVoice` y `VoiceManager_DirectOfflineCheckRestoresPreviousVoice`: la prueba no altera la configuración del usuario.
- Revisión de manifiestos y búsqueda de APIs de red en `src/`.

## 6. Resultados

El recorrido offline está cubierto por diseño y por pruebas automatizadas de selección de voz.
No se han encontrado dependencias de red en tiempo de ejecución.

## 7. Limitaciones pendientes

- **Prueba de aislamiento real no ejecutada**: desconectar la red y repetir inicio/carga/importación/
  reproducción en un dispositivo requiere la app instalada, no disponible en este entorno.
- En Android, el servicio del sistema `TextToSpeech` podría tener acceso a red propio; la app
  no lo solicita y filtra esas voces, pero el comportamiento del servicio depende del dispositivo.
- El arranque en Windows puede descargar paquetes de voz si el usuario instala voces desde la
  configuración del sistema; eso ocurre fuera de la aplicación.
