using System.Buffers;
using Lector.Shared.Enums;

namespace Lector.Core.SymbolProcessing;

/// <summary>Definición de pronunciación de un símbolo.</summary>
internal sealed record SymbolDefinition(
    char Symbol,
    string InterpretEs,
    string InterpretEn,
    string LiteralEs,
    string LiteralEn,
    bool CanOmit)
{
    public string Interpret(ProcessingCulture culture) =>
        culture == ProcessingCulture.Spanish ? InterpretEs : InterpretEn;

    public string Literal(ProcessingCulture culture) =>
        culture == ProcessingCulture.Spanish ? LiteralEs : LiteralEn;
}

/// <summary>Catálogo de los símbolos exigidos por el documento maestro.</summary>
internal static class SymbolCatalog
{
    private static readonly SymbolDefinition[] Definitions =
    {
        new('(', "", "", " paréntesis de apertura ", " open parenthesis ", true),
        new(')', "", "", " paréntesis de cierre ", " close parenthesis ", true),
        new('/', " barra ", " slash ", " barra ", " slash ", false),
        new('@', " arroba ", " at ", " arroba ", " at sign ", false),
        new('#', " almohadilla ", " hash ", " almohadilla ", " hash ", false),
        new('€', " euros ", " euros ", " signo de euro ", " euro sign ", false),
        new('_', "", "", " guion bajo ", " underscore ", true),
        new('&', " y ", " and ", " et ", " ampersand ", false),
        new('-', " menos ", " minus ", " guion ", " hyphen ", false),
        // '*' es operador de programación: nunca se elimina en modo Omit.
        new('*', " multiplicado por ", " times ", " asterisco ", " asterisk ", false),
        new('"', "\"", "\"", " comilla doble ", " double quote ", false),
        new('\'', "'", "'", " comilla simple ", " single quote ", false),
        new(';', ";", ";", " punto y coma ", " semicolon ", false),
        new('!', "!", "!", " signo de exclamación ", " exclamation mark ", false),
        new('?', "?", "?", " signo de interrogación ", " question mark ", false),
        new('~', " aproximadamente ", " approximately ", " tilde ", " tilde ", true),
        new('\\', " barra inversa ", " backslash ", " barra inversa ", " backslash ", false),
        new('`', "", "", " acento grave ", " backtick ", true),
        new('•', ", ", ", ", " viñeta ", " bullet ", true),
        new('√', " raíz cuadrada de ", " square root of ", " raíz cuadrada ", " square root ", false),
        new('π', " pi ", " pi ", " pi ", " pi ", false),
        new('÷', " dividido entre ", " divided by ", " signo de división ", " division sign ", false),
        new('×', " multiplicado por ", " times ", " signo de multiplicación ", " multiplication sign ", false),
        new('§', " sección ", " section ", " sección ", " section sign ", false),
        new('∆', " delta ", " delta ", " delta ", " delta ", false),
        new('£', " libras ", " pounds ", " signo de libra ", " pound sign ", false),
        new('¥', " yenes ", " yen ", " signo de yen ", " yen sign ", false),
        new('$', " dólares ", " dollars ", " signo de dólar ", " dollar sign ", false),
        new('¢', " centavos ", " cents ", " centavo ", " cent sign ", false),
        new('^', " elevado a ", " to the power of ", " circunflejo ", " caret ", false),
        new('°', " grados ", " degrees ", " grado ", " degree sign ", false),
        new('=', " igual a ", " equals ", " igual ", " equals sign ", false),
        new('{', "", "", " llave de apertura ", " open brace ", true),
        new('}', "", "", " llave de cierre ", " close brace ", true),
        new('%', " por ciento ", " percent ", " por ciento ", " percent sign ", false),
        new('©', " derechos de autor ", " copyright ", " derechos de autor ", " copyright ", false),
        new('®', " marca registrada ", " registered trademark ", " marca registrada ", " registered trademark ", false),
        new('™', " marca comercial ", " trademark ", " marca comercial ", " trademark ", false),
        new('✓', " correcto ", " correct ", " marca de verificación ", " check mark ", false),
        new('[', "", "", " corchete de apertura ", " open bracket ", true),
        new(']', "", "", " corchete de cierre ", " close bracket ", true),
        new('<', " menor que ", " less than ", " menor que ", " less than ", false),
        new('>', " mayor que ", " greater than ", " mayor que ", " greater than ", false),
        // Operadores y signos matemáticos adicionales exigidos por el documento.
        new('+', " más ", " plus ", " signo de más ", " plus sign ", false),
        new('|', " barra vertical ", " vertical bar ", " barra vertical ", " vertical bar ", false),
        new('±', " más o menos ", " plus or minus ", " más o menos ", " plus-minus sign ", false),
        new('≈', " aproximadamente igual a ", " approximately equal to ", " aproximadamente igual ", " approximately equal sign ", false),
        new('≠', " distinto de ", " not equal to ", " distinto de ", " not equal sign ", false),
        new('≤', " menor o igual que ", " less than or equal to ", " menor o igual que ", " less-than-or-equal sign ", false),
        new('≥', " mayor o igual que ", " greater than or equal to ", " mayor o igual que ", " greater-than-or-equal sign ", false),
        new('∞', " infinito ", " infinity ", " infinito ", " infinity sign ", false),
        new('∑', " suma de ", " sum of ", " sumatorio ", " summation sign ", false),
        new('→', " flecha hacia la derecha ", " right arrow ", " flecha hacia la derecha ", " right arrow ", false),
        new('←', " flecha hacia la izquierda ", " left arrow ", " flecha hacia la izquierda ", " left arrow ", false),
        // Guiones y puntuación especial: signales de pausa, no ruido.
        new('–', " a ", " to ", " guion corto ", " en dash ", true),
        new('—', " pausa ", " dash ", " guion largo ", " em dash ", true),
        new('…', " etcétera ", " etcetera ", " puntos suspensivos ", " ellipsis ", true),
        new('¿', "¿", "?", " signo de interrogación de apertura ", " opening question mark ", false),
        new('¡', "¡", "!", " signo de exclamación de apertura ", " opening exclamation mark ", false),
        new('«', " comilla ", " quote ", " comilla angular de apertura ", " opening angle quote ", true),
        new('»', " comilla ", " quote ", " comilla angular de cierre ", " closing angle quote ", true),
    };

    private static readonly Dictionary<char, SymbolDefinition> BySymbol =
        Definitions.ToDictionary(d => d.Symbol);

    /// <summary>
    /// Símbolos del catálogo como conjunto buscable SIMD: permite descartar en una
    /// pasada barata los textos donde ningún símbolo puede transformarse.
    /// </summary>
    internal static readonly SearchValues<char> SearchableSymbols =
        SearchValues.Create(Definitions.Select(d => d.Symbol).ToArray());

    /// <summary>Puntuación que actúa como señal de pausa y nunca se elimina.</summary>
    public static readonly HashSet<char> PausePunctuation = new() { '.', ',', ';', ':', '!', '?' };

    public static bool TryGet(char symbol, out SymbolDefinition definition)
    {
        if (BySymbol.TryGetValue(symbol, out var found))
        {
            definition = found;
            return true;
        }
        definition = null!;
        return false;
    }

    public static IEnumerable<char> AllSymbols => BySymbol.Keys;
}
