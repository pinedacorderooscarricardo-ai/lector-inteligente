# Índice de informes

Catálogo de los informes fechados de `docs/informes/`. Cada informe es una
**instantánea histórica**: conserva las cifras, hallazgos y pendientes de su fecha y no
se reescribe al cambiar el código. El estado vigente está en
[`../estado-de-etapas.md`](../estado-de-etapas.md) y el conteo actual de pruebas en el
[`README.md`](../../README.md).

Los informes con fecha en el nombre se listan por ella; los demás, por la fecha de su
encabezado o por la etapa a la que pertenecen.

## 1. Base inicial: voces, audio, offline y código (2026-11-21/22)

| Fecha | Informe | Contenido |
|---|---|---|
| 2026-11-21 | [`auditoria-voces.md`](auditoria-voces.md) | Auditoría del sistema de voces (FASE 1). |
| 2026-11-21 | [`auditoria-audio-continuo.md`](auditoria-audio-continuo.md) | Auditoría de reproducción de audio continuo (FASE 2). |
| 2026-11-21 | [`auditoria-offline.md`](auditoria-offline.md) | Auditoría de funcionamiento sin Internet (FASE 3). |
| 2026-11-21 | [`informe-final-correcciones.md`](informe-final-correcciones.md) | Informe final de correcciones. |
| 2026-11-21 | [`diagnostico-sistema-voces-prompt02.md`](diagnostico-sistema-voces-prompt02.md) | Diagnóstico previo del sistema de voces (PROMPT 02). |
| 2026-11-21 | [`sistema-voces-implementacion.md`](sistema-voces-implementacion.md) | Implementación y robustecimiento del sistema de voces (PROMPT 02). |
| 2026-11-21 | [`motor-audio-continuo.md`](motor-audio-continuo.md) | Rediseño interno y optimización del motor de reproducción continua (PROMPT 03). |
| 2026-11-21 | [`pruebas-integracion.md`](pruebas-integracion.md) | Pruebas de integración y validación. |
| 2026-11-22 | [`analizador-inteligente-codigo.md`](analizador-inteligente-codigo.md) | Detección, léxico, estructura y narración del analizador de código (PROMPT 04). |
| 2026-11-22 | [`reparacion-analizador-prompt04-1.md`](reparacion-analizador-prompt04-1.md) | Reparación integral del analizador inteligente (PROMPT 04.1). |

## 2. Revisión global (2026-11-28)

| Fecha | Informe | Contenido |
|---|---|---|
| 2026-11-28 | [`revision-codigo-2026-11-28.md`](revision-codigo-2026-11-28.md) | Revisión integral de código. |
| 2026-11-28 | [`correcciones-2026-11-28.md`](correcciones-2026-11-28.md) | Correcciones aplicadas tras la revisión con skills. |

## 3. Auditorías y refactors de diciembre (2026-12-08/10)

| Fecha | Informe | Contenido |
|---|---|---|
| 2026-12-08 | [`auditoria-rtf-y-audio-2026-12-08.md`](auditoria-rtf-y-audio-2026-12-08.md) | Auditoría RTF, reproducción de audio y propagación de idioma. |
| 2026-12-08 | [`auditoria-motor-lectura-codigo-2026-12-08.md`](auditoria-motor-lectura-codigo-2026-12-08.md) | Auditoría, corrección y mejora del motor de lectura de código. |
| 2026-12-09 | [`auditoria-continuidad-audio-2026-12-09.md`](auditoria-continuidad-audio-2026-12-09.md) | Auditoría de continuidad del motor de audio (PROMPT 01). |
| 2026-12-09 | [`auditoria-sistema-voces-2026-12-09.md`](auditoria-sistema-voces-2026-12-09.md) | Auditoría y reestructuración del sistema de voces (PROMPT 02). |
| 2026-12-09 | [`auditoria-persistencia-2026-12-09.md`](auditoria-persistencia-2026-12-09.md) | Auditoría y corrección de la persistencia (PROMPT 03). |
| 2026-12-09 | [`pruebas-app-y-ci-2026-12-09.md`](pruebas-app-y-ci-2026-12-09.md) | Pruebas automatizadas de `Lector.App` e integración continua (PROMPT 04). |
| 2026-12-09 | [`refactor-code-structure-parser-2026-12-09.md`](refactor-code-structure-parser-2026-12-09.md) | Refactorización de `CodeStructureParser` (PROMPT 05). |
| 2026-12-09 | [`auditoria-robustez-2026-12-09.md`](auditoria-robustez-2026-12-09.md) | Auditoría de robustez (PROMPT 07). |
| 2026-12-10 | [`auditoria-integral-prompts-01-07-2026-12-10.md`](auditoria-integral-prompts-01-07-2026-12-10.md) | Re-auditoría integral de los siete encargos (continuidad, voces, persistencia, pruebas, refactor, arquitectura, robustez). |

