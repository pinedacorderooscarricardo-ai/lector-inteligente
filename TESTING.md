# Pruebas de Lector Inteligente

La organización completa, la clasificación A/B/C/D y las reglas para pruebas
nuevas están en [`docs/arquitectura/pruebas.md`](docs/arquitectura/pruebas.md).
Las cifras vigentes de cada ejecución viven en el [`README.md`](README.md) raíz
y en los TRX de `TestResults/`.

## Ejecución rápida

```powershell
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"

dotnet test tests/Lector.Core.Tests/Lector.Core.Tests.csproj
dotnet test tests/Lector.Infrastructure.Tests/Lector.Infrastructure.Tests.csproj
dotnet test tests/Lector.Cli.Tests/Lector.Cli.Tests.csproj
dotnet test tests/Lector.App.Tests/Lector.App.Tests.csproj
dotnet test tests/Lector.Integration.Core/Lector.Integration.Core.csproj
dotnet test tests/Lector.Integration.Windows/Lector.Integration.Windows.csproj --filter Clase=B
```

Verificación completa local (limpia `bin/obj`, restaura bloqueado, escanea
vulnerabilidades NuGet, compila con `-warnaserror`, ejecuta las suites con
watchdog y aplica los guards de capas):

```powershell
powershell -File scripts/verificar.ps1
powershell -File scripts/comprobar-vulnerabilidades.ps1   # solo el SCA NuGet
```

## Cobertura y estabilidad

```powershell
powershell -File scripts/cobertura.ps1
powershell -File scripts/resumen-cobertura.ps1 -SearchPath tests/artifacts/cobertura
powershell -File scripts/detectar-inestables.ps1 -Project tests/Lector.App.Tests/Lector.App.Tests.csproj -Runs 5
```

La cobertura de líneas es alta; las ramas son la deuda principal (Core,
Infrastructure y CLI). Los huecos prioritarios son recuperación de clave,
cancelación, concurrencia y recuperación tras corrupción. Toda corrección de un
fallo reproducible añade una prueba de regresión con nombre descriptivo.

## Reglas esenciales

1. Sin esperas arbitrarias como sincronización: `TaskCompletionSource`, tokens,
   compuertas y plazos solo como guarda contra interbloqueos.
2. Una prueba, un hecho; estado y temporales aislados por prueba.
3. Se comprueba el resultado observable, no que se llamó a un método.
4. Sin omisiones silenciosas: atributo de descubrimiento o evidencia con motivo.
5. Los dobles deben poder fallar, bloquearse y respetar la cancelación.
6. Una prueba de clase B o D nunca se declara superada si solo se ejecutó un
   doble o si falta hardware.

## Limitaciones declaradas

- Android real (TTS, audio, ciclo de vida): pendiente, sin dispositivo ni
  emulador en este entorno (R-10).
- El contenido MAUI de Windows no se pinta en el host actual (Windows 17763,
  inferior al mínimo 10.0.19041); la ventana y el proceso sí se verificaron.
- La evaluación perceptual del audio requiere escucha humana.
