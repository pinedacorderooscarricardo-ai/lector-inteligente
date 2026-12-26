# Lector Inteligente

Lector de texto a voz con procesamiento lingüístico e interpretación de código fuente,
para Android y Windows. Funciona sin conexión a Internet.

## Estado del proyecto

El proyecto se desarrolla por etapas. El estado real (verificado frente a documentado)
se mantiene en [`docs/estado-de-etapas.md`](docs/estado-de-etapas.md). El índice de
toda la documentación está en [`docs/README.md`](docs/README.md).

## Estructura

```
LectorInteligente/
├── src/
│   ├── Lector.Shared/         Modelos y enumeraciones compartidas
│   ├── Lector.Core/           Lógica pura (sin MAUI ni plataforma)
│   │   ├── Abstractions/      Contratos de dominio y de aplicación
│   │   ├── Audio/             Sondeo de audio, temporales acotados y lectura posicional de streams
│   │   ├── IO/                Escritura atómica de archivos
│   │   ├── TextProcessing/
│   │   ├── SymbolProcessing/
│   │   ├── NumberProcessing/
│   │   ├── EmojiProcessing/
│   │   ├── CodeAnalysis/
│   │   ├── Speech/
│   │   ├── Reading/
│   │   └── Configuration/
│   ├── Lector.Presentation/   ViewModels y coordinadores MVVM (net10.0, sin MAUI)
│   ├── Lector.Infrastructure/ Adaptadores: SQLite, voces, documentos
│   ├── Lector.Cli/            Consola sin conexión (SAPI de Windows)
│   └── Lector.App/            Aplicación .NET MAUI (Android + Windows)
│       └── Speech/            Adaptadores nativos: WindowsSpeech*, AndroidSpeech*
├── tests/
│   ├── Lector.Core.Tests/     Pruebas xUnit del núcleo
│   ├── Lector.Infrastructure.Tests/  Pruebas de SQLite, voces y documentos
│   ├── Lector.Cli.Tests/      Pruebas de comandos, despacho, servicios y presentación de la consola
│   ├── Lector.App.Tests/      Pruebas de Lector.Presentation (fakes, sin UI real)
│   ├── Lector.Integration.Core/      Integración del motor real (TTS sintético)
│   ├── Lector.Integration.Windows/   Adaptadores Windows reales (clase B/D)
│   ├── Lector.Integration.Support/   Arnés de evidencia para integración
│   ├── Lector.TestSupport/    Esperas acotadas y temporales compartidos
│   └── Lector.Benchmarks/     Banco de rendimiento manual (no es suite de CI)
├── docs/
│   ├── README.md             Índice de la documentación
│   ├── guia-de-uso.md        Manual de usuario de la app y la consola
│   ├── arquitectura/         Arquitectura, ADR, pruebas y CLI
│   ├── informes/             Informes fechados (histórico)
│   ├── entorno/              Análisis del entorno de desarrollo
│   ├── referencias/          Imágenes de referencia del diseño
│   └── superpowers/          Especificaciones y planes de trabajo
├── installer/                Instalador de Windows (Inno Setup)
├── scripts/                  Verificación, cobertura, empaquetado y línea base
└── .github/workflows/        Integración continua
```

## Principios

1. El núcleo no depende de la UI ni de la plataforma; la presentación solo depende de
   contratos y modelos, nunca de los adaptadores.
2. El código del usuario nunca se ejecuta para narrarlo.
3. Texto y código usan el mismo motor de reproducción.
4. La segmentación no divide palabras ni introduce pausas artificiales.
5. Ninguna voz dependiente de la nube se presenta como compatible con offline.

## Compilación y pruebas

Requiere .NET SDK (canal LTS), los workloads `maui-android` y `maui-windows`,
JDK 17 y Android SDK 36 para compilar las aplicaciones.

