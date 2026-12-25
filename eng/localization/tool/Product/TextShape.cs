using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>How a text is written: the kinds of the report <c>inventory --units</c>.</summary>
internal enum TextForm { Literal, Interpolated, Concatenation, Builder }

/// <summary>A piece of a text: words of its own, or an expression whose value stands in their place.</summary>
/// <param name="Literal">The words; null for a value.</param>
/// <param name="Format">The format clause of an interpolation.</param>
internal readonly record struct TextPiece(string? Literal, ExpressionSyntax Node, string? Format = null);

/// <summary>
/// An expression that writes a text (<c>CONVERSION_RULES.md</c> §9.1): a string literal, an interpolated string, a
/// concatenation, or the <c>Append</c> calls on a <c>StringBuilder</c> that one statement chains.
/// </summary>
internal sealed partial class TextShape
{
    private TextShape(TextForm form, ExpressionSyntax node, IReadOnlyList<TextPiece> pieces) => (Form, Node, Pieces) = (form, node, pieces);

    public TextForm Form { get; }
    public ExpressionSyntax Node { get; }
    public IReadOnlyList<TextPiece> Pieces { get; }

    /// <summary>The text with <c>{0}</c>, <c>{1}</c>, … for its values.</summary>
    public string Text
    {
        get
        {
            if (Form == TextForm.Literal) return Pieces[0].Literal!;
            var text = new StringBuilder();
            int values = 0;
            foreach (var piece in Pieces)
                if (piece.Literal is { } literal) text.Append(literal);
                else text.Append(CultureInfo.InvariantCulture, $"{{{values++}}}");
            return text.ToString();
        }
    }

    /// <summary>
    /// The text holds a word (two letters in a row), or a letter together with a value. The words of a value that is
    /// chosen between literals are words of the text.
    /// </summary>
    public bool HasWords => Pieces.Any(HasWord) || Pieces.Any(HasLetter) && (Pieces.Any(p => p.Literal is null) || Pieces.Any(p => FormatItem().IsMatch(p.Literal!)));

