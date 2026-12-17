using System.Diagnostics;
using Lector.Core.CodeAnalysis;
using Lector.Core.Configuration;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Cobertura de la refactorización lexer/detector/parsers (PROMPT 4):
/// tabla única de reservadas, normalización de alias, guardas de parsers,
/// asignación en una pasada, confianza del detector (incluido «sin evidencia
/// suficiente» y ambiguo) e integración por el motor. Las expectativas de
/// narración son las del comportamiento anterior; ninguna se cambió para
/// hacer pasar la refactorización.
/// </summary>
public class CodeLexerParserRefactorTests
{
    private readonly CodeReadingEngine _engine = new();

    // ----- Lexer: identificadores, reservadas y alias -----

    [Fact]
    public void Lexer_IdentifierAndKeywordKinds()
    {
        var tokens = SourceLexer.Tokenize("int edad = nombre;", "csharp");

        Assert.Equal(
            [CodeTokenKind.Keyword, CodeTokenKind.Identifier, CodeTokenKind.Operator,
             CodeTokenKind.Identifier, CodeTokenKind.Delimiter],
            tokens.Select(t => t.Kind).ToArray());
        Assert.Equal("int", tokens[0].Text);
        Assert.Equal("edad", tokens[1].Text);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("C#")]
    [InlineData("cs")]
    [InlineData("CSharp")]
    public void Lexer_VerbatimIdentifierWorksWithLanguageAliases(string language)
    {
        // Regresión: antes la rama '@' comparaba el id SIN normalizar y con
        // alias el token se partía en Other('@') + Identifier.
        var tokens = SourceLexer.Tokenize("@miVariable = 1;", language);

        Assert.Equal(CodeTokenKind.Identifier, tokens[0].Kind);
        Assert.Equal("@miVariable", tokens[0].Text);
    }

    [Fact]
    public void Lexer_ReservedTableIsExactlyThePreviousSet()
    {
        // Red de equivalencia de la tabla única: mismo conjunto que el
        // ReservedWords literal anterior del lexer (95 palabras).
        const string expected =
            "and,as,async,auto,await,bool,break,by,case,catch,char,class,const,continue," +
            "create,def,default,delete,do,done,double,echo,elif,else,enum,except,export," +
            "extends,false,fi,final,finally,float,for,foreach,from,function,group,if," +
            "implements,import,in,include,insert,int,interface,is,join,let,long,namespace," +
            "new,none,not,null,object,of,or,order,package,private,protected,public,raise," +
            "readonly,record,require,return,select,self,set,static,string,struct,super," +
            "switch,table,template,then,this,throw,true,try,type,typedef,undefined,update," +
            "using,values,var,void,where,while,with,yield";
        var actual = string.Join(",", KeywordTable.All
            .Select(w => w.ToLowerInvariant()).OrderBy(w => w, StringComparer.Ordinal));

        Assert.Equal(expected, actual);
        Assert.Equal(95, KeywordTable.All.Count);
    }

    [Fact]
    public void Lexer_EveryReservedWordTokenizesAsKeyword()
    {
        foreach (var word in KeywordTable.All)
        {
            var tokens = SourceLexer.Tokenize(word, "csharp");
            Assert.Single(tokens);
            Assert.Equal(CodeTokenKind.Keyword, tokens[0].Kind);
        }
    }

    [Theory]
    [InlineData("lambda")]   // evidencia Python del detector, no reservada del lexer
    [InlineData("pass")]
    [InlineData("override")]
    [InlineData("typeof")]
    [InlineData("cout")]
    [InlineData("color")]
    public void Lexer_EvidenceWordsAreNotKeywords(string word)
    {
        var tokens = SourceLexer.Tokenize(word, "csharp");

        Assert.Single(tokens);
        Assert.Equal(CodeTokenKind.Identifier, tokens[0].Kind);
    }

    [Fact]
    public void Lexer_DollarVariablesOnlyInShellProfiles()
    {
        Assert.Equal("$nombre", SourceLexer.Tokenize("$nombre = 1;", "php")[0].Text);
        Assert.Equal(CodeTokenKind.Identifier, SourceLexer.Tokenize("$nombre = 1;", "bash")[0].Kind);
        Assert.Equal(CodeTokenKind.Other, SourceLexer.Tokenize("$nombre", "csharp")[0].Kind);
    }

