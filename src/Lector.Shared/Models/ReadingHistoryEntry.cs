namespace Lector.Shared.Models;

/// <summary>
/// Entrada del historial de documentos importados (Documentos recientes).
/// Guarda la ruta de origen para poder reimportar el archivo al tocarla; no
/// copia el contenido del documento. <c>AddedAtUtcTicks</c> es
/// <see cref="DateTimeOffset.UtcNow"/> en ticks, para ordenar sin zona horaria.
/// </summary>
public sealed record ReadingHistoryEntry(
    string Id,
    string Title,
    string SourcePath,
    string Format,
    bool IsCode,
    long AddedAtUtcTicks);