```powershell
# En este equipo el SDK se instaló en el perfil (sin administrador):
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"

dotnet --version                 # 10.0.404 (verificado); TFM objetivo: net10.0
dotnet restore src/Lector.Presentation/Lector.Presentation.csproj --locked-mode  # ✅ lock sin paquetes MAUI
dotnet build src/Lector.Core/Lector.Core.csproj          # ✅ verificado 2026-12-23
dotnet build src/Lector.Presentation/Lector.Presentation.csproj      # ✅ verificado 2026-12-23 (0 paquetes, sin MAUI)
dotnet build src/Lector.Infrastructure/Lector.Infrastructure.csproj  # ✅ verificado 2026-12-23 (SQLite3MC 2.8.0, SQLite 3.54.1)
dotnet build src/Lector.Cli/Lector.Cli.csproj                       # ✅ verificado 2026-12-23
dotnet build src/Lector.App/Lector.App.csproj -f net10.0-android -c Debug -warnaserror             # ✅ verificado 2026-12-23
dotnet build src/Lector.App/Lector.App.csproj -f net10.0-windows10.0.19041.0 -c Release -warnaserror # ✅ verificado 2026-12-22 (XamlC incluido); Debug re-verificado 2026-12-23
dotnet test tests/Lector.Core.Tests/Lector.Core.Tests.csproj         # ✅ 762/762
dotnet test tests/Lector.Infrastructure.Tests/Lector.Infrastructure.Tests.csproj  # ✅ 213/213 (incluye guardas de R-11: SQLite 3.54.1 y formato SQLCipher 4)
dotnet test tests/Lector.Cli.Tests/Lector.Cli.Tests.csproj          # ✅ 99/99 (refactor de la CLI 2026-12-17; revisión profunda 2026-12-21)
dotnet test tests/Lector.App.Tests/Lector.App.Tests.csproj          # ✅ 155/155
dotnet test tests/Lector.Integration.Core/Lector.Integration.Core.csproj  # ✅ 21/21
# Total: 1250 (2026-12-23, re-ejecutado en esta máquina) = 762 + 213 + 99 + 155 + 21, sin eliminar ninguna
# prueba previa. Las cifras anteriores (1042, 1160, 1217, 1248…) quedan como histórico en
# docs/informes/; la organización vigente de las pruebas está en docs/arquitectura/pruebas.md.
```

Para Android, `scripts/verificar.ps1` configura automáticamente `JAVA_HOME`,
`ANDROID_HOME` y el `PATH` cuando detecta el JDK 17 y el SDK en el perfil del usuario.

También está disponible `scripts/verificar.ps1`, que ejecuta estas comprobaciones
(incluida la consola y sus pruebas) y limpia `bin/` y `obj/` antes de compilar para
evitar artefactos obsoletos de compilaciones anteriores.

`scripts/empaquetar.ps1` crea el ZIP de código fuente con una lista positiva de
carpetas y archivos, en una carpeta temporal de staging: no modifica el árbol de
trabajo y excluye `.git`, `.vs`, `bin`, `obj`, `TestResults`, `tests/artifacts`,
logs, instaladores, APK/AAB y binarios. Antes de entregar el ZIP comprueba que no
contenga entradas excluidas ni patrones de secretos, inspecciona sus entradas y
muestra el SHA-256:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\empaquetar.ps1 -OutputPath C:\ruta\LectorInteligente-Fuentes.zip
```

Las instrucciones de instalación del entorno están en
[`docs/entorno/analisis-inicial.md`](docs/entorno/analisis-inicial.md).

## Contribuir

Las convenciones de entorno, pruebas, documentación, commits y seguridad para
aportar cambios están en [`CONTRIBUTING.md`](CONTRIBUTING.md). Los documentos de
referencia rápidos son [`ARCHITECTURE.md`](ARCHITECTURE.md),
[`SECURITY.md`](SECURITY.md), [`TESTING.md`](TESTING.md),
[`DATABASE.md`](DATABASE.md), [`RELEASE.md`](RELEASE.md) y
[`CHANGELOG.md`](CHANGELOG.md).

## Uso rápido

La guía completa de la aplicación (pantallas, importación de documentos, modos de
lectura, voces, perfiles e historial) está en
[`docs/guia-de-uso.md`](docs/guia-de-uso.md).

### Requisitos por plataforma

| Plataforma | Para compilar | Para ejecutar |
|---|---|---|
| Windows (app y consola) | .NET SDK 10 (LTS) y workload `maui-windows` | Consola: SAPI 5. App: el Windows App SDK viaja con la app (autocontenido); el build de desarrollo necesita `DOTNET_ROOT` (ver limitaciones) |
| Android | workload `maui-android`, JDK 17 y Android SDK 36 | Dispositivo o emulador (validación pendiente) |
| Núcleo y pruebas | .NET SDK 10 | — |

En este equipo el SDK se instaló en el perfil:
`$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"`.

### Consola (solo Windows)

Usa SAPI 5 y no necesita la app MAUI:

```powershell
dotnet run --project src/Lector.Cli
```

