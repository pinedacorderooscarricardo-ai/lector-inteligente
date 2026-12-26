using Lector.Core.Configuration;

namespace Lector.Core.CodeAnalysis.Narration;

/// <summary>
/// Datos de una instrucción compartidos por los manejadores. Nombre, tipo y
/// valor se narran solo la primera vez que se leen: un comentario o un
/// import no paga la narración completa de la expresión.
/// </summary>
internal sealed record NarrationContext(
    ParsedStatement Statement,
    CodeReadingOptions Options,
    bool Spanish,
    NarrationPolicy Policy,
    Func<string> NameFactory,
    Func<string> TypeFactory,
    Func<string> ValueFactory)
{
    private string? _name;
    private string? _type;
    private string? _value;

    public string Name => _name ??= NameFactory();
    public string Type => _type ??= TypeFactory();
    public string Value => _value ??= ValueFactory();
}
