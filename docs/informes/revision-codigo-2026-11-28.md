# Revisión integral de código — 2026-11-28

> **Nota de estado:** la cifra de **302/302** pruebas indicada más abajo es histórica.
> El estado vigente, verificado el 2026-11-29 con **362/362** pruebas, está en
> [`SECURITY_AUDIT.md`](../../SECURITY_AUDIT.md) y en el
> [`README.md`](../../README.md).

**Alcance:** las cinco revisiones solicitadas (código, seguridad, estado del proyecto,
bugs y arquitectura) sobre `C:\Users\cordero\Desktop\proyecto de texto`.

**Resultado:** 302/302 pruebas superadas. Se corrigieron 2 fallos críticos/altos de
estabilidad, 1 ReDoS, 5 fallos funcionales medios, 4 de calidad y 3 de seguridad.
El detalle de seguridad está en [`SECURITY_AUDIT.md`](../../SECURITY_AUDIT.md).

---

## A. Diagnóstico (hallazgos del código original)

### Estabilidad y seguridad (críticos/altos)

| ID | Hallazgo | Ubicación original |
|---|---|---|
| C1 | Recursión infinita con `long.MinValue` (`-long.MinValue == long.MinValue`) → `StackOverflowException` no capturable, reproducible desde la CLI. | `SpanishNumberConverter.cs:26`, `EnglishNumberConverter.cs:20` |
| C2 | ReDoS cuadrático en el extractor de PDF: `\[(?:\\.|[^\]])*\]\s*TJ` y `\((?:\\.|[^\\)])*\)` con flujos sin cierre (16 000 chars ≈ 14 s). | `PdfTextExtractor.cs:222-228` |
| C3 | `IndexOutOfRangeException` con números ≥ 10¹⁵ (español) y ≥ 10¹³ (inglés, además "ten hundred billion"). | Ambos convertidores |
| C4 | `DigitWord` indexaba con `c - '0'` sobre dígitos Unicode (`\d` de .NET y `char.IsDigit` aceptan `Nd`). | `NumberProcessor.cs:96-116` |
| C5 | Dos `PlayAsync` concurrentes en el reproductor directo sobrescribían `_lifetime`/`_worker`: un worker quedaba sin cancelar. | `DirectSpeechPlaybackEngine.cs:57-85` |
| C6 | `RegisterAnalyzer` escribía un `Dictionary` bajo lock pero `ReadUncached` lo leía sin lock. | `CodeReadingEngine.cs:46-56,119-128` |

### Funcionales (medios)

- `TextProcessor` pasaba la pronunciación personalizada como *replacement string* de
  regex: `$&`, `$1`, `$$` se interpretaban o lanzaban excepción.
- `with open(...)` de Python se clasificaba como sentencia SQL y se narraba literalmente.
- Fecha con año de 2 dígitos en inglés se leía con palabras españolas.
- `1_000_000_000` se narraba "uno mil millones".
- Opciones CLI inválidas (`--velocidad 9`, `--cultura fr`, ...) se ignoraban sin aviso.
- `RestoreStateAsync` del motor MAUI abandonaba velocidad/volumen/tono cuando había voz.
- `GetSettingKeys` usaba `LIKE` sin escapar `%` y `_`.
- Subir el objetivo de pregeneración no despertaba al productor en espera.
- Las métricas contaban como reproducidos los fragmentos que fallaron.
- CTS sin liberar si fallaba la configuración de la sesión de reproducción.

### Calidad / deuda técnica

- Tres copias idénticas de la normalización de espacios (`SymbolProcessor`,
  `EmojiProcessor`, `ExpressionNarrator`).
- `LocalStore : IDisposable` con `Dispose()` vacío: el pool de SQLite retenía el archivo.
- `SapiSpeechEngine` no liberaba su `SemaphoreSlim`; `MauiSpeechEngine.Stop()` no liberaba
  el `CancellationTokenSource` retirado.
