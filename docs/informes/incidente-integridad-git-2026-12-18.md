# Incidente de integridad Git y prevención — 2026-12-18

**Alcance:** metadatos de Git y worktrees del repositorio
`C:\Users\cordero\Desktop\proyecto de texto`. No se modificó código de producto.

## 1. Resumen

La corrupción detectada el 2026-12-18 no fue un fallo de Git ni de los objetos del
repositorio: varios ficheros de metadatos de worktrees quedaron **rellenos de ceros**
tras una serie de **cierres inesperados del equipo**. El patrón se repite en fechas
distintas y coincide con los eventos `6008` del registro de Windows. La causa
inmediata es la pérdida brusca de energía; la causa de fondo es una **batería agotada**
(2.901 mWh reales frente a 41.440 mWh de diseño, ~7 %) y un **bloque defectuoso** en el
disco HDD.

Se repararon los metadatos con copia de seguridad previa, se activó `fsync` completo en
Git, se añadió un comprobador de integridad y se endureció la política de batería baja.
La batería y el disco son hardware: **no se declaran reparados** y siguen siendo el
riesgo principal.

## 2. Evidencia del origen

### 2.1 Cierres inesperados

`Get-WinEvent` (System, IDs 6008/41/1001/1074, últimos 10 días) devolvió **21 eventos
`6008`** de cierre inesperado. Horas de apagado registradas (reinicio posterior entre
paréntesis):

| Fecha | Apagados inesperados |
|---|---|
| 2026-12-10 | 16:38:38, 19:13:42, 20:04:37 |
| 2026-12-11 | 16:37:06, 20:56:08 |
| 2026-12-12 | 12:32:15 |
| 2026-12-13 | 13:49:48, 20:40:40 |
| 2026-12-14 | 10:02:45, 13:59:14, 18:53:09, **21:04:16** |
| 2026-12-15 | 07:00:34, 14:03:09, 20:50:55 |
| 2026-12-16 | 20:43:53 |
| 2026-12-17 | **07:01:43**, **09:50:46**, 13:43:22, 21:20:21 |
| 2026-12-18 | **07:01:20** |

No hubo eventos `41` (Kernel-Power) ni `WHEA` en la ventana consultada; el registro no
llegó a volcar detalles del fallo. El evento `6008` es la evidencia disponible de que el
sistema no se apagó de forma ordenada.

### 2.2 Batería

`powercfg /batteryreport`:

- Diseño: **41.440 mWh**.
- Capacidad de carga completa: **2.901 mWh** (~**7 %** de salud).
- Ciclos: no informados.
- La carga se muestra como **1428 %** y hay saltos como `-38.584 mWh` en 9 segundos:
  el firmware/EC de la batería no reporta valores utilizables.
- Eventos `Kernel-Power 105` (cambio de fuente de energía) frecuentes: 06:25:32 y
  06:25:54 del 18/12, 18:57/19:07 del 17/12, etc.

`Win32_Battery` informa `BatteryStatus=2` (corriente alterna) y una carga restante
imposible (`1428`). La acción crítica ya era **Hibernar**, pero el nivel crítico estaba
en 5 % y la acción de batería baja en **No hacer nada** (10 %).

### 2.3 Disco

- `Disk` evento **7** del 2026-12-16 18:25:28: «El dispositivo
  `\Device\Harddisk0\DR0` tiene un bloque defectuoso».
- Disco: `WDC WD3200BPVT-75JJ5T0`, 320 GB, HDD SATA, firmware `03.01A03`.
- `Get-Volume C`: NTFS, `Healthy`, 160 GB libres de 319 GB.
- `Get-PhysicalDisk`: `Healthy` / `OK`; el SMART detallado no está disponible sin
  elevación. Un único evento de bloque defectuoso no certifica el disco, pero en un HDD
  de 2012 es un aviso que exige respaldo y comprobación.

