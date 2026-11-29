namespace Lector.Shared.Models;

/// <summary>Documento importado. <c>Format</c> identifica el extractor utilizado.</summary>
public sealed record ImportedDocument(string Path, string Title, string Content, bool IsCode,
    string Format = "text");