    // ----- Lexer: cadenas, escapes y comentarios -----

    [Theory]
    [InlineData("\"a\\\"b\\\\c\"", "csharp")]
    [InlineData("@\"a\"\"b\"", "csharp")]
    [InlineData("\"\"\"a\"b\"\"\"", "csharp")]
    [InlineData("'O''Brien'", "sql")]
    [InlineData("f\"hola {nombre} fin\"", "python")]
    [InlineData("\"hola \U0001F600\"", "javascript")]
    public void Lexer_StringsWithEscapesAreSingleTokens(string source, string language)
    {
        var tokens = SourceLexer.Tokenize(source, language);

        Assert.Single(tokens);
        Assert.Equal(CodeTokenKind.String, tokens[0].Kind);
        Assert.Equal(source, tokens[0].Text);
    }

    [Fact]
    public void Lexer_UnterminatedStringKeepsContentToEndOfLine()
    {
        var tokens = SourceLexer.Tokenize("\"abc\nx = 1", "javascript");

        Assert.Equal(CodeTokenKind.String, tokens[0].Kind);
        Assert.Equal("\"abc", tokens[0].Text);
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.Identifier && t.Text == "x" && t.Line == 2);
    }

    [Fact]
    public void Lexer_EscapedNewlineInsideStringAdvancesLineNumbers()
    {
        var tokens = SourceLexer.Tokenize("\"a\\\nb\" resto", "javascript");
        var resto = Assert.Single(tokens, t => t.Text == "resto");

        Assert.Equal(2, resto.Line);
    }

    [Fact]
    public void Lexer_LineAndBlockCommentsKeepPositions()
    {
        var lineTokens = SourceLexer.Tokenize("a // suma\nb", "csharp");
        Assert.Contains(lineTokens, t => t.Kind == CodeTokenKind.Comment && t.Text == "// suma");
        Assert.Contains(lineTokens, t => t.Text == "b" && t.Line == 2);

        var blockTokens = SourceLexer.Tokenize("/* uno\ndos */ x", "csharp");
        Assert.Equal(CodeTokenKind.Comment, blockTokens[0].Kind);
        Assert.Contains(blockTokens, t => t.Text == "x" && t.Line == 2);
    }

    [Fact]
    public void Lexer_HashIsOnlyCommentInProfilesThatDeclareIt()
    {
        Assert.Equal(CodeTokenKind.Comment, SourceLexer.Tokenize("# nota\nx", "python")[0].Kind);
        Assert.Equal(CodeTokenKind.Other, SourceLexer.Tokenize("#include <x>", "c")[0].Kind);
    }

    [Fact]
    public void Lexer_DecrementIsOperatorNotComment()
    {
        var tokens = SourceLexer.Tokenize("i--;", "csharp");

        Assert.Equal(["i", "--", ";"], tokens.Select(t => t.Text).ToArray());
        Assert.Equal(CodeTokenKind.Operator, tokens[1].Kind);
    }

    [Fact]
    public void Lexer_RegexLiteralIsOneStringAndDivisionStillWorks()
    {
        var regex = SourceLexer.Tokenize("var r = /a\\/b/gi;", "javascript");
        Assert.Contains(regex, t => t.Kind == CodeTokenKind.String && t.Text == "/a\\/b/gi");

        var division = SourceLexer.Tokenize("var d = a / b / c;", "javascript");
        Assert.Equal(2, division.Count(t => t.Kind == CodeTokenKind.Operator && t.Text == "/"));
    }

    // ----- Lexer: operadores compuestos, números, Unicode, malformado -----

    [Fact]
    public void Lexer_CompoundOperatorsWinOverShorterOnes()
    {
        var tokens = SourceLexer.Tokenize("a ??= b >>>= c ... d .. e ?. f => g &&= h", "csharp");
        var operators = tokens.Where(t => t.Kind == CodeTokenKind.Operator).Select(t => t.Text);

        Assert.Equal(["??=", ">>>=", "...", "..", "?.", "=>", "&&="], operators.ToArray());
    }

    [Fact]
    public void Lexer_NumbersKeepTheirInternalSeparatorsAndSigns()
    {
        var tokens = SourceLexer.Tokenize("1_000_000 0xFE-1 1..10 1.5e-3 .5", "csharp");

        Assert.Equal(
            ["1_000_000", "0xFE", "-", "1", "1", "..", "10", "1.5e-3", ".5"],
            tokens.Select(t => t.Text).ToArray());
        Assert.Equal(CodeTokenKind.Number, tokens[0].Kind);
        Assert.Equal(CodeTokenKind.Number, tokens[7].Kind);
    }

    [Fact]
    public void Lexer_UnicodeIdentifiersAreSingleTokens()
    {
        var tokens = SourceLexer.Tokenize("niñoAño = 变量;", "csharp");

        Assert.Equal(CodeTokenKind.Identifier, tokens[0].Kind);
        Assert.Equal("niñoAño", tokens[0].Text);
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.Identifier && t.Text == "变量");
    }

    [Theory]
    [InlineData("\"sin cerrar")]
    [InlineData("/* sin cerrar")]
    [InlineData("`plantilla ${x")]
    [InlineData("\\")]
    [InlineData("a @@@ b {{{")]
    [InlineData("f('x'")]
    public void Lexer_MalformedInputIsToleratedWithOrderedPositions(string source)
    {
        var tokens = SourceLexer.Tokenize(source, "javascript");

        Assert.NotEmpty(tokens);
        var previousStart = -1;
        foreach (var token in tokens)
        {
            Assert.True(token.Start >= previousStart, $"Posiciones desordenadas en «{source}».");
            Assert.True(token.Start < token.End && token.End <= source.Length);
            previousStart = token.Start;
        }
    }

    [Fact]
    public void Lexer_PositionsArePreservedAcrossLines()
    {
        var tokens = SourceLexer.Tokenize("uno\n  dos = 3;", "csharp");
        var dos = Assert.Single(tokens, t => t.Text == "dos");

        Assert.Equal(2, dos.Line);
        Assert.Equal(6, dos.Start);
        Assert.Equal(9, dos.End);
    }

    // ----- Detector: confianza, ambiguo, desconocido, incompleto -----

    [Fact]
    public void Detector_ConfidentWhenSyntaxEvidenceIsStrong()
    {
        var detection = LanguageDetector.DetectDetailed("def saludar(nombre):\n    print(nombre)");

        Assert.True(detection.IsKnown);
        Assert.Equal("python", detection.LanguageId);
        Assert.True(detection.Confidence >= 0.5);
        Assert.True(detection.IsCodeLike);
        Assert.False(detection.IsAmbiguous);
    }

    [Fact]
    public void Detector_AmbiguousCaseNamesTopCandidateWithRunnerUp()
    {
        // '#include' puntúa igual para C y C++; 'string'/'int' deshacen casi
        // el empate: queda dentro de la ventana de ambigüedad (verificado).
        var detection = LanguageDetector.DetectDetailed("#include <string>\nint x = 1;");

        Assert.True(detection.IsAmbiguous);
        Assert.Equal("c", detection.LanguageId);
        Assert.Equal("cpp", detection.RunnerUpLanguageId);
        Assert.True(detection.RunnerUpConfidence > 0);
        Assert.True(detection.Confidence <= 0.78);
    }

    [Theory]
    [InlineData("Please select the best option from the list and press enter.")]
    [InlineData("public int x;")]
    [InlineData("x = 1;")]
    [InlineData("")]
    public void Detector_WithoutSufficientEvidenceReturnsUnknown(string source)
    {
        var detection = LanguageDetector.DetectDetailed(source);

        Assert.Equal("text", detection.LanguageId);
        Assert.False(detection.IsKnown);
        Assert.Equal(0, detection.Confidence);
        Assert.False(detection.IsCodeLike);
    }

    [Fact]
    public void Detector_KnownButBelowCodeThresholdIsNotCodeLike()
    {
        // Una sola pista de contexto (0.35): se nombra el lenguaje, pero la
        // integración automática NO debe darlo por código («sin confianza
        // suficiente» para el modo automático, sin forzar la clasificación).
        var detection = LanguageDetector.DetectDetailed("print('hola')");

        Assert.True(detection.IsKnown);
        Assert.Equal("python", detection.LanguageId);
        Assert.True(detection.Confidence < 0.5);
        Assert.False(detection.IsCodeLike);
    }

    [Fact]
    public void Detector_IncompleteCodeCanStillBeIdentified()
    {
        var detection = LanguageDetector.DetectDetailed("def f(:\n    pass");

        Assert.True(detection.IsKnown);
        Assert.Equal("python", detection.LanguageId);
    }

    // ----- Parsers: guardas, cortes y asignación -----

    [Fact]
    public void Parsers_EmptyTokenListsReturnNullInsteadOfThrowing()
    {
        // Antes: ArgumentOutOfRangeException en tokens[0] de cada parser.
        var span = new CodeStatementSpan(1, "", Array.Empty<CodeToken>());
        var empty = Array.Empty<CodeToken>();

        Assert.Null(ControlFlowParser.TryControlFlow(span, empty, null));
        Assert.Null(ExpressionStatementParser.TryExpressionStatement(span, empty, null));
        Assert.Null(SqlStatementParser.TrySql(span, empty, null));
        Assert.Null(MarkupParser.TryHtml(span, empty, null));
        Assert.Null(StyleSheetParser.TryCss(span, empty, "css"));
        Assert.Null(DecoratorDirectiveParser.TryDecorator(span, empty));
        Assert.Null(DecoratorDirectiveParser.TryAttribute(span, empty, "csharp"));
        Assert.Null(DecoratorDirectiveParser.TryPreprocessor(span, empty));
        Assert.Null(DeclarationParser.TryProperty(span, empty, "csharp", false));
        Assert.Null(DeclarationParser.TryAssignment(span, empty, false));
        Assert.Null(DeclarationParser.TryIncrement(span, empty));
        Assert.Null(DeclarationParser.TryDeclaration(span, empty, "csharp", false));
        Assert.False(FunctionParser.TryFunction(empty, "csharp", false,
            out _, out _, out _, out _));
        Assert.Equal(-1, TokenSpan.Matching(empty, -1, "(", ")"));
        Assert.Equal(-1, TokenSpan.Matching(empty, 99, "(", ")"));
        Assert.Empty(TokenSpan.TakeUntil(empty, ";"));
        Assert.Equal(-1, TokenSpan.FirstTopLevelIndex(empty, ":"));
    }

    [Fact]
    public void Parsers_NestedAssignmentOperatorsAreNotTopLevelAssignments()
    {
        var code = "f(x = 1, y = 2);";
        var tokens = SourceLexer.Tokenize(code, "csharp");
        var span = new CodeStatementSpan(1, code, tokens);

        Assert.Null(DeclarationParser.TryAssignment(span, tokens, false));
    }

    [Fact]
    public void Parsers_TopLevelAssignmentStillRecognizedInOnePass()
    {
        var code = "x = f(y = 2);";
        var tokens = SourceLexer.Tokenize(code, "csharp");
        var span = new CodeStatementSpan(1, code, tokens);

        var parsed = DeclarationParser.TryAssignment(span, tokens, false);

        Assert.NotNull(parsed);
        Assert.Equal("assignment", parsed!.Kind);
        Assert.Equal("x", parsed.Target);
        Assert.Equal("=", parsed.Operator);
    }

    [Fact]
    public void Parsers_ManyNestedAssignmentsDoNotDegenerate()
    {
        // Regresión de rendimiento: DepthAt(i) por candidato hacía O(n²)
        // (medido: 7.8 s aislado con 2000 asignaciones anidadas). Una pasada.
        var code = "f(" + string.Join(",", Enumerable.Repeat("x = 1", 4000)) + ");";
        var tokens = SourceLexer.Tokenize(code, "csharp");
        var span = new CodeStatementSpan(1, code, tokens);

        var sw = Stopwatch.StartNew();
        var parsed = DeclarationParser.TryAssignment(span, tokens, false);
        sw.Stop();

        Assert.Null(parsed);
        Assert.True(sw.ElapsedMilliseconds < 5000,
            $"TryAssignment tardó {sw.ElapsedMilliseconds} ms con 4000 asignaciones anidadas.");
    }

    [Fact]
    public void TokenSpan_TakeUntilStopsAtFirstTerminator()
    {
        var tokens = SourceLexer.Tokenize("a; b: c { d", "csharp");

        Assert.Equal("a", TokenSpan.Join(TokenSpan.TakeUntil(tokens, ";", ":")));
        Assert.Equal("a;b", TokenSpan.Join(TokenSpan.TakeUntil(tokens, "{", ":")));
    }

    [Fact]
    public void TokenSpan_FirstTopLevelIndexIgnoresNestedSeparators()
    {
        var nested = SourceLexer.Tokenize("(a: b)", "csharp");
        Assert.Equal(-1, TokenSpan.FirstTopLevelIndex(nested, ":"));

        var tokens = SourceLexer.Tokenize("if (a) { b: c; } d: e", "csharp");
        var expected = -1;
        for (var i = 0; i < tokens.Count; i++)
            if (tokens[i].Is(":")) expected = i;
        Assert.Equal(expected, TokenSpan.FirstTopLevelIndex(tokens, ":"));
    }

    // ----- Parsers vía motor: estructuras, incompleto, profundo, enorme -----

    [Fact]
    public void Engine_ClassesFunctionsConditionalsAndLoopsAreNarrated()
    {
        const string code = """
            class Registro:
                def guardar(self, nombre):
                    if nombre:
                        return nombre
                    for valor in valores:
                        print(valor)
            """;
        var result = _engine.Read(code, new CodeReadingOptions { Language = "python" });

        Assert.Contains("Clase Registro", result.Narration);
        Assert.Contains("Función guardar", result.Narration);
        Assert.Contains("Si", result.Narration);
        Assert.Contains("Para cada", result.Narration);
    }

    [Fact]
    public void Engine_StatementKindsForLoopTryAndSwitch()
    {
        var loop = _engine.Read("foreach (var item in items) { Procesar(item); }",
            new CodeReadingOptions { Language = "csharp" });
        Assert.Contains(loop.Statements, s => s.Kind == "foreach");

        var tryCatch = _engine.Read("try { Riesgo(); } catch (Exception) { Avisar(); }",
            new CodeReadingOptions { Language = "csharp" });
        Assert.Contains(tryCatch.Statements, s => s.Kind == "try");
        Assert.Contains(tryCatch.Statements, s => s.Kind == "catch");

        var switchResult = _engine.Read("switch (opcion) { case 1: Uno(); break; default: Dos(); }",
            new CodeReadingOptions { Language = "csharp" });
        Assert.Contains(switchResult.Statements, s => s.Kind == "switch");
        Assert.Contains(switchResult.Statements, s => s.Kind == "case");
    }

    [Fact]
    public void Engine_NestedExpressionsKeepOperatorsSpoken()
    {
        var result = _engine.Read("resultado = calcular((a + b) * (c - (d / e)));",
            new CodeReadingOptions { Language = "csharp" });

        Assert.Contains("resultado", result.Narration);
        Assert.Contains("multiplicado por", result.Narration);
    }

    [Theory]
    [InlineData("if (a) { b(;")]
    [InlineData("while (activo) { procesar(")]
    [InlineData("x = (a + b")]
    [InlineData("[HttpGet] public void")]
    public void Engine_IncompleteCodeDoesNotThrowAndKeepsContent(string code)
    {
        var result = _engine.Read(code, new CodeReadingOptions { Language = "csharp" });

        Assert.False(string.IsNullOrWhiteSpace(result.Narration));
        Assert.NotEmpty(result.Statements);
    }

    [Fact]
    public void Parser_ExcessiveParenthesisDepthDoesNotOverflow()
    {
        var source = "x = " + new string('(', 5000) + "1" + new string(')', 5000) + ";";
        var tokens = SourceLexer.Tokenize(source, "csharp");
        var spans = SourceLexer.SplitStatements(source, tokens, "csharp");

        var parsed = CodeStructureParser.Parse(source, spans, "csharp", new CodeReadingOptions());

        Assert.NotEmpty(parsed);
    }

    [Fact]
    public void Parser_ExcessiveBlockDepthDoesNotOverflow()
    {
        var source = string.Concat(Enumerable.Repeat("if (a) { ", 1000)) + "uno();" +
                     string.Concat(Enumerable.Repeat(" }", 1000));
        var tokens = SourceLexer.Tokenize(source, "csharp");
        var spans = SourceLexer.SplitStatements(source, tokens, "csharp");

        var parsed = CodeStructureParser.Parse(source, spans, "csharp", new CodeReadingOptions());

        Assert.NotEmpty(parsed);
        Assert.True(parsed.Max(p => p.Depth) >= 500);
    }

    [Fact]
    public void Engine_HugeInputKeepsEveryStatement()
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < 3000; i++) sb.Append($"variable{i} = {i};\n");

        var result = _engine.Read(sb.ToString(), new CodeReadingOptions { Language = "csharp" });

        Assert.Equal(3000, result.Statements.Count);
        Assert.True(result.Narration.Length > 50_000);
    }

    [Fact]
    public void Engine_MultiLineMethodIsRecognizedAsFunction()
    {
        const string code = "public class Demo\n{\n    public void Procesar(int valor)\n    {\n        Console.WriteLine(valor);\n    }\n}";
        var result = _engine.Read(code, new CodeReadingOptions { Language = "csharp" });

        Assert.Contains(result.Statements, s => s.Kind == "function");
    }

    // ----- Integración: detección automática, desconocido, ambiguo, WITH -----

    [Fact]
    public void Engine_AutoDetectionReadsPythonWithoutForcingLanguage()
    {
        var result = _engine.Read("def saludar(nombre):\n    print(nombre)");

        Assert.Equal("python", result.DetectedLanguage);
        Assert.Contains("saludar", result.Narration);
        Assert.Contains("nombre", result.Narration);
    }

    [Fact]
    public void Engine_UnknownLanguageStillReadsCodeAndNotesIt()
    {
        // Detección «text», pero el analizador genérico lee la estructura:
        // no identificar el lenguaje nunca bloquea la lectura.
        var result = _engine.Read("resultado = ((a + b) * c >= d) && activo;");

        Assert.Equal("text", result.DetectedLanguage);
        Assert.Contains(result.Notes, n => n.Code == "CODE_UNKNOWN");
        Assert.Contains("resultado", result.Narration);
        Assert.Contains("multiplicado por", result.Narration);
    }

    [Fact]
    public void Engine_AmbiguousDetectionStillReadsAndNotesAmbiguity()
    {
        var result = _engine.Read("#include <string>\nint x = 1;");

        Assert.NotNull(result.Detection);
        Assert.True(result.Detection!.IsAmbiguous);
        Assert.Contains(result.Notes, n => n.Code == "CODE_AMBIGUOUS");
        Assert.False(string.IsNullOrWhiteSpace(result.Narration));
    }

    [Fact]
    public void Engine_SqlWithIsSqlAndPythonWithIsNot()
    {
        // La decisión WITH vive solo en SqlStatementParser; ambos lados deben
        // seguir comportándose igual tras delegar desde ControlFlowParser.
        var sql = _engine.Read("WITH cte AS (SELECT 1) SELECT * FROM cte;",
            new CodeReadingOptions { Language = "sql" });
        Assert.Contains(sql.Statements, s => s.Kind == "sql");

        var python = _engine.Read("with open('x') as f:\n    pass",
            new CodeReadingOptions { Language = "python" });
        Assert.DoesNotContain(python.Statements, s => s.Kind == "sql");
        Assert.Contains(python.Statements, s => s.Kind == "with");
    }

    [Fact]
    public void Engine_LanguageAliasReadsVerbatimIdentifier()
    {
        var result = _engine.Read("@miVariable = 1;", new CodeReadingOptions { Language = "C#" });

        Assert.False(string.IsNullOrWhiteSpace(result.Narration));
        Assert.Contains("variable", result.Narration, StringComparison.OrdinalIgnoreCase);
    }
}