## 4. Arquitectura, deuda técnica, integración y línea base (2026-12-13/18)

| Fecha | Informe | Contenido |
|---|---|---|
| 2026-12-13 | [`auditoria-arquitectura-2026-12-13.md`](auditoria-arquitectura-2026-12-13.md) | Auditoría de arquitectura y correcciones; creación de `Lector.Presentation`. |
| 2026-12-14 | [`auditoria-deuda-tecnica-final.md`](auditoria-deuda-tecnica-final.md) | Informe final de la refactorización de deuda técnica en 11 fases. |
| 2026-12-15 | [`auditoria-arquitectura-2026-12-15.md`](auditoria-arquitectura-2026-12-15.md) | Revisión de arquitectura posterior al refactor profundo. |
| 2026-12-15 | [`redisenio-ui-auditoria-2026-12-15.md`](redisenio-ui-auditoria-2026-12-15.md) | Rediseño integral de UI/UX, fase 1: auditoría. |
| 2026-12-15 | [`refactor-mainviewmodel.md`](refactor-mainviewmodel.md) | Refactor profundo de `MainViewModel` (PROMPT 2). |
| 2026-12-15 | [`refactor-motor-audio.md`](refactor-motor-audio.md) | Refactor del motor de audio, parte Core y CLI (PROMPT 3). |
| 2026-12-15 | [`refactor-motor-audio-plataformas.md`](refactor-motor-audio-plataformas.md) | Refactor del motor de audio, parte de plataformas (PROMPT 3). |
| 2026-12-15 | [`refactor-analizador-codigo.md`](refactor-analizador-codigo.md) | Refactor del analizador, mitad de narradores (PROMPT 4). |
| 2026-12-15 | [`refactor-analizador-lexer-parsers.md`](refactor-analizador-lexer-parsers.md) | Refactor del analizador, mitad lexer/detector/parsers (PROMPT 4). |
| 2026-12-16 | [`auditoria-motor-audio-2026-12-16.md`](auditoria-motor-audio-2026-12-16.md) | Auditoría y modernización del motor de audio (PROMPT 09). |
| 2026-12-16 | [`pruebas-saltos-navegacion-2026-12-16.md`](pruebas-saltos-navegacion-2026-12-16.md) | Pruebas automatizadas de saltos y navegación de audio (PROMPT 11). |
| 2026-12-17 | [`integracion-audio-2026-12-17.md`](integracion-audio-2026-12-17.md) | Pruebas de integración reales del motor de audio en Windows. |
| 2026-12-17 | [`refactor-cli-2026-12-17.md`](refactor-cli-2026-12-17.md) | Refactorización arquitectónica de la CLI. |
| 2026-12-17 | [`auditoria-persistencia-2026-12-17.md`](auditoria-persistencia-2026-12-17.md) | Sistema de persistencia e integridad de datos. |
| 2026-12-18 | [`linea-base-2026-12-18.md`](linea-base-2026-12-18.md) | Línea base verificable (Fase 0): manifiesto, entorno, duraciones y TRX. |
| 2026-12-18 | [`incidente-integridad-git-2026-12-18.md`](incidente-integridad-git-2026-12-18.md) | Incidente de integridad Git por cortes de energía y medidas de prevención. |
| 2026-12-18 | [`auditoria-motor-reproduccion-2026-12-18.md`](auditoria-motor-reproduccion-2026-12-18.md) | Auditoría integral del motor de reproducción. |

