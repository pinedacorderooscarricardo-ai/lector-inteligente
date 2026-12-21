# Contribuir a Lector Inteligente

Gracias por querer aportar. Este documento resume cómo preparar el entorno, qué
comprobar antes de enviar un cambio y qué convenciones sigue el proyecto. Las
instrucciones detalladas de compilación están en el [`README.md`](README.md).

## 1. Principios del proyecto

Antes de tocar código, ten presentes los principios del [`README.md`](README.md#principios):

1. El núcleo no depende de la UI ni de la plataforma.
2. El código del usuario nunca se ejecuta para narrarlo.
3. Texto y código comparten el mismo motor de reproducción.
4. La segmentación no divide palabras ni introduce pausas artificiales.
5. Ninguna voz dependiente de la nube se presenta como compatible con offline.

La arquitectura por capas y sus reglas de dependencia están en
[`docs/arquitectura/ARQUITECTURA.md`](docs/arquitectura/ARQUITECTURA.md). Un cambio
que rompa la dirección de las capas se rechaza aunque las pruebas pasen.

## 2. Entorno

Requiere .NET SDK 10 (canal LTS), los workloads `maui-android` y `maui-windows`,
JDK 17 y Android SDK 36 para compilar las aplicaciones. En este equipo el SDK está
instalado en el perfil del usuario:

```powershell
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"
```

Las versiones quedan fijadas en `global.json` y en los `packages.lock.json`; las
restauraciones se hacen con `--locked-mode`:

```powershell
dotnet restore src/Lector.Core/Lector.Core.csproj --locked-mode
```

## 3. Compilar y probar

Comandos habituales (los del `README.md`, con su estado verificado):

```powershell
dotnet build src/Lector.Core/Lector.Core.csproj
dotnet test tests/Lector.Core.Tests/Lector.Core.Tests.csproj
```

La verificación completa local es un solo paso:

```powershell
powershell -File scripts/verificar.ps1
```

Limpia `bin/` y `obj/`, restaura bloqueado, compila con `-warnaserror` (incluidas las
apps MAUI cuando detecta el entorno), ejecuta las seis suites con TRX y watchdog, y
aplica los guards de capas. Otros scripts útiles están descritos en
[`docs/arquitectura/pruebas.md`](docs/arquitectura/pruebas.md): cobertura, línea base,
detección de pruebas inestables y validación de audio en dispositivo.

## 4. Lista de comprobación antes de enviar

- [ ] Compila con `-warnaserror` (0 errores, 0 advertencias).
- [ ] Las suites afectadas pasan; no se elimina ninguna prueba previa.
- [ ] `scripts/comprobar-capas.ps1` termina con código 0 si el cambio toca capas o
      referencias entre proyectos.
- [ ] Si cambia el estado del proyecto, se actualiza la documentación vigente
      (ver §6).
- [ ] No se añaden `bin/`, `obj/`, `TestResults/`, `tests/artifacts/`, APK/MSIX ni
      bases de datos: `.gitignore` ya los excluye.
- [ ] No se añaden secretos, credenciales ni contenido del usuario.
- [ ] Si el cambio afecta a la ejecución en Android o con audio real y no se pudo
      probar, se dice explícitamente en el informe o en la descripción del cambio.

## 5. Convenciones de código y pruebas

- El estilo está en `.editorconfig`; `Nullable` y `TreatWarningsAsErrors` están
  activos en toda la solución.
- Mantén la separación de capas: nada de MAUI ni tipos de plataforma en
  `Lector.Core` o `Lector.Presentation`; los adaptadores viven en
  `Lector.Infrastructure` o en `Lector.App/Speech`.
- Las pruebas nuevas siguen las reglas de
  [`docs/arquitectura/pruebas.md`](docs/arquitectura/pruebas.md): sin esperas
  arbitrarias como sincronización, una prueba por hecho, temporales aislados,
  aserciones sobre el resultado (no sobre la llamada), sin omisiones silenciosas y
  con una prueba de regresión con nombre para cada error corregido.
- Una prueba de integración de clase B o D nunca se declara superada si solo se
  ejecutó un doble: la evidencia registra `Skipped` con su motivo.

## 6. Documentación

Las convenciones completas están en [`docs/README.md`](docs/README.md):

- Un documento fechado es una instantánea histórica: no se reescribe.
- Las cifras de pruebas no se duplican: el conteo vigente vive en el `README.md`
  raíz y en los TRX de cada ejecución.
- Los enlaces entre documentos son relativos al propio documento.
- Toda afirmación de estado debe poder contrastarse con una compilación, una prueba
  o el código.

Si añades un documento, enlázalo desde el índice que corresponda
([`docs/README.md`](docs/README.md) o
[`docs/informes/README.md`](docs/informes/README.md)).

## 7. Commits

El historial usa Conventional Commits en español, con el módulo o área como alcance
opcional:

```
feat(lector): interfaz rediseñada, audio continuo y persistencia endurecida
fix(audio): auditoría integral del motor de reproducción
docs(seguridad): marcar System.Speech 10.0.15 como resuelto en SECURITY_AUDIT
refactor(lector): separar la CLI en comandos, servicios y presentación
```

Tipos vistos en el historial: `feat`, `fix`, `docs`, `chore`, `test`, `refactor` y
`merge`. Un commit debe describir un cambio lógico y decir qué se verificó si el
cambio lo requiere.

## 8. Seguridad

Antes de tocar entradas hostiles, persistencia o audio, revisa
[`SECURITY_AUDIT.md`](SECURITY_AUDIT.md) y los riesgos residuales R-01…R-10 del
informe [`docs/informes/auditoria-integral-seguridad-2026-12-19.md`](docs/informes/auditoria-integral-seguridad-2026-12-19.md).
No publiques credenciales ni datos personales en informes, pruebas o commits.
