# Lector Inteligente

Lector de texto a voz con procesamiento lingüístico e interpretación de código fuente,
para Android y Windows. Funciona sin conexión a Internet.

## Estado del proyecto

El proyecto se desarrolla por etapas. El estado real (verificado frente a documentado)
se mantiene en [`docs/estado-de-etapas.md`](docs/estado-de-etapas.md).

## Estructura

```
LectorInteligente/
├── src/
│   ├── Lector.Shared/         Modelos y enumeraciones compartidas
│   ├── Lector.Core/           Lógica pura (sin MAUI ni plataforma)
│   │   ├── Audio/             Temporales acotados para adaptadores nativos
│   │   ├── TextProcessing/
│   │   ├── SymbolProcessing/
│   │   ├── NumberProcessing/
│   │   ├── EmojiProcessing/
│   │   ├── CodeAnalysis/
│   │   ├── Speech/
│   │   ├── Reading/
│   │   └── Configuration/
│   ├── Lector.Infrastructure/ Adaptadores: SQLite, voces, documentos
│   ├── Lector.Cli/            Consola sin conexión (SAPI de Windows)
│   └── Lector.App/            Aplicación .NET MAUI (Android + Windows)
│       └── Speech/            Adaptadores nativos: WindowsSpeech*, AndroidSpeech*
├── tests/
│   ├── Lector.Core.Tests/     Pruebas xUnit del núcleo
│   ├── Lector.Infrastructure.Tests/  Pruebas de SQLite, voces y documentos
│   └── Lector.Cli.Tests/      Pruebas del parseo de línea de comandos
└── docs/
    ├── arquitectura/          Decisiones arquitectónicas (ADR)
    └── entorno/               Análisis del entorno de desarrollo
```

## Principios

1. El núcleo no depende de la UI ni de la plataforma.
2. El código del usuario nunca se ejecuta para narrarlo.
3. Texto y código usan el mismo motor de reproducción.
4. La segmentación no divide palabras ni introduce pausas artificiales.
5. Ninguna voz dependiente de la nube se presenta como compatible con offline.

## Compilación y pruebas

Requiere .NET SDK (canal LTS) y workloads `maui` y `android` para las aplicaciones.

```powershell
# En este equipo el SDK se instaló en el perfil (sin administrador):
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"

dotnet --version                 # 10.0.404 (verificado); TFM objetivo: net10.0
dotnet build src/Lector.Core/Lector.Core.csproj          # ✅ verificado
dotnet build src/Lector.Infrastructure/Lector.Infrastructure.csproj  # ✅ verificado
dotnet build src/Lector.Cli/Lector.Cli.csproj                       # ✅ verificado
dotnet test tests/Lector.Core.Tests/Lector.Core.Tests.csproj         # ✅ 230/230
dotnet test tests/Lector.Infrastructure.Tests/Lector.Infrastructure.Tests.csproj  # ✅ 46/46
dotnet test tests/Lector.Cli.Tests/Lector.Cli.Tests.csproj          # ✅ 14/14
```

También está disponible `scripts/verificar.ps1`, que ejecuta estas comprobaciones
(incluida la consola y sus pruebas). `scripts/empaquetar.ps1` elimina `bin/` y `obj/`
antes de crear el zip del código fuente.

Las instrucciones de instalación del entorno están en
[`docs/entorno/analisis-inicial.md`](docs/entorno/analisis-inicial.md).

## Limitaciones conocidas

- El análisis de código usa un analizador léxico (ver ADR-0002), no un AST de Tree-sitter.
  Las construcciones muy anidadas pueden narrarse en modo técnico.
- El catálogo de emojis cubre los emojis frecuentes; los desconocidos se narran como "emoji".
- La síntesis con búfer usa `Windows.Media.SpeechSynthesis` en Windows y
  `TextToSpeech.SynthesizeToFile` en Android (temporales acotados). No se han podido
  compilar ni probar en dispositivo: los workloads `maui`/`android` y el JDK no están
  instalados en este entorno. Ver `docs/estado-de-etapas.md`.
- El extractor de PDF propio cubre texto con `FlateDecode` y fuentes simples
  (Type1/TrueType con codificación estándar). Rechaza con un error claro los PDF
  con codificación Identity-H y los Type0 sin mapa `/ToUnicode`, porque no
  interpreta CMaps; no procesa escaneos ni PDF cifrados.
- La verificación de voces offline exige una síntesis de prueba real por voz y valida el
  búfer generado. La prueba restaura voz, velocidad, tono y volumen anteriores del motor.
  El detalle está en [`sistema-voces-implementacion.md`](docs/informes/sistema-voces-implementacion.md).
- La continuidad se ha mejorado con pregeneración y un reproductor persistente, pero los
  silencios reales entre fragmentos no se han medido: requiere prueba en dispositivo.

El detalle de la última auditoría y sus correcciones está en [`docs/informes/`](docs/informes/).