- `CodeReadingOptions.Clone()` compartía el `HashSet` de excepciones.
- `RemoveDoctype` de EPUB hacía `IndexOf`+`Remove` repetidos: O(n·k).
- `scripts/verificar.ps1` no comprobaba `$LASTEXITCODE`: siempre terminaba con éxito.
- Documentación con cifras históricas sin etiquetar (122/16/138 frente a 230/46/14),
  `IRepository` documentado pero inexistente (ADR-0001), nombres de API obsoletos
  (`SelectedVoice`, `GetRegisteredLocalVoices`) y afirmación imprecisa sobre el tono SAPI.

### Arquitectura (positivo)

- El núcleo **no depende** de MAUI, `System.Speech`, Windows ni Android: 0 coincidencias.
- Grafo sin ciclos: `Core → Shared`, `Infrastructure → Core, Shared`,
  `CLI → Core, Infrastructure`, `App → Core, Infrastructure`.
- El analizador de código es léxico: no ejecuta código del usuario (verificado).
- Matices restantes: `TempAudioFileStream` (responsabilidad de plataforma) vive en Core;
  `IPlatformAudioSynthesizer.Volume` documenta semántica de Android en la abstracción.

---

## B. Cambios realizados

### Estabilidad y seguridad

1. **Convertidores numéricos reescritos** con magnitud `ulong` y escalas completas
   (`trillón`/`quintillion`, `mil billones`, `mil millones`). Corrige C1 y C3.
2. **`NumberProcessor`**: `DigitWord` devuelve el carácter original si no es ASCII 0-9;
   el año de dos cifras usa la cultura solicitada. Corrige C4 y el fallo de fechas.
3. **Extractor de PDF**: los dos regex se sustituyeron por un escaneo manual lineal
   (`ScanContent`, `ScanTjItems`, `TryReadArray/String/Hex/Number/Operator`). Corrige C2.
4. **`DocumentImporter`**: `MaxDocumentBytes = 50 MB` validado antes de leer cualquier
   formato. Defensa contra OOM por entrada manipulada.
5. **`ZipTextExtractor.RemoveDoctype`**: una sola pasada con `StringBuilder`.
6. **`PlaybackStateMachine` / motores**: `_sessionGate` en el reproductor directo;
   acceso a `_analyzers` bajo el mismo lock; CTS liberado si falla la configuración;
   contadores de reproducción movidos a la ruta de éxito y pregeneración que despierta
   al productor al subir el objetivo.
7. **Android**: `allowBackup="false"`.

### Funcionales y calidad

8. `TextProcessor`: `Regex.Replace` con `MatchEvaluator` (valor literal).
9. `CodeStructureParser`: `WITH` solo es SQL cuando va seguido de sentencia SQL o de
   un CTE (`WITH nombre AS (`); `with open(...)` ya no se narra como SQL.
10. `CliCommandLine.Invalid<T>` informa de todo valor descartado.
11. `MauiSpeechEngine`: se restauran siempre velocidad/volumen/tono y se libera el CTS retirado.
12. `LocalStore`: `Dispose()` limpia el pool de la BD; `LIKE ... ESCAPE '\'` con escape de prefijo.
13. `SapiSpeechEngine.DisposeAsync()` libera el semáforo.
14. `CodeReadingOptions.Clone()` copia el conjunto de excepciones.
15. **Nuevo `TextNormalization.CollapseWhitespace`** en `Lector.Core.TextProcessing`;
    sustituye tres implementaciones duplicadas.
16. `scripts/verificar.ps1`: `Invoke-VerificationStep` verifica `$LASTEXITCODE` y termina
    con código 1 si falla cualquier comprobación.

### Documentación

- README: cifras 238/49/15 y descripción correcta de las pruebas de CLI.
- `estado-de-etapas.md`: nuevo resumen vigente (302/302), cifras antiguas marcadas como
  históricas, nombres de API corregidos y nota sobre el tono SAPI.
- `ADR-0001`: se retira `IRepository` y se enumeran las interfaces reales.
- `cambios-aplicados.md`: nombres actualizados.
- Nuevos informes: este documento y `SECURITY_AUDIT.md`.

---

## C. Código eliminado

- Tres métodos privados duplicados: `Normalize`, `CollapseSpaces` y `Clean`
  (sustituidos por `TextNormalization.CollapseWhitespace`).
