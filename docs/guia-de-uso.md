# Guía de uso de Lector Inteligente

**Fecha:** 2026-12-21
**Alcance:** aplicación MAUI para Android y Windows, y consola de Windows.
Esta guía explica cómo usar el producto; para compilarlo o probarlo, ver el
[`README.md`](../README.md). El estado verificado de cada plataforma vive en
[`estado-de-etapas.md`](estado-de-etapas.md) y la matriz de capacidades TTS por
plataforma en [`multiplataforma-voces.md`](multiplataforma-voces.md).

Lector Inteligente lee en voz alta texto, documentos y código fuente. Funciona sin
conexión a Internet: el texto no se envía a ningún servicio remoto.

## 1. Pantallas y navegación

La app tiene cinco secciones. En Windows se presentan como panel lateral; en Android,
como barra de pestañas.

| Sección | Para qué sirve |
|---|---|
| **Leer** | Editor del texto o documento actual y reproductor. Es la pantalla principal. |
| **Voces** | Voz activa, velocidad, volumen, tono y perfiles de voz guardados. |
| **Código** | Interruptores de modo de código y símbolos, y opciones avanzadas de lectura. |
| **Configuración** | Todas las preferencias por categorías y el tema claro/oscuro. |
| **Historial** | Documentos importados recientemente; permite abrirlos de nuevo o borrarlos. |

Todas las secciones comparten el mismo estado: un cambio de voz o de modo en
Configuración se refleja al momento en Leer, Voces y Código, y se guarda solo.

## 2. Leer un texto

1. Pega el texto en el editor (o usa **Pegar** para traerlo del portapapeles).
2. Pulsa el botón de reproducción (▶) del reproductor inferior.
3. Pausa o reanuda con el mismo botón (⏸/▶), detén con **■** y salta de fragmento con
   **«** / **»**.

La tarjeta del editor muestra el nombre del documento actual (o su estado si es
texto libre), su tamaño y formato, y las estadísticas de palabras y caracteres. El
tamaño del texto se ajusta con **A−** / **A+**.
**Limpiar** vacía el editor. Mientras se importa un documento o se actualizan las
voces aparece un indicador de progreso y los botones que dependen de ello se
deshabilitan.

### Controles del reproductor

| Control | Qué hace |
|---|---|
| **«** | Salta al fragmento anterior. |
| **▶ / ⏸** | Reproduce o pausa; al reanudar continúa donde se quedó. |
| **■** | Detiene la lectura y libera el audio en curso. |
| **»** | Salta al fragmento siguiente. |
| Barra de progreso | Avance de la lectura, con posición / duración y porcentaje. |
| Estado y texto actual | Estado del motor (Preparando, Reproduciendo, En pausa, Detenido…) y el fragmento que se está leyendo. |

Texto y código usan el mismo motor: un documento largo se segmenta sin cortar
palabras y se reproduce de forma continua.

## 3. Importar documentos

**Abrir** lanza el selector de archivos del sistema. El documento original no se
modifica; el texto extraído se carga en el editor.

| Tipo | Extensiones |
|---|---|
| Texto plano y datos | `.txt`, `.md`, `.markdown`, `.csv`, `.log`, `.json`, `.xml`, `.html`, `.htm`, `.css`, `.ini`, `.cfg`, `.yml`, `.yaml` |
| Código fuente | `.py`, `.js`, `.ts`, `.jsx`, `.tsx`, `.java`, `.c`, `.h`, `.cpp`, `.hpp`, `.cs`, `.php`, `.sql`, `.sh`, `.bash`, `.zsh` |
| Documentos | `.pdf`, `.docx`, `.epub`, `.rtf` |

Notas:

- El encabezado conserva el nombre, tamaño y formato del archivo importado mientras
  no edites el texto.
- Cada importación se anota en el **Historial** con su ruta de origen.
- El extractor de PDF lee texto normal y fuentes con mapa Unicode; **no** procesa
  escaneos (imágenes) ni PDF cifrados, y lo indica con un mensaje claro si el
  archivo no es legible.
- Si el archivo tiene una codificación de texto poco habitual, se detectan las
  marcas BOM habituales; sin marca se interpreta como UTF-8 y se recurre a
  Windows-1252 si hace falta.

## 4. Modos de lectura

En **Leer** (y en **Código**) hay dos interruptores principales, independientes:

- **Modo de código**: interpreta el contenido como código fuente (detecta el
  lenguaje y narra su estructura en lugar de leerlo como prosa).
