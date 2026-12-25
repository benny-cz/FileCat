using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>What code can do with a text for people besides showing it.</summary>
internal enum TextOperation { Compare, Search, Cut, Case, Pad, Join, Parse }

/// <param name="Node">The expression that does it.</param>
/// <param name="Text">The text that it reads.</param>
internal readonly record struct TextUse(TextOperation Operation, SyntaxNode Node, ExpressionSyntax Text);

/// <summary>Finds the operations on texts for people that the rules A-02, A-03 and A-04 are about.</summary>
internal sealed class TextUses(SemanticModel model, ValueSources sources, DisplayText texts)
{
    /// <summary>What a node itself does with a text; the nodes inside it are asked for themselves.</summary>
    public TextUse? Of(SyntaxNode node) => node switch
    {
        BinaryExpressionSyntax { RawKind: (int)SyntaxKind.EqualsExpression or (int)SyntaxKind.NotEqualsExpression } both =>
            IsNull(both.Left) || IsNull(both.Right) ? null : Use(TextOperation.Compare, node, both.Left, both.Right),
        BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } sum => Joined(sum),
        InterpolatedStringExpressionSyntax text => Joined(text),
        IsPatternExpressionSyntax test => HasText(test.Pattern) ? Use(TextOperation.Compare, node, test.Expression) : null,
        SwitchExpressionSyntax choice => choice.Arms.Any(a => HasText(a.Pattern)) ? Use(TextOperation.Compare, node, choice.GoverningExpression) : null,
        SwitchStatementSyntax choice => choice.Sections.SelectMany(s => s.Labels).Any(HasText) ? Use(TextOperation.Compare, node, choice.Expression) : null,
        SubpatternSyntax { ExpressionColon: { } member } part => HasText(part.Pattern) && texts.Direct(member.Expression) != TextOrigin.None
            ? new TextUse(TextOperation.Compare, node, member.Expression) : null,
        ElementAccessExpressionSyntax { ArgumentList.Arguments: [{ Expression: var place }] } access when model.GetTypeInfo(place).Type is { Name: "Range" } =>
            Use(TextOperation.Cut, node, access.Expression),
        InvocationExpressionSyntax call when model.GetSymbolInfo(call).Symbol is IMethodSymbol method => OfCall(call, method),
        _ => null,
    };

    /// <summary>What a member is called on; null for a bare name and for a type.</summary>
    public static ExpressionSyntax? ReceiverOf(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax member => member.Expression,
        MemberBindingExpressionSyntax => call.FirstAncestorOrSelf<ConditionalAccessExpressionSyntax>()?.Expression,
        _ => null,
    };

    private TextUse? OfCall(InvocationExpressionSyntax call, IMethodSymbol method)
    {
        var arguments = call.ArgumentList.Arguments;
        var receiver = ReceiverOf(call);
        bool isOfString = method.ContainingType.SpecialType == SpecialType.System_String || method.ContainingType.Name is "MemoryExtensions" or "Enumerable";
        switch (method.Name)
        {
            case "Equals" or "SequenceEqual":
                return arguments.Any(a => IsNull(a.Expression)) ? null : Read(TextOperation.Compare);
            case "Contains" or "StartsWith" or "EndsWith" or "IndexOf" or "LastIndexOf" or "IndexOfAny" or "LastIndexOfAny" or "ContainsAny":
                return Read(TextOperation.Search);
            case "Replace" or "Split" or "Substring" or "Remove" when isOfString:
            case "Trim" or "TrimStart" or "TrimEnd" when isOfString && arguments.Count > (method.ReducedFrom is null && method.IsStatic ? 1 : 0):
                return Read(TextOperation.Cut);
            case "ToUpper" or "ToLower" or "ToUpperInvariant" or "ToLowerInvariant" or "ToTitleCase":
                // char.ToUpper(text[0]) changes the case of the text too.
                return Read(TextOperation.Case) ?? (arguments.Select(a => a.Expression).OfType<ElementAccessExpressionSyntax>().FirstOrDefault() is { } letter
                    ? Use(TextOperation.Case, call, letter.Expression) : null);
            case "PadLeft" or "PadRight" when isOfString:
                return Read(TextOperation.Pad);
            case "Parse" or "TryParse" or "ParseExact" or "TryParseExact":
                return Read(TextOperation.Parse);
            case "Concat" or "Join" when method.ContainingType.SpecialType == SpecialType.System_String:
                return Joined(call, arguments);
            case "Append" or "AppendLine" or "AppendFormat" or "AppendJoin" when method.ContainingType.Name == "StringBuilder":
                return JoinedByBuilder(call);
            default:
                return method.ContainingType is { Name: "Regex" } type && SymbolNames.Full(type) == "System.Text.RegularExpressions.Regex" ? Read(TextOperation.Search) : null;
        }

        TextUse? Read(TextOperation operation) => Use(operation, call,
        [
            .. receiver is null ? [] : (ReadOnlySpan<ExpressionSyntax>)[receiver],
            .. arguments.Where(a => Place.ParameterOf(method, call.ArgumentList, a)?.Name is not ("newValue" or "replacement" or "comparisonType" or "comparer")).Select(a => a.Expression),
        ]);
    }

    private TextUse? Use(TextOperation operation, SyntaxNode node, params ReadOnlySpan<ExpressionSyntax> read)
    {
        foreach (var value in read)
            if (texts.IsString(value)) return new TextUse(operation, node, value);
        return null;
    }

    /// <summary>A sum or an interpolation with two texts, or with one and a literal that holds a letter.</summary>
    private TextUse? Joined(ExpressionSyntax text)
    {
        // The parts of a sum are those of the sum that it is a part of.
        if (text is BinaryExpressionSyntax && text.Parent is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression }) return null;
        return TextShape.PiecesIn(text, model) is { } pieces ? Joined(text, pieces) : null;
    }

    private TextUse? Joined(SyntaxNode node, IEnumerable<TextPiece> pieces)
    {
        ExpressionSyntax? first = null;
        int count = 0;
        bool hasLetter = false;
        foreach (var piece in pieces)
        {
            hasLetter |= TextShape.HasLetter(piece);
            if (piece.Literal is not null || TextIn(piece.Node) is not { } text) continue;
            first ??= text;
            count++;
        }
        return first is not null && (count > 1 || hasLetter) ? new TextUse(TextOperation.Join, node, first) : null;
    }

    /// <summary>
    /// The value when it is a text for people; otherwise the first of those that it joins, as in <c>more ? "\n" + text : ""</c>.
    /// </summary>
    private ExpressionSyntax? TextIn(ExpressionSyntax value) =>
        texts.Is(value) ? value : sources.PartsOf(value).FirstOrDefault(p => texts.Direct(p) != TextOrigin.None);

    /// <summary><c>string.Join</c> or <c>string.Concat</c>: a sequence of texts is more than one.</summary>
    private TextUse? Joined(InvocationExpressionSyntax call, SeparatedSyntaxList<ArgumentSyntax> arguments)
    {
        var pieces = arguments.Select(a => new TextPiece(TextShape.Bare(a.Expression) is LiteralExpressionSyntax literal ? literal.Token.ValueText : null, a.Expression)).ToArray();
        foreach (var piece in pieces)
            if (piece.Literal is null && IsSequence(piece.Node) && (ElementOf(model.GetTypeInfo(piece.Node).Type) is var element && DisplayText.IsLocalized(element)
                || sources.ElementsOf(piece.Node).Any(texts.Is))) return new TextUse(TextOperation.Join, call, piece.Node);
        return Joined(call, pieces);
    }

    /// <summary>The <c>Append</c> calls that a statement chains, line by line: a line of a report is a text of its own.</summary>
    private TextUse? JoinedByBuilder(InvocationExpressionSyntax call)
    {
        if (call.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Append" or "AppendLine" or "AppendFormat" or "AppendJoin" }) return null;
        var line = new List<TextPiece>();
        foreach (var append in TextShape.Appended(call))
        {
            string name = ((MemberAccessExpressionSyntax)append.Expression).Name.Identifier.ValueText;
            if (name == "AppendJoin" && Joined(append, append.ArgumentList.Arguments) is { } joined) return joined;
            line.AddRange(append.ArgumentList.Arguments.SelectMany(a => TextShape.PiecesIn(a.Expression, model) ?? [TextShape.Piece(a.Expression)]));
            if (name != "AppendLine") continue;
            if (Joined(call, line) is { } inLine) return inLine;
            line.Clear();
        }
        return Joined(call, line);
    }

    private bool IsSequence(ExpressionSyntax value) => model.GetTypeInfo(value) is var type && (type.Type ?? type.ConvertedType) is { SpecialType: not SpecialType.System_String } sequence
        && (sequence is IArrayTypeSymbol || sequence.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable) || sequence.SpecialType == SpecialType.System_Collections_IEnumerable
            || sequence.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);

    private static ITypeSymbol? ElementOf(ITypeSymbol? sequence) => sequence switch
    {
        IArrayTypeSymbol array => array.ElementType,
        INamedTypeSymbol { TypeArguments: [var element] } => element,
        _ => null,
    };

    private bool HasText(SwitchLabelSyntax label) => label switch
    {
        CaseSwitchLabelSyntax value => IsText(value.Value),
        CasePatternSwitchLabelSyntax pattern => HasText(pattern.Pattern),
        _ => false,
    };

    /// <summary>The pattern compares the value itself with a string or a character; <c>null</c>, a type and <c>Length</c> are no text.</summary>
    private bool HasText(PatternSyntax pattern) => pattern switch
    {
        ConstantPatternSyntax constant => IsText(constant.Expression),
        RelationalPatternSyntax relation => IsText(relation.Expression),
        ParenthesizedPatternSyntax inner => HasText(inner.Pattern),
        UnaryPatternSyntax inner => HasText(inner.Pattern),
        BinaryPatternSyntax both => HasText(both.Left) || HasText(both.Right),
        ListPatternSyntax list => list.Patterns.Any(HasText),
        _ => false,
    };

    private bool IsText(ExpressionSyntax constant) => model.GetConstantValue(constant) is { HasValue: true, Value: string or char };

    private static bool IsNull(ExpressionSyntax value) => TextShape.Bare(value).IsKind(SyntaxKind.NullLiteralExpression) || TextShape.Bare(value).IsKind(SyntaxKind.DefaultLiteralExpression);
}
