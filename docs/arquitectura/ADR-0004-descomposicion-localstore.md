# ADR-0004: Descomposición interna de LocalStore

- **Estado:** Aceptado e implementado
- **Fecha:** 2026-12-24
- **Contexto:** plan de evolución arquitectónica; `LocalStore` superaba las 900
  líneas y mezclaba conexión, claves, esquema, copias, cifrado y tres
  repositorios.

## Contexto

`LocalStore` era la clase más grande de `Lector.Infrastructure` y concentraba
demasiadas razones para cambiar. Su contrato público, en cambio, está acoplado a
`IPreferencesStore`, `IVoiceProfileStore`, `IReadingHistoryStore` y al arranque
de la app y la CLI. Se necesitaba reducir el tamaño sin romper llamadores ni
duplicar la lógica de seguridad del almacén.

## Decisión

Mantener `LocalStore` como fachada pública con los mismos métodos y constantes,
y extraer su implementación a piezas internas con una responsabilidad cada una:

1. `Database/StorageConnectionFactory`: cadena de conexión, clave, aplicación de
   la clave SQLCipher y PRAGMA de cada conexión; libera el pool al disponer.
2. `Database/SchemaMigrator`: integridad (`quick_check`), versión y migraciones
   aditivas en transacción.
3. `Database/BackupManager`: copias `VACUUM INTO`, rotación, cuarentena de
   corrupción, restauración y borrado de copias.
4. `Security/StorageKeyCheck` y `Security/StoreEncryption`: testigo HMAC de la
   clave y cifrado de bases en claro sobre copia temporal verificada.
5. `Repositories/`: `SettingsRepository`, `VoiceProfileRepository` y
   `ReadingHistoryRepository`, cada uno con su SQL y su validación de filas.

La secuencia de arranque (orden de comprobaciones, capturas y recuperación)
permanece en la fachada, porque es una política del almacén y no de una pieza
concreta. `LocalStoreRecovery` sigue siendo el único responsable de apartar el
almacén cuando la clave no coincide.

## Consecuencias

- Positivo: cada archivo cabe en una lectura y se puede probar o revisar sin
  cargar con el resto del almacén; el cifrado y las copias quedan aislados de
  los repositorios.
- Positivo: no cambia ninguna firma pública ni las pruebas existentes de
  `Lector.Infrastructure.Tests`.
- Positivo: las nuevas piezas son internas; si en el futuro conviene otro
  consumidor, se puede promover un contrato en Core con justificación.
- Negativo: hay más archivos y llamadas internas; se acepta porque la
  alternativa era una clase de 900+ líneas con varias razones para cambiar.
- Neutro: el presupuesto de líneas de cada pieza puede crecer con nuevos
  formatos o tablas; la regla es que cada nueva responsabilidad vaya a su
  colaborador, no de vuelta a la fachada.