- Dos `[GeneratedRegex]` (`ContentPattern`, `TjItemPattern`) eliminados por ReDoS.
- `Dispose()` vacío de `LocalStore` sustituido por una implementación real.
- El `return` anticipado de `MauiSpeechEngine.RestoreStateAsync`.

No se eliminó ninguna funcionalidad pública ni archivo del proyecto.

---

## D. Código optimizado

- Escaneo de PDF: de cuadrático a lineal (medición previa 13,75–17,97 s con 16 000 chars).
- `RemoveDoctype`: de O(n·k) a O(n).
- Límite de entrada de documentos antes de asignar memoria.
- `AdaptivePrefetchController.Recompute` despierta al productor cuando aumenta el objetivo.
- Unificación de la normalización de espacios (una sola implementación, tres consumidores).

---

## E. Compatibilidad

Se conservaron todas las interfaces públicas y formatos de datos. Los cambios de
comportamiento son intencionados y corregivos: números extremos ya no lanzan,
los valores CLI inválidos se notifican (sin cambiar los valores por defecto),
`allowBackup` pasa a `false` y el importador rechaza documentos > 50 MB con mensaje claro.

Verificado con las 302 pruebas existentes, incluidas las nuevas de regresión.

---

## F. Pruebas ejecutadas

| Comando | Resultado |
|---|---|
| `scripts/verificar.ps1` (6 comprobaciones) | ✅ completado, 0 errores |
| `dotnet build src/Lector.Core` | ✅ 0 advertencias, 0 errores |
| `dotnet build src/Lector.Infrastructure` | ✅ 0 advertencias, 0 errores |
| `dotnet build src/Lector.Cli` | ✅ 0 advertencias, 0 errores |
| `dotnet test tests/Lector.Core.Tests` | ✅ 238/238 |
| `dotnet test tests/Lector.Infrastructure.Tests` | ✅ 49/49 |
| `dotnet test tests/Lector.Cli.Tests` | ✅ 15/15 |

**Nuevas pruebas de regresión (12):**

- Números: `long.MinValue` (ES/EN), ≥10¹⁵, "mil millones", dígitos Unicode, fecha en inglés.
- Código: `with` de Python vs CTE SQL, pronunciación literal con `$&`.
- Reproducción: dos `PlayAsync` concurrentes no se solapan.
- Documentos: flujo PDF malformado de 30 000 paréntesis sin cuelgue.
- Persistencia: `Dispose` libera el pool, prefijo `LIKE` literal.
- CLI: valores inválidos se informan.

---

## G. Resultado

- **VERIFICADO**: 302/302 pruebas, 3 compilaciones limpias, script de verificación correcto.
- **REFACTORIZADO**: normalización de espacios centralizada, escaneo de PDF sin regex ambigua.
- **OPTIMIZADO**: ReDoS y O(n·k) eliminados y medidos por pruebas de regresión.
- **LIMPIO**: código muerto/duplicado retirado sin pérdida de funcionalidad.

### Pendiente (no corregido, con recomendación)

1. Presupuesto global de caracteres entre extractores (F-04 parcial).
2. Saneado de `ex.Message` en consola/UI (F-07).
3. `System.Speech 10.0.15`, `packages.lock.json` y `global.json` (F-08).
4. Workloads MAUI/Android + JDK y pruebas en dispositivo: la app **no se ha compilado
   ni ejecutado** en este entorno; sus cambios están verificados solo por inspección.
5. `MauiSpeechEngine` genera IDs de locale sintéticos (`idioma-índice`) dependientes del
   orden de enumeración: migrar a identificadores BCP-47 estables.
6. Setters de `MainViewModel` escriben SQLite en el hilo de UI y mapean cultura/modo por
   texto visible ("English"/"Técnico"): enlazar por valor y persistir en segundo plano.
7. Sin proyecto `Lector.App.Tests`: extraer `IConsole`/`IPlatformServices` para poder
   probar la CLI real y el ViewModel sin dispositivo.
8. Opciones implementadas pero sin documentar ni probar: `PreserveParagraphPauses`,
   `SuppressRepeatedDescriptions`, `MaxConsecutiveEmojis`.
