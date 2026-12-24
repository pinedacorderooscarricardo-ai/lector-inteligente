# Documentación de Lector Inteligente

Índice y convenciones. Última revisión: 2026-12-21.

## 1. Dónde está el estado vigente

Estos son los documentos que describen **cómo está el proyecto hoy**. Si alguno
contradice a un documento fechado, vale el vigente.

| Pregunta | Documento |
|---|---|
| ¿Qué es el proyecto y cómo se compila? | [`../README.md`](../README.md) |
| ¿Cómo se usa la aplicación? | [`guia-de-uso.md`](guia-de-uso.md) |
| ¿Qué está hecho, compilado y verificado? | [`estado-de-etapas.md`](estado-de-etapas.md) (registro; la cifra vigente vive en el `README.md` raíz) |
| ¿Dónde está un informe concreto? | [`informes/README.md`](informes/README.md) (índice de los informes fechados) |
| ¿Qué se ha auditado y corregido en seguridad? | [`../SECURITY_AUDIT.md`](../SECURITY_AUDIT.md) y política en [`../SECURITY.md`](../SECURITY.md) |
| ¿Cómo está organizado el código? | [`../ARCHITECTURE.md`](../ARCHITECTURE.md) y [`arquitectura/ARQUITECTURA.md`](arquitectura/ARQUITECTURA.md) |
| ¿Cómo se organizan las pruebas y qué garantiza cada nivel? | [`../TESTING.md`](../TESTING.md) y [`arquitectura/pruebas.md`](arquitectura/pruebas.md) |
| ¿Cómo se publica y se verifica la distribución? | [`../RELEASE.md`](../RELEASE.md) |
| ¿Cómo funciona y se protege la base local? | [`../DATABASE.md`](../DATABASE.md) |
| ¿Qué cambió en cada versión? | [`../CHANGELOG.md`](../CHANGELOG.md) |
| ¿Cómo funciona la consola? | [`arquitectura/cli.md`](arquitectura/cli.md) |
| ¿Qué puede hacer el TTS en cada plataforma? | [`multiplataforma-voces.md`](multiplataforma-voces.md) |
| ¿Qué decisiones arquitectónicas se tomaron y por qué? | [`arquitectura/ADR-0001`](arquitectura/ADR-0001-stack-y-arquitectura.md), [`ADR-0002`](arquitectura/ADR-0002-analisis-de-codigo.md), [`ADR-0003`](arquitectura/ADR-0003-sistema-de-audio.md), [`ADR-0004`](arquitectura/ADR-0004-descomposicion-localstore.md) |

## 2. Convenciones

- **Un documento fechado es una instantánea histórica.** Los informes de
  `informes/` conservan las cifras de pruebas, hallazgos y pendientes de su fecha;
  no se reescriben al cambiar el código. Las cifras antiguas son histórico, no
  estado actual.
- **Las cifras de pruebas no se duplican.** El conteo vigente está en el
  `README.md` raíz y en los TRX de cada ejecución; `arquitectura/pruebas.md`
  explica la organización sin fijar números.
- **Rutas relativas.** Los enlaces entre documentos son relativos al propio
  documento; al mover un documento hay que actualizar los enlaces que lo citan.
- **El código manda sobre la documentación.** Toda afirmación de estado debería
  poder contrastarse con una compilación, una prueba o el propio código.

## 3. Estructura

```
docs/
├── README.md                     Este índice
├── guia-de-uso.md                Manual de usuario de la app y la consola
├── estado-de-etapas.md           Registro cronológico del estado, etapa a etapa
├── multiplataforma-voces.md      Matriz de capacidades TTS por plataforma
├── diseno-interfaz.md            Borrador de diseño de UI (histórico, con actualizaciones)
├── auditoria-tecnica-inicial.md   Auditoría inicial (2026-11-21)
├── cambios-aplicados.md          Registro de las FASES 1–11 iniciales (2026-11-21)
├── arquitectura/                 Mapa de capas, pruebas, CLI y ADR
├── entorno/                      Análisis del entorno de desarrollo (2026-11-21)
├── informes/                    Informes fechados de auditorías, refactors y verificaciones (índice en informes/README.md)
├── referencias/                 Imágenes de referencia del diseño de interfaz
└── superpowers/                 Especificaciones y planes de trabajo (2026-11-29)
```

Las carpetas son cronológicas: `informes/` recoge cada revisión con su fecha en el
contenido (y muchas veces en el nombre) y es donde queda la evidencia detallada.
Los documentos de `arquitectura/`, la guía de uso y los índices se mantienen al día;
el `plan-mejora-arquitectura-2026-11-29.md` de esa carpeta es histórico por estar
fechado.