## 5. Seguridad, cierre y mantenimiento (2026-12-19/23)

| Fecha | Informe | Contenido |
|---|---|---|
| 2026-12-19 | [`auditoria-integral-seguridad-2026-12-19.md`](auditoria-integral-seguridad-2026-12-19.md) | Auditoría integral de seguridad y robustez; riesgos residuales R-01…R-10. |
| 2026-12-20 | [`auditoria-correccion-2026-12-20.md`](auditoria-correccion-2026-12-20.md) | Auditoría y corrección integral de los pendientes sin hardware. |
| 2026-12-21 | [`cierre-riesgos-2026-12-21.md`](cierre-riesgos-2026-12-21.md) | Cierre de los riesgos residuales R-01, R-02 y R-05. |
| 2026-12-21 | [`cierre-pendientes-2026-12-21.md`](cierre-pendientes-2026-12-21.md) | Cierre de los pendientes internos I-05, I-06, I-09 y B-08; decisión sobre M-03. |
| 2026-12-21 | [`correccion-sqlite-cve-2025-6965-2026-12-21.md`](correccion-sqlite-cve-2025-6965-2026-12-21.md) | Corrección documental: SQLite 3.39.2 en SQLCipher 2.1.11 afectado por CVE-2025-6965; R-11 abierto. |
| 2026-12-22 | [`recuperacion-clave-almacen-2026-12-22.md`](recuperacion-clave-almacen-2026-12-22.md) | Recuperación al arrancar si la clave del almacén no coincide: pantalla que explica el problema y aparta la base sin borrarla. |
| 2026-12-23 | [`arranque-windows-2026-12-23.md`](arranque-windows-2026-12-23.md) | Primera ejecución de la app Windows: Windows App SDK autocontenido (sin Windows App Runtime), ventana abierta; interfaz no pintada por limitación del entorno (OS 17763 < 19041). |
| 2026-12-23 | [`cierre-r11-sqlite3mc-2026-12-23.md`](cierre-r11-sqlite3mc-2026-12-23.md) | Cierre de R-11: `SQLite3MC.PCLRaw.bundle` 2.8.0 con SQLite 3.54.1 en formato SQLCipher 4; verificación completa. |

## 6. Refactor interno y correcciones posteriores a la 1.0.0 (2026-12-24/26)

| Fecha | Informe | Contenido |
|---|---|---|
| 2026-12-25 | [`refactor-extractores-narrador-2026-12-25.md`](refactor-extractores-narrador-2026-12-25.md) | Descomposición de `PdfTextExtractor`, `RtfTextExtractor` y `StatementNarrator` en fachada y colaboradores internos (ADR-0005). |
| 2026-12-26 | [`correccion-auditoria-tecnica-2026-12-26.md`](correccion-auditoria-tecnica-2026-12-26.md) | Corrección incremental del plan de auditoría: CI/SCA MAUI, timeout CLI, conexiones SQLite, ciclo de vida, voces, diagnósticos y empaquetado. |

## 7. Documentos fuera de esta carpeta

- [`../auditoria-tecnica-inicial.md`](../auditoria-tecnica-inicial.md) y
  [`../cambios-aplicados.md`](../cambios-aplicados.md): auditoría inicial y FASES 1–11
  (2026-11-21).
- [`../estado-de-etapas.md`](../estado-de-etapas.md): registro cronológico y estado
  vigente del proyecto.
- [`../../SECURITY_AUDIT.md`](../../SECURITY_AUDIT.md): resumen vigente de seguridad.