### 2.4 Correspondencia con los ficheros dañados

| Ficheros | `mtime` | Cierre inesperado más próximo |
|---|---|---|
| `.git/worktrees/lector-wt-cli/{HEAD,commondir,gitdir,locked,logs/HEAD}` a cero | 2026-12-17 07:02:39 | 2026-12-17 07:01:43 |
| `.git/worktrees/analyzer-lexer/index` a cero | 2026-12-14 21:03:54 | 2026-12-14 21:04:16 |
| `.git/worktrees/analyzer-narration/index` a cero | 2026-12-14 21:03:34 | 2026-12-14 21:04:16 |
| `.git/worktrees/analyzer-parsers/index` a cero | 2026-12-14 21:04:13 | 2026-12-14 21:04:16 |
| `.git/worktrees/lector-wt-cli1/ORIG_HEAD` a cero | 2026-12-17 09:39:03 | 2026-12-17 09:50:46 |
| `.git/info/refs` a cero | 2026-12-13 21:11:14 | ventana de cortes del 13/12; sin evento exacto |

El patrón (longitud original conservada, contenido todo a cero) es compatible con
pérdida de datos no volcados de NTFS, no con un error de sintaxis de Git.

## 3. Reparación aplicada

Copia de seguridad previa en:

```
C:\Users\cordero\AppData\Local\Temp\opencode\git-repair-backup-20261218-100746
```

Acciones:

1. Se eliminó el directorio administrativo huérfano `.git/worktrees/lector-wt-cli`,
   completamente a cero. El worktree real `...\lector-wt-cli` sigue vivo y apunta a
   `lector-wt-cli1`; no se borró ningún directorio de trabajo.
2. Se reconstruyeron los índices a cero de `analyzer-lexer`, `analyzer-narration` y
   `analyzer-parsers` con `git read-tree HEAD`. Antes se comprobó, usando un índice
   temporal, que los tres tenían **0 cambios** frente a `HEAD`; no se perdió trabajo.
3. Se escribió un `ORIG_HEAD` válido en `lector-wt-cli1`:
   `65823b23878e1d1a63f13949b30f14fa76b49103` (`trabajo/cli`).
4. Se regeneró `.git/info/refs` con `git update-server-info`.
5. No se tocaron los cambios sin confirmar de `main` (23 ficheros) ni de los worktrees
   `analyzer-tests` (7), `lector-wt-diagnostico` (17), `LectorBisect` (4) y
   `LectorBisect2` (4).

Verificación:

| Comando | Resultado |
|---|---|
| `git worktree list` | 17 worktrees válidos; sin la entrada `0000000 locked` |
| `git status --porcelain` en cada worktree | código 0 en los 17 |
| `git fsck --full --no-progress --no-dangling` | código 0, sin errores |
| `git maintenance run --task=geometric-repack` | código 0, sin errores |
| Escaneo de ficheros a cero en `.git` (sin `objects`) | ninguno |
| Objetos sueltos (443) y cabeceras de packs | íntegros |

## 4. Prevención aplicada

### 4.1 Git: escrituras durables

Configuración **local** del repositorio (se comparte con todos sus worktrees):

```
core.fsync = all
core.fsyncMethod = fsync
```

`core.fsync=all` obliga a sincronizar índices, refs, objetos y metadatos derivados;
`core.fsyncMethod=fsync` usa sincronización real. El coste es algo de rendimiento; el
beneficio es que un corte de energía no deja metadatos recién escritos en cero.

Comprobación:

```powershell
git config --local --show-origin --get-regexp '^core\.fsync'
# file:.git/config  core.fsync all
# file:.git/config  core.fsyncmethod fsync
```

### 4.2 Comprobador de integridad