    /// <summary>What the expression writes, or null when it is none of the four kinds.</summary>
    public static TextShape? Of(ExpressionSyntax node, SemanticModel model) => node switch
    {
        LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) =>
            new TextShape(TextForm.Literal, node, [new TextPiece(literal.Token.ValueText, node)]),
        InterpolatedStringExpressionSyntax => new TextShape(TextForm.Interpolated, node, PiecesIn(node, model)!),
        BinaryExpressionSyntax sum when sum.IsKind(SyntaxKind.AddExpression) && Operands(sum, model).Any(IsString) =>
            new TextShape(TextForm.Concatenation, node, PiecesIn(node, model)!),
        InvocationExpressionSyntax call when IsConcat(call) && call.ArgumentList.Arguments.Any(a => IsString(a.Expression)) =>
            new TextShape(TextForm.Concatenation, node, PiecesIn(node, model)!),
        InvocationExpressionSyntax call when Appended(call) is { Count: > 1 } chain && chain.Any(c => c.ArgumentList.Arguments.Any(a => IsString(a.Expression)))
            && model.GetSymbolInfo(call).Symbol is IMethodSymbol method && SymbolNames.Full(method.ContainingType) == "System.Text.StringBuilder" =>
            new TextShape(TextForm.Builder, node, [.. chain.SelectMany(PiecesOf)]),
        _ => null,
    };

    /// <summary>
    /// The pieces that an expression joins to one string, whether one of them is a literal or not. Null when it joins none.
    /// </summary>
    public static IReadOnlyList<TextPiece>? PiecesIn(ExpressionSyntax node, SemanticModel model) => node switch
    {
        InterpolatedStringExpressionSyntax interpolated => [.. PiecesOf(interpolated)],
        BinaryExpressionSyntax sum when sum.IsKind(SyntaxKind.AddExpression) && Operands(sum, model) is { Count: > 1 } operands => [.. operands.SelectMany(PiecesOf)],
        InvocationExpressionSyntax call when IsConcat(call) => [.. call.ArgumentList.Arguments.SelectMany(a => PiecesOf(a.Expression))],
        _ => null,
    };

    /// <summary>An expression as one piece.</summary>
    public static TextPiece Piece(ExpressionSyntax expression) =>
        Bare(expression) is LiteralExpressionSyntax literal && (literal.IsKind(SyntaxKind.StringLiteralExpression) || literal.IsKind(SyntaxKind.CharacterLiteralExpression))
            ? new TextPiece(literal.Token.ValueText, literal) : new TextPiece(null, expression);

    /// <summary>What a sum joins, from the left: <c>a + b + "c"</c> has three operands, or two when a and b are numbers.</summary>
    public static IReadOnlyList<ExpressionSyntax> Operands(ExpressionSyntax sum, SemanticModel model)
    {
        // A sum that ends with a string is one of strings. For the others the types decide.
        if (Bare(sum) is BinaryExpressionSyntax add && add.IsKind(SyntaxKind.AddExpression)
            && (IsString(add.Right) || IsString(add.Left) || model.GetTypeInfo(add).Type?.SpecialType == SpecialType.System_String))
            return [.. Operands(add.Left, model), .. Operands(add.Right, model)];
        return [sum];
    }

    /// <summary>The expression without the parentheses, the casts and the <c>!</c> around it.</summary>
    public static ExpressionSyntax Bare(ExpressionSyntax expression) => expression switch
    {
        ParenthesizedExpressionSyntax inner => Bare(inner.Expression),
        PostfixUnaryExpressionSyntax inner when inner.IsKind(SyntaxKind.SuppressNullableWarningExpression) => Bare(inner.Operand),
        CastExpressionSyntax inner => Bare(inner.Expression),
        _ => expression,
    };

    /// <summary>
    /// The expressions that a value is chosen between: the arms of a condition or a switch, both sides of <c>??</c>. A value
    /// that is not chosen is its own only one.
    /// </summary>
    public static IEnumerable<ExpressionSyntax> Choices(ExpressionSyntax expression) => Bare(expression) switch
    {
        ConditionalExpressionSyntax condition => Choices(condition.WhenTrue).Concat(Choices(condition.WhenFalse)),
        SwitchExpressionSyntax choice => choice.Arms.SelectMany(a => Choices(a.Expression)),
        BinaryExpressionSyntax either when either.IsKind(SyntaxKind.CoalesceExpression) => Choices(either.Left).Concat(Choices(either.Right)),
        ThrowExpressionSyntax => [],
        var other => [other],
    };

    /// <summary>The calls of <c>Append</c> and its relatives that a call ends, in the order in which they run.</summary>
    public static IReadOnlyList<InvocationExpressionSyntax> Appended(InvocationExpressionSyntax last)
    {
        var chain = new List<InvocationExpressionSyntax>();
        for (ExpressionSyntax? at = last; at is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } call
             && member.Name.Identifier.ValueText is "Append" or "AppendLine" or "AppendFormat" or "AppendJoin"; at = member.Expression) chain.Insert(0, call);
        return chain;
    }

    public static bool HasLetter(string text) => FormatItem().Replace(text, " ").Any(char.IsLetter);

    public static bool HasWord(string text) => Word().IsMatch(FormatItem().Replace(text, " "));

    /// <summary>Two words or more: what tells a sentence or a phrase from a label and from a token.</summary>
    public static bool IsProse(string text) => Prose().IsMatch(FormatItem().Replace(text, ""));

    /// <summary>The piece holds a letter: in its own words, or in a literal that its value is chosen from.</summary>
    public static bool HasLetter(TextPiece piece) => piece.Literal is { } literal ? HasLetter(literal) : InnerLiterals(piece.Node).Any(HasLetter);

    private static bool HasWord(TextPiece piece) => piece.Literal is { } literal ? HasWord(literal) : InnerLiterals(piece.Node).Any(HasWord);

    /// <summary>The literals that a value is chosen between, and those inside the texts that it is chosen between.</summary>
    private static IEnumerable<string> InnerLiterals(ExpressionSyntax value) => Choices(value).SelectMany(c => c switch
    {
        LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) => [literal.Token.ValueText],
        InterpolatedStringExpressionSyntax text => PiecesOf(text).SelectMany(p => p.Literal is { } literal ? [literal] : InnerLiterals(p.Node)),
        BinaryExpressionSyntax sum when sum.IsKind(SyntaxKind.AddExpression) => InnerLiterals(sum.Left).Concat(InnerLiterals(sum.Right)),
        _ => Enumerable.Empty<string>(),
    });

    private static bool IsString(ExpressionSyntax expression) =>
        Bare(expression) is InterpolatedStringExpressionSyntax || Bare(expression).IsKind(SyntaxKind.StringLiteralExpression);

    private static bool IsConcat(InvocationExpressionSyntax call) => call.Expression is MemberAccessExpressionSyntax
    {
        Name.Identifier.ValueText: "Concat",
        Expression: PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.StringKeyword } or IdentifierNameSyntax { Identifier.ValueText: "String" },
    };

    private static IEnumerable<TextPiece> PiecesOf(ExpressionSyntax expression) => Bare(expression) switch
    {
        InterpolatedStringExpressionSyntax interpolated => PiecesOf(interpolated),
        _ => [Piece(expression)],
    };

    private static IEnumerable<TextPiece> PiecesOf(InterpolatedStringExpressionSyntax interpolated)
    {
        foreach (var content in interpolated.Contents)
            if (content is InterpolatedStringTextSyntax text)
                yield return new TextPiece(WordsOf(text), interpolated);
            else if (content is InterpolationSyntax hole)
                yield return new TextPiece(null, hole.Expression, hole.FormatClause?.FormatStringToken.ValueText);
    }

    /// <summary>The text between two holes. Outside a raw string a brace is written twice there, and the compiler's token keeps both.</summary>
    public static string WordsOf(InterpolatedStringTextSyntax text)
    {
        string words = text.TextToken.ValueText;
        return text.Parent is InterpolatedStringExpressionSyntax whole && (whole.StringStartToken.IsKind(SyntaxKind.InterpolatedStringStartToken)
                || whole.StringStartToken.IsKind(SyntaxKind.InterpolatedVerbatimStringStartToken))
            ? words.Replace("{{", "{", StringComparison.Ordinal).Replace("}}", "}", StringComparison.Ordinal) : words;
    }

    private static IEnumerable<TextPiece> PiecesOf(InvocationExpressionSyntax append)
    {
        var arguments = append.ArgumentList.Arguments;
        string name = ((MemberAccessExpressionSyntax)append.Expression).Name.Identifier.ValueText;
        // A builder's text begins at its argument of type string; a format provider or a repeat count is no part of it.
        foreach (var argument in name == "AppendFormat" ? arguments.SkipWhile(a => !IsString(a.Expression)) : arguments)
            foreach (var piece in PiecesOf(argument.Expression)) yield return piece;
        if (name == "AppendLine") yield return new TextPiece("\n", append);
    }

    /// <summary><c>{0}</c> or <c>{0,-8:N0}</c> in the text of <c>string.Format</c>.</summary>
    [GeneratedRegex(@"\{\d+(?:,-?\d+)?(?::[^{}]*)?\}")]
    private static partial Regex FormatItem();

    [GeneratedRegex(@"\p{L}{2}")]
    private static partial Regex Word();

    [GeneratedRegex(@"\p{L}{2,}\s+[\p{L}(“""'{]")]
    private static partial Regex Prose();
}
