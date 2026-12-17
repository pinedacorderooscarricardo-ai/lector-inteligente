namespace Lector.Core.CodeAnalysis;

/// <summary>Vocabulario y constantes compartidos por el analizador estructural.</summary>
internal static class CodeVocabulary
{
    /// <summary>Prefijos de cadena reconocidos por el lexer y los narradores.</summary>
    internal const string StringPrefixCharacters = "rRbBuUfF$@";

    internal static readonly HashSet<string> ControlWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "if", "else", "elif", "for", "foreach", "while", "do", "switch", "case", "default", "try",
        "catch", "except", "finally", "return", "yield", "throw", "raise", "with", "break",
        "continue", "pass"
    };

    internal static readonly HashSet<string> ModifierWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "public", "private", "protected", "static", "virtual", "override", "async", "final",
        "const", "extern", "readonly", "abstract", "sealed", "declare", "export", "default",
        "inline", "let", "var", "volatile", "synchronized", "native", "transient", "strictfp",
        "register"
    };

    /// <summary>Palabras que nunca son el nombre de una función declarada.</summary>
    internal static readonly HashSet<string> NonFunctionPrefixWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "await", "new", "throw", "return", "case", "else", "do", "try", "catch", "finally",
        "switch", "using", "import", "include", "sizeof", "typeof", "nameof", "foreach"
    };

    internal static readonly HashSet<string> ImportWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "using", "import", "from", "include", "require", "package"
    };

    internal static readonly HashSet<string> SqlStarters = new(StringComparer.OrdinalIgnoreCase)
    {
        "select", "insert", "update", "delete", "create", "alter", "drop"
    };

    internal static readonly HashSet<string> AssignmentOperators = new(StringComparer.Ordinal)
    {
        "=", "+=", "-=", "*=", "/=", "%=", "??=", "&=", "|=", "^=",
        "<<=", ">>=", ">>>=", "**=", "&&=", "||="
    };

    internal static readonly HashSet<string> BlockKinds = new(StringComparer.Ordinal)
    {
        "if", "elseif", "else", "for", "foreach", "while", "do", "switch", "case", "def",
        "function", "class", "try", "catch", "finally", "with", "property"
    };

    // ------------------------------------------------------------------
    // Vocabulario de narración (política única de pronunciación)
    //
    // Los narradores de instrucciones y de expresiones comparten UNA sola
    // fuente de palabras: ningún narrador declara su propio diccionario de
    // operadores, palabras clave ni tipos. Las tablas conservan texto y
    // orden exactos de las que antes vivían repartidas en
    // ExpressionNarrator (operadores interpretados, literales y palabras
    // clave) y en StatementNarrator (tipos nominales, «void» y atributos
    // HTML), para que la refactorización no cambie ni una palabra hablada.
    // ------------------------------------------------------------------

    /// <summary>
    /// Lectura interpretada de cada operador (aritméticos, lógicos,
    /// relacionales, de asignación, desplazamiento, unarios y de acceso).
    /// Los compuestos van antes que sus prefijos, como en la tabla original.
    /// </summary>
    internal static readonly (string Op, string Spanish, string English)[] OperatorWords =
    {
        // Compuestos primero: el reconocimiento por prefijo no debe descomponerlos.
        (">>>=", " desplazado a la derecha y asignado en ", " right-shift assigned to "),
        ("<<=", " desplazado a la izquierda y asignado en ", " left-shift assigned to "),
        (">>=", " desplazado a la derecha y asignado en ", " right-shift assigned to "),
        ("??=", " asignado por valor por defecto a ", " null-coalescing assigned to "),
        ("**=", " elevado a la potencia y asignado en ", " exponent assigned to "),
        ("!==", " estrictamente distinto de ", " strictly not equal to "),
        ("===", " estrictamente igual a ", " strictly equal to "),
        ("&&=", " y acumulado en ", " and assigned "),
        ("||=", " o acumulado en ", " or assigned "),
        ("&&", " y ", " and "), ("||", " o ", " or "),
        ("==", " igual a ", " equals "), ("!=", " distinto de ", " not equal to "),
        ("<>", " distinto de ", " not equal to "), // SQL: desigualdad clásica
        (">=", " mayor o igual que ", " greater than or equal to "),
        ("<=", " menor o igual que ", " less than or equal to "),
        ("<<", " desplazado a la izquierda ", " shifted left "),
        (">>", " desplazado a la derecha ", " shifted right "),
        ("++", " incrementado en uno ", " incremented by one "),
        ("--", " decrementado en uno ", " decremented by one "),
        ("+=", " incrementado en ", " increased by "), ("-=", " decrementado en ", " decreased by "),
        ("*=", " multiplicado y asignado en ", " multiplied and assigned to "),
        ("/=", " dividido y asignado en ", " divided and assigned to "),
        ("%=", " módulo y asignado en ", " modulo and assigned to "),
        ("&=", " y bit a bit asignado en ", " bitwise and assigned to "),
        ("|=", " o bit a bit asignado en ", " bitwise or assigned to "),
        ("^=", " xor bit a bit asignado en ", " bitwise xor assigned to "),
        ("**", " elevado a la potencia de ", " to the power of "),
        ("??", " o, si no hay valor, ", " or, if none, "),
        ("?.", " acceso seguro a ", " safe access to "),
        (">>>", " desplazado a la derecha sin signo ", " unsigned right shift "),
        ("=>", " devuelve ", " returns "),
        ("->", " apunta a ", " points to "),
        ("::", " ", " "), // 'std::cout' se lee en orden: «std cout»
        (":=", " asignado como ", " assigned as "),
        ("...", " etcétera ", " and so on "),
        ("..", " rango hasta ", " range to "),
        ("\\", " barra invertida ", " backslash "),
        ("+", " más ", " plus "), ("-", " menos ", " minus "),
        ("*", " multiplicado por ", " times "), ("/", " dividido entre ", " divided by "),
        ("%", " módulo ", " modulo "), (">", " mayor que ", " greater than "),
        ("<", " menor que ", " less than "), ("=", " igual a ", " equals "),
        ("!", " no ", " not "), ("~", " complemento de ", " bitwise not of "),
        ("?", " o alternativamente ", " or alternatively "),
        ("&", " y bit a bit ", " bitwise and "), ("|", " o bit a bit ", " bitwise or "),
        ("^", " xor bit a bit ", " bitwise xor ")
    };

    /// <summary>
    /// Nombre hablado de los operadores compuestos en modo literal
    /// («signo de más doble»). Los de un carácter salen de SymbolCatalog y
    /// los repetidos («&gt;&gt;») se componen desde el símbolo base.
    /// </summary>
    internal static readonly Dictionary<string, (string Spanish, string English)> LiteralOperatorWords =
        new(StringComparer.Ordinal)
        {
            ["++"] = ("signo de más doble", "double plus sign"),
            ["--"] = ("signo de menos doble", "double minus sign"),
            ["&&"] = ("y comercial doble", "double ampersand"),
            ["||"] = ("doble barra vertical", "double vertical bar"),
            [">="] = ("mayor o igual que", "greater than or equal to"),
            ["<="] = ("menor o igual que", "less than or equal to"),
            ["=="] = ("signo de igualdad doble", "double equals sign"),
            ["!="] = ("signo de desigualdad", "not-equal sign"),
            ["<>"] = ("signo de desigualdad", "not-equal sign"),
            ["=>"] = ("flecha", "arrow"),
            ["->"] = ("flecha", "arrow"),
            ["::"] = ("doble dos puntos", "double colon"),
            [":="] = ("dos puntos e igual", "colon equals"),
            ["+="] = ("signo de más igual", "plus-equals sign"),
            ["-="] = ("signo de menos igual", "minus-equals sign"),
            ["*="] = ("signo de multiplicación igual", "times-equals sign"),
            ["/="] = ("signo de división igual", "divided-by-equals sign"),
            ["%="] = ("signo de módulo igual", "modulo-equals sign"),
            ["&="] = ("signo y bit a bit igual", "bitwise-and-equals sign"),
            ["|="] = ("barra vertical igual", "vertical-bar-equals sign"),
            ["^="] = ("xor igual", "xor-equals sign"),
            ["**"] = ("doble asterisco", "double asterisk"),
            ["**="] = ("doble asterisco e igual", "double asterisk equals"),
            ["<<"] = ("doble signo menor que", "double less-than sign"),
            [">>"] = ("doble signo mayor que", "double greater-than sign"),
            ["<<="] = ("doble signo menor que e igual", "double less-than equals"),
            [">>="] = ("doble signo mayor que e igual", "double greater-than equals"),
            [">>>"] = ("triple signo mayor que", "triple greater-than sign"),
            ["??"] = ("doble signo de interrogación", "double question mark"),
            ["??="] = ("doble signo de interrogación e igual", "double question mark equals"),
            ["?."] = ("signo de interrogación y punto", "question mark dot"),
            ["&&="] = ("y comercial doble e igual", "double ampersand equals"),
            ["||="] = ("doble barra vertical e igual", "double vertical bar equals"),
            ["..."] = ("puntos suspensivos", "ellipsis"),
            [".."] = ("doble punto", "double dot"),
            ["!=="] = ("signo de desigualdad estricta", "strict not-equal sign"),
            ["==="] = ("signo de igualdad estricta", "strict equals sign")
        };

    /// <summary>Traducción hablada de las palabras clave que aparecen en expresiones.</summary>
    internal static readonly Dictionary<string, (string Spanish, string English)> KeywordWords =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["and"] = (" y ", " and "), ["or"] = (" o ", " or "), ["not"] = (" no ", " not "),
            ["in"] = (" en ", " in "), ["is"] = (" es ", " is "),
            ["true"] = ("verdadero", "true"), ["false"] = ("falso", "false"),
            ["null"] = ("nulo", "null"), ["None"] = ("nulo", "none"),
            ["undefined"] = ("sin definir", "undefined"),
            ["new"] = ("nuevo", "new"),
            // Estructurales habituales en lectura de reserva: traducirlas deja la
            // frase en español coherente en vez de mezclar idiomas.
            ["as"] = (" como ", " as "), ["else"] = ("en caso contrario", "else"),
            ["if"] = ("si", "if"), ["elif"] = ("en caso contrario, si", "elif"),
            ["for"] = ("para", "for"), ["while"] = ("mientras", "while"),
            ["def"] = ("define", "defines"), ["class"] = ("clase", "class"),
            ["function"] = ("función", "function"), ["return"] = ("devuelve", "returns"),
            ["import"] = ("importa", "imports"),
            // Sin "from": en SQL (FROM) debe conservarse como palabra SQL leída
            // por el TTS; traducirla rompía la narración SQL existente.
            ["with"] = ("con", "with"), ["await"] = ("espera", "awaits"),
            ["throw"] = ("lanza", "throws"), ["raise"] = ("lanza", "raises"),
            ["try"] = ("intenta", "try"), ["catch"] = ("captura", "catches"),
            ["except"] = ("captura", "excepts"), ["finally"] = ("finalmente", "finally"),
            ["switch"] = ("selección según", "switch on"), ["case"] = ("caso", "case")
        };

    /// <summary>
    /// Forma nominal española de los tipos básicos («de tipo entero»,
    /// «devuelve entero»): adjetivos como «entera» sonaban sueltos tras
    /// «de tipo». La narración escoge la forma según la cultura; el inglés
    /// conserva el nombre del tipo pronunciado.
    /// </summary>
    internal static readonly Dictionary<string, string> SpanishTypeWords =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["int"] = "entero",
            ["integer"] = "entero",
            ["long"] = "entero",
            ["short"] = "entero",
            // «texto», no «de texto»: la plantilla antepone «de tipo» y el
            // resultado era «de tipo de texto».
            ["string"] = "texto",
            ["char"] = "carácter",
            ["bool"] = "booleano",
            ["boolean"] = "booleano",
            ["float"] = "decimal",
            ["double"] = "decimal",
            ["decimal"] = "decimal",
            ["void"] = "vacío"
        };

    /// <summary>Tipos sin valor de retorno: la función no «devuelve» nada.</summary>
    internal static readonly HashSet<string> VoidTypeWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "void", "vacío", "vacía", "ninguno", "none"
    };

    /// <summary>
    /// Lectura española de los atributos HTML habituales («clase caja»,
    /// «identificador principal») en vez del nombre literal en inglés.
    /// </summary>
    internal static readonly Dictionary<string, string> SpanishHtmlAttributeWords =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["class"] = "clase",
            ["id"] = "identificador"
        };
}