Nuevo `scripts/verificar-git.ps1`:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\verificar-git.ps1
```

Comprueba índices (`DIRC`), `HEAD`, ficheros de metadatos a cero, `ORIG_HEAD`, estado de
cada worktree, `git worktree list` y `git fsck --full`. No repara nada: devuelve 1 y
señala el problema para no ocultar evidencia. `-SkipFsck` hace una comprobación rápida.

Resultado actual: **`INTEGRIDAD GIT: OK`**, 17 worktrees, `git fsck` correcto.

### 4.3 Energía: mitigación de batería baja

Se aplicaron estos valores al plan activo («Máximo rendimiento»):

| Ajuste | Antes | Ahora |
|---|---:|---:|
| Acción de batería baja (`BATACTIONLOW`) | No hacer nada (0) | **Hibernar (2)** |
| Nivel de batería baja (`BATLEVELLOW`) | 10 % | **20 %** |
| Nivel crítico (`BATLEVELCRIT`) | 5 % | **10 %** |
| Acción crítica (`BATACTIONCRIT`) | Hibernar (2) | Hibernar (2), sin cambio |

Esto reduce el riesgo de llegar a un corte seco, pero **no sustituye la batería**: el
indicador está roto y puede saltar de 98 % a valores imposibles. Con 2.901 mWh reales,
la autonomía es de minutos.

## 5. Riesgos residuales y acciones pendientes

1. **Batería:** sustituirla (Dell `FW1MN31`, diseño 41.440 mWh). Mientras tanto, mantener
   el equipo conectado a la corriente y revisar el conector/adaptador; los eventos 105
   sugieren cambios de fuente repetidos.
2. **Disco:** hacer copia de seguridad externa y ejecutar, con permisos de
   administrador, `chkdsk C: /scan`; revisar SMART con la herramienta del fabricante.
   Si aparecen más bloques defectuosos, sustituir el HDD por un SSD.
3. **Respaldo:** confirmar que el trabajo sin confirmar de `main` y de los worktrees
   sucios está copiado fuera del equipo. `core.fsync` protege contra un corte, no contra
   un disco que falla.
4. **Hardware:** el software no puede garantizar nada ante un corte eléctrico o un
   fallo de disco. La combinación batería sana + respaldo + fsync es la protección
   realista.
5. **Comprobación:** ejecutar `scripts\verificar-git.ps1` después de cualquier apagón
   inesperado y antes de continuar con commits o builds largos.

## 6. Archivos y configuración afectados

| Elemento | Cambio |
|---|---|
| `scripts/verificar-git.ps1` | Nuevo comprobador de integridad (no repara) |
| `docs/informes/incidente-integridad-git-2026-12-18.md` | Este informe |
| `docs/estado-de-etapas.md` | Sección resumida del incidente y la prevención |
| `.git/config` (no versionado) | `core.fsync=all`, `core.fsyncMethod=fsync` |
| Plan de energía activo (no versionado) | Batería baja: hibernar al 20 %; crítica al 10 % |
| `.git/worktrees/*` | Metadatos reparados; copia en el directorio de respaldo |

No se modificó `src/`, `tests/`, la solución, el CI ni el README. El commit `eaa4105`
permanece intacto.

## 7. Criterios de aceptación

| Criterio | Estado |
|---|---|
| Repositorio y worktrees legibles | ✅ 17/17 con `git status` código 0 |
| Objetos y refs íntegros | ✅ `git fsck --full` código 0 |
| Sin metadatos a cero | ✅ escaneo sin coincidencias |
| Escrituras Git durables configuradas | ✅ `core.fsync=all`, `core.fsyncMethod=fsync` |
| Comprobador reproducible | ✅ `scripts/verificar-git.ps1` devuelve `INTEGRIDAD GIT: OK` |
| Mitigación de batería baja | ✅ aplicada y verificada con `powercfg` |
| Batería sustituida | ❌ pendiente (hardware) |
| Disco comprobado con SMART/chkdsk | ❌ pendiente (requiere elevación) |
| Respaldo externo confirmado | ❌ pendiente (acción del usuario) |