- **Símbolos**: lee los símbolos en voz alta según el modo elegido. Si está
  desactivado, los símbolos se conservan tal cuales.

El botón **Opciones ▾** de la tarjeta «Lectura inteligente» despliega los selectores
avanzados:

| Ajuste | Valores | Qué significa |
|---|---|---|
| Narración del código | `Natural`, `Explicación`, `Técnico` | Frases comprensibles, explicación del propósito de cada instrucción o lectura literal de reserva. |
| Símbolos | `Omit`, `Interpret`, `Literal` | Omitir símbolos no informativos, interpretarlos según el contexto o pronunciarlos exactamente. (Requiere el interruptor de símbolos.) |
| Emojis | `Omit`, `Interpret` | Ignorarlos o narrarlos con su nombre. |
| Números | `Contextual`, `Digits`, `Verbatim` | Interpretar según el contexto (fechas, horas, porcentajes), leer dígito a dígito o conservar el texto tal cual. |
| Idioma del texto | `Español`, `English` | Idioma del procesamiento lingüístico; no cambia la voz seleccionada. |
| Lenguaje del código | `Automático`, `Python`, `C#`, `Java`, `JavaScript`, `TypeScript`, `C`, `C++`, `SQL`, `CSS`, `HTML`, `PHP`, `JSON`, `XML`, `Bash`, `Ruby`, `Go`, `Rust`, `Texto` | Fuerza el lenguaje cuando la detección automática no basta. En `Automático` se detecta por el contenido y por la extensión del documento importado. |

La detección de lenguaje es heurística y no se declara «completa» para ningún
lenguaje: si no hay evidencia suficiente, el contenido se trata como texto normal.
El código del usuario **nunca se ejecuta**.

## 5. Voces y reproducción

En **Voces** (y en Configuración) puedes:

- Elegir la **voz** de la lista. Solo se ofrecen las voces del sistema verificadas
  en este dispositivo: cada una se comprueba generando una síntesis de prueba.
- Activar **Solo voces locales** para excluir las voces que pueden requerir
  Internet. La pastilla de la cabecera indica «Modo Offline» o «Todas las voces».
- Ajustar **velocidad** (0.1×–5.0×), **volumen** (0 %–100 %) y **tono** (0.0–2.0).
  La consola SAPI 5 no aplica el tono aunque conserve el valor.
- Pulsar **Actualizar voces** (⟳) para volver a verificar el catálogo instalado.
- Ver el estado de la voz seleccionada y el detalle de por qué una voz no está
  disponible.

Cambiar de voz o de perfil durante una lectura se rechaza: detén primero la
reproducción.

### Perfiles de voz

Un perfil guarda una voz junto con su velocidad, volumen y tono. En la tarjeta
«Perfiles de voz»:

| Botón | Acción |
|---|---|
| **Nuevo** / **Preparar un perfil nuevo** | Prepara un perfil vacío sin sobrescribir el actual. |
| **Guardar** | Guarda el perfil con el nombre escrito en el campo «Nombre». |
| **Aplicar** | Aplica la voz y los parámetros del perfil seleccionado. |
| **Duplicar** | Crea una copia del perfil seleccionado. |
| **Eliminar** | Borra el perfil seleccionado. |

Los perfiles y preferencias se guardan en una base de datos local (SQLite) cifrada
en reposo, cuya clave protege el sistema operativo (DPAPI en Windows, Keystore en
Android), y se restauran al volver a abrir la app. El tema claro/oscuro es la única
preferencia que sigue en el almacén propio de la interfaz.

## 6. Configuración

Agrupa todas las preferencias: **Lectura** (narración del código, idioma, emojis,
números), **Voces** (voz, filtro offline, velocidad, volumen, tono), **Símbolos**
(interruptor y modo), **Modo de código**, **Apariencia** (tema claro/oscuro y tamaño
del texto del editor) y **Sistema** (estado offline y «Acerca de»).

Los cambios se guardan automáticamente. Para cambiar de voz o refrescar el catálogo,
detén primero la lectura.

## 7. Historial

Guarda los documentos importados recientemente con su título, ruta de origen,
formato y fecha. Cada entrada ofrece:

- **Abrir**: vuelve a importar el archivo desde su ruta (solo funciona si el archivo
  sigue en el mismo sitio).
- **Eliminar**: borra esa entrada del historial.
- **Limpiar todo**: borra el historial completo; las copias de seguridad internas
  del almacén se eliminan también para no conservar lo que acabas de borrar.

Borrar el historial no borra los archivos originales.

## 8. Sin conexión