Comandos: `leer <texto>`, `preparar <texto>`, `archivo <ruta>`, `voces`, `voz <nombre>`,
`velocidad <n>`, `volumen <n>`, `pausa`, `reanudar`, `detener`, `estado`, `ayuda`,
`salir` (con alias en inglés: `read`, `file`, `voices`…). Opciones por comando:
`-n`/`--sin-hablar`, `--hablar`, `--codigo`, `--texto`, `--modo-codigo`, `--simbolos`,
`--numeros`, `--emojis`, `--cultura`, `--voz`, `--velocidad`, `--volumen`, `--guardar`
y `--lenguaje`/`--language`. El detalle está en
[`docs/arquitectura/cli.md`](docs/arquitectura/cli.md).

### Aplicación de Windows

Compílala con el comando de la sección anterior; el ejecutable queda en
`src/Lector.App/bin/<configuración>/net10.0-windows10.0.19041.0/win-x64/Lector.App.exe`.
Es *unpackaged*: desde el 2026-12-23 el proyecto incluye el Windows App SDK en la
salida (`WindowsAppSDKSelfContained`), así que no hace falta instalar el Windows App
Runtime; `DOTNET_ROOT` solo es necesario para el build de desarrollo, que no es
autocontenido en .NET (la publicación del instalador sí: `--self-contained true`).
El instalador de Inno Setup está en `installer/LectorInteligente.iss`.

### Aplicación de Android

La compilación genera el APK; instálalo en un dispositivo o emulador con Android SDK 36.
Las pruebas de audio real siguen pendientes por falta de dispositivo autorizado.

## Limitaciones conocidas

- El análisis de código usa un analizador léxico (ver ADR-0002), no un AST de Tree-sitter.
  Las construcciones muy anidadas pueden narrarse en modo técnico.
- El catálogo de emojis cubre los emojis frecuentes; los desconocidos se narran como "emoji".
- La síntesis con búfer usa `Windows.Media.SpeechSynthesis` en Windows y
  `TextToSpeech.SynthesizeToFile` en Android (temporales acotados). `Lector.App`
  compila para Android y Windows con 0 advertencias (`-warnaserror`) desde el
  2026-12-07 (Release de Windows re-verificado el 2026-12-20, XamlC incluido); la
  ejecución en dispositivo/emulador y la medición de audio real
  siguen pendientes porque no hay dispositivo conectado. Ver
  `docs/estado-de-etapas.md`.
- El extractor de PDF propio cubre texto con `FlateDecode` y fuentes simples
  (Type1/TrueType con codificación estándar). También interpreta el mapa
  `/ToUnicode` de fuentes Type0 (códigos de uno o dos bytes, `bfchar`/`bfrange`
  y mapas comprimidos con `FlateDecode`). Rechaza con un error claro los PDF
  con Type0 sin un mapa utilizable; no procesa escaneos ni PDF cifrados.
- La verificación de voces offline exige una síntesis de prueba real por voz y valida el
  búfer generado. La prueba captura y restaura voz, velocidad, tono y volumen anteriores
  del motor; en SAPI 5 el tono se conserva en el estado pero el motor no lo aplica a la
  síntesis. El detalle está en
  [`sistema-voces-implementacion.md`](docs/informes/sistema-voces-implementacion.md).
- La continuidad se ha mejorado con pregeneración y un reproductor persistente, pero los
  silencios reales entre fragmentos no se han medido: requiere prueba en dispositivo.
- El ejecutable Windows se genera *unpackaged* y lleva el Windows App SDK embebido
  (no exige el Windows App Runtime instalado). El build de desarrollo, no
  autocontenido en .NET, necesita `DOTNET_ROOT`. En este equipo (Windows build
  17763, por debajo del mínimo declarado 10.0.19041.0) la ventana abre pero el
  contenido MAUI no se pinta; se reprodujo con una plantilla MAUI oficial, así que
  es una limitación del entorno, no de la app (ver
  [`docs/informes/arranque-windows-2026-12-23.md`](docs/informes/arranque-windows-2026-12-23.md)).

El detalle de la auditoría vigente y sus correcciones está en
[`SECURITY_AUDIT.md`](SECURITY_AUDIT.md); el de la refactorización de deuda técnica
(11 fases, evidencia antes/después y deuda aceptada) en
[`docs/informes/auditoria-deuda-tecnica-final.md`](docs/informes/auditoria-deuda-tecnica-final.md);
los informes fechados en [`docs/informes/`](docs/informes/) conservan el estado
histórico de cada revisión.
