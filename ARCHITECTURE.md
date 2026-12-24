# Arquitectura de Lector Inteligente

Este documento es la puerta de entrada rápida. El mapa completo, las reglas de
dependencia, las raíces de composición y las guías de extensión están en
[`docs/arquitectura/ARQUITECTURA.md`](docs/arquitectura/ARQUITECTURA.md). Las
decisiones se registran en [`docs/arquitectura/`](docs/arquitectura/) (ADR-0001 a
ADR-0004).

## Capas actuales

```mermaid
flowchart TB
    APP["Lector.App<br/>MAUI Android/Windows"] --> PRES["Lector.Presentation<br/>MVVM y coordinadores"]
    APP --> INF["Lector.Infrastructure"]
    APP --> CORE["Lector.Core"]
    CLI["Lector.Cli"] --> CORE
    CLI --> INF
    PRES --> CORE
    PRES --> SHARED["Lector.Shared"]
    INF --> CORE
    INF --> SHARED
    CORE --> SHARED
```

- `Lector.Shared`: modelos, enumeraciones y errores compartidos; solo BCL.
- `Lector.Core`: lógica pura de lectura, procesamiento, análisis de código y
  reproducción, más los contratos de aplicación (`Lector.Core.Abstractions`).
- `Lector.Presentation`: `MainViewModel`, `StorageRecoveryViewModel` y
  coordinadores MVVM; sin paquetes ni tipos MAUI.
- `Lector.Infrastructure`: SQLite cifrado, voces, importadores de documentos y
  adaptadores de los contratos de Core.
- `Lector.App`: UI MAUI, adaptadores nativos de voz/audio y raíz de composición.
- `Lector.Cli`: consola Windows sobre el mismo núcleo e infraestructura.

No existe un proyecto `Lector.Application` separado: la orquestación de casos de
uso vive en los coordinadores de `Lector.Presentation` y en `Lector.Core`; se
creará solo cuando aparezca una necesidad real que no pueda resolverse con esa
separación.

## Reglas que no se negocian

1. `Lector.Core` no referencia UI, MAUI, plataformas, `System.Speech` ni
   `Lector.Infrastructure`.
2. `Lector.Shared` no referencia ningún ensamblado `Lector.*`.
3. `Lector.Presentation` solo conoce Core y Shared; los puertos de plataforma
   (`IClipboardService`, `IFilePickerService`, `IUiDispatcher`) se implementan en
   `Lector.App`.
4. La UI y la CLI solo tocan concretos de Infrastructure en su raíz de
   composición.
5. Las reglas se verifican con `tests/*/LayerBoundariesTests.cs` y
   `scripts/comprobar-capas.ps1`.

## Almacenamiento local

`LocalStore` es la fachada pública de persistencia. Su implementación está
dividida por responsabilidades en `src/Lector.Infrastructure/Storage/`:

- `Database/StorageConnectionFactory.cs`: conexión, clave y PRAGMA de SQLite.
- `Database/SchemaMigrator.cs`: versión de esquema y migraciones.
- `Database/BackupManager.cs`: copias, cuarentena y restauración.
- `Security/StoreEncryption.cs` y `Security/StorageKeyCheck.cs`: cifrado y testigo
  de clave.
- `Repositories/`: ajustes, perfiles de voz e historial.

El detalle de esquema, cifrado y recuperación está en [`DATABASE.md`](DATABASE.md).
