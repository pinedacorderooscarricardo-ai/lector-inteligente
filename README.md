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
│   │   ├── Audio/             Temporales acotados para adaptadores nativos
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
└── docs/
    ├── README.md             Índice de la documentación
    ├── arquitectura/         Arquitectura, ADR, pruebas y CLI
    ├── informes/             Informes fechados (histórico)
    ├── entorno/              Análisis del entorno de desarrollo
    ├── referencias/          Imágenes de referencia del diseño
    └── superpowers/          Especificaciones y planes de trabajo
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
dotnet build src/Lector.Core/Lector.Core.csproj          # ✅ verificado 2026-12-15
dotnet build src/Lector.Presentation/Lector.Presentation.csproj      # ✅ verificado 2026-12-15 (0 paquetes, sin MAUI)
dotnet build src/Lector.Infrastructure/Lector.Infrastructure.csproj  # ✅ verificado 2026-12-15
dotnet build src/Lector.Cli/Lector.Cli.csproj                       # ✅ verificado 2026-12-15
dotnet build src/Lector.App/Lector.App.csproj -f net10.0-android -c Debug -warnaserror             # ✅ verificado 2026-12-16
dotnet build src/Lector.App/Lector.App.csproj -f net10.0-windows10.0.19041.0 -c Release -warnaserror # ✅ verificado 2026-12-20 (XamlC incluido)
dotnet test tests/Lector.Core.Tests/Lector.Core.Tests.csproj         # ✅ 761/761
dotnet test tests/Lector.Infrastructure.Tests/Lector.Infrastructure.Tests.csproj  # ✅ 196/196
dotnet test tests/Lector.Cli.Tests/Lector.Cli.Tests.csproj          # ✅ 96/96 (refactor de la CLI 2026-12-17)
dotnet test tests/Lector.App.Tests/Lector.App.Tests.csproj          # ✅ 146/146
dotnet test tests/Lector.Integration.Core/Lector.Integration.Core.csproj  # ✅ 21/21
# Total: 1220 (2026-12-21) = 761 + 196 + 96 + 146 + 21, sin eliminar ninguna
# prueba previa. Las cifras anteriores (1042, 1160, 1217…) quedan como histórico en
# docs/informes/; el detalle vigente está en docs/arquitectura/pruebas.md.
```

Para Android, `scripts/verificar.ps1` configura automáticamente `JAVA_HOME`,
`ANDROID_HOME` y el `PATH` cuando detecta el JDK 17 y el SDK en el perfil del usuario.

También está disponible `scripts/verificar.ps1`, que ejecuta estas comprobaciones
(incluida la consola y sus pruebas) y limpia `bin/` y `obj/` antes de compilar para
evitar artefactos obsoletos de compilaciones anteriores. `scripts/empaquetar.ps1`
elimina `bin/` y `obj/` antes de crear el zip del código fuente.

Las instrucciones de instalación del entorno están en
[`docs/entorno/analisis-inicial.md`](docs/entorno/analisis-inicial.md).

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
- El ejecutable Windows se genera *unpackaged*: para ejecutarlo hacen falta el
  Windows App Runtime 1.8 y `DOTNET_ROOT` apuntando al SDK instalado en el perfil.
  Son requisitos de ejecución, no de compilación.

El detalle de la auditoría vigente y sus correcciones está en
[`SECURITY_AUDIT.md`](SECURITY_AUDIT.md); el de la refactorización de deuda técnica
(11 fases, evidencia antes/después y deuda aceptada) en
[`docs/informes/auditoria-deuda-tecnica-final.md`](docs/informes/auditoria-deuda-tecnica-final.md);
los informes fechados en [`docs/informes/`](docs/informes/) conservan el estado
histórico de cada revisión.