- La app no usa servicios remotos para leer: el texto se procesa y se sintetiza en
  el dispositivo.
- Una voz solo se marca como local tras una síntesis de prueba real. Las voces de
  red se excluyen con «Solo voces locales».
- Que el nombre de una voz SAPI contenga «Online» es solo una pista conservadora para
  excluirla del modo sin conexión: nunca se usa para marcarla como local. La etiqueta
  «local» exige siempre que la prueba real de síntesis haya generado audio válido en
  ese dispositivo.
- El motor TTS del sistema puede necesitar Internet la primera vez para descargar
  una voz; eso depende del sistema operativo y del fabricante, no de la app.
- En Windows la voz de la consola es SAPI 5; en la app, WinRT. En Android, el motor
  TTS del sistema (incluidos motores de terceros instalados).

El diagnóstico de errores registra el nombre del archivo afectado, nunca su
contenido.

## 9. Atajos y consola

La app no define atajos de teclado propios: usa los controles en pantalla y la
navegación estándar de cada plataforma (pestañas en Android, panel lateral en
Windows).

La consola de Windows (`src/Lector.Cli`), pensada para uso rápido y pruebas, acepta
comandos con alias en inglés:

| Comando | Alias | Descripción |
|---|---|---|
| `leer <texto>` | `read` | Procesa y lee el texto. |
| `preparar <texto>` | `prepare` | Muestra el texto hablado sin reproducir. |
| `archivo <ruta>` | `importar`, `file` | Importa un documento y lo lee. |
| `voces` | `voices` | Lista las voces del catálogo. |
| `voz <nombre>` | `voice` | Selecciona voz por id, nombre o cultura. |
| `velocidad <n>` | `rate` | Velocidad 0.5–2.0. |
| `volumen <n>` | `volume` | Volumen 0–100. |
| `pausa` / `reanudar` / `detener` | `pause` / `resume` / `stop` | Control de la lectura. |
| `estado` | `status` | Estado del reproductor. |
| `ayuda` | `help`, `-h`, `--help` | Ayuda generada del registro. |
| `salir` | `exit`, `q` | Termina la consola. |

Opciones por comando: `-n`/`--sin-hablar`, `--hablar`, `--codigo`, `--texto`,
`--modo-codigo`, `--simbolos`, `--numeros`, `--emojis`, `--cultura`, `--voz`,
`--velocidad`, `--volumen`, `--guardar` y `--lenguaje`/`--language`. El detalle está
en [`arquitectura/cli.md`](arquitectura/cli.md).

Cada lectura tiene un máximo de 30 minutos en total, configurable con
`LECTOR_CLI_TIMEOUT_MINUTES` (minutos decimales positivos). Si se agota, la lectura se
detiene y la consola no interactiva devuelve código `1`. Los errores públicos se
muestran sin rutas locales ni detalles internos; para obtener el detalle técnico de
los diagnósticos en `stderr` hay que activar expresamente
`LECTOR_CLI_DIAGNOSTICO_DETALLADO` (`1`, `true`, `si`/`sí` o `yes`).

## 10. Problemas frecuentes

| Síntoma | Qué probar |
|---|---|
| No aparece ninguna voz | Pulsa **Actualizar voces**; comprueba que el sistema tiene voces TTS instaladas y que no estás en modo offline con ninguna voz verificada. |
| Una voz está instalada pero no se puede leer | La verificación por síntesis falló o la voz requiere Internet; el detalle aparece bajo el selector. |
| No puedo cambiar de voz | Detén la lectura primero. |
| La app de Windows no arranca desde la carpeta de compilación | Es *unpackaged*: instala el Windows App Runtime 1.8 y define `DOTNET_ROOT`, o usa el instalador de `installer/`. |
| El documento no se importa | Comprueba la extensión y que el PDF no sea un escaneo, esté cifrado o carezca de mapa Unicode. |

## 11. Dónde seguir leyendo

- [`../README.md`](../README.md) — qué es el proyecto y cómo compilarlo.
- [`README.md`](README.md) — índice de toda la documentación.
- [`estado-de-etapas.md`](estado-de-etapas.md) — qué está hecho y verificado, con evidencia.
- [`multiplataforma-voces.md`](multiplataforma-voces.md) — capacidades TTS por plataforma.
- [`arquitectura/ARQUITECTURA.md`](arquitectura/ARQUITECTURA.md) — organización del código.
- [`../SECURITY_AUDIT.md`](../SECURITY_AUDIT.md) — auditoría de seguridad y riesgos residuales.
