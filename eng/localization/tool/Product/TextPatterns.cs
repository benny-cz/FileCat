using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>How a text is put together (<c>INVENTORY.md</c> §4). A text can have several of these.</summary>
[Flags]
internal enum TextPatterns
{
    None = 0,
    Plain = 1 << 0,
    Interpolated = 1 << 1,
    Concatenated = 1 << 2,
    BuiltByAppending = 1 << 3,
    AddedToAnother = 1 << 4,
    SpaceAtAnEnd = 1 << 5,
    LowerCaseStart = 1 << 6,
    ChosenPhrase = 1 << 7,
    ArmOfCondition = 1 << 8,
    ArmOfSwitch = 1 << 9,
    InsertedText = 1 << 10,
    PluralHelper = 1 << 11,
    CountTernary = 1 << 12,
    ArmOfCountTernary = 1 << 13,
    NumberBeforeWord = 1 << 14,
    JoinedList = 1 << 15,
    KeyName = 1 << 16,
    Element = 1 << 17,
    InsertedException = 1 << 18,
    TypographicQuotes = 1 << 19,
    StraightQuotes = 1 << 20,
    FormatClause = 1 << 21,
    Number = 1 << 22,
    CaseChange = 1 << 23,
    HintRow = 1 << 24,
    EnumValue = 1 << 25,
    ColonAtTheEnd = 1 << 26,
    LineBreak = 1 << 27,
    Long = 1 << 28,
    StartOfMember = 1 << 29,
}

/// <summary>Finds the patterns of the texts of one file.</summary>
/// <param name="producers">The members whose value is a text (<see cref="TextProducers"/>).</param>
internal sealed class PatternFinder(SemanticModel model, IReadOnlySet<string> producers)
{
    private const int LongText = 200;

    public TextPatterns Of(CodeText code, string? role)
    {
        var text = code.Shape;
        string words = text.Text;
        var patterns = text.Form switch
        {
            TextForm.Literal => TextPatterns.Plain,
            TextForm.Interpolated => TextPatterns.Interpolated,
            TextForm.Concatenation => TextPatterns.Concatenated,
            _ => TextPatterns.BuiltByAppending,
        };
        Set(TextPatterns.AddedToAnother, code.Place.Node.IsKind(SyntaxKind.AddAssignmentExpression));
        Set(TextPatterns.SpaceAtAnEnd, words is [' ', ..] or [.., ' ']);
        Set(TextPatterns.LowerCaseStart, words.Length > 0 && char.IsLower(words[0]));
        Set(TextPatterns.KeyName, KeyTokens.Find(words, role == "hint").Any(t => t.Decision == KeyDecision.Key));
        Set(TextPatterns.HintRow, role == "hint");
        Set(TextPatterns.ColonAtTheEnd, words is [.., ':']);
        Set(TextPatterns.LineBreak, words.Contains('\n'));
        Set(TextPatterns.Long, words.Length > LongText);
        Set(TextPatterns.StartOfMember, IsInDeclaration(code.Place));
        AddPlace(text.Node);
        for (int i = 0; i < text.Pieces.Count; i++)
            if (text.Pieces[i].Literal is null) AddValue(text.Pieces, i);
        return patterns;

        void Set(TextPatterns pattern, bool holds)
        {
            if (holds) patterns |= pattern;
        }

        void AddPlace(SyntaxNode at)
        {
            for (; at.Parent is ParenthesizedExpressionSyntax or ConditionalExpressionSyntax or SwitchExpressionArmSyntax or SwitchExpressionSyntax or CastExpressionSyntax; at = at.Parent)
                if (at.Parent is SwitchExpressionArmSyntax) patterns |= TextPatterns.ArmOfSwitch;
                else if (at.Parent is ConditionalExpressionSyntax condition)
                    patterns |= PluralWording.TestOf(condition.Condition, model) is null ? TextPatterns.ArmOfCondition : TextPatterns.ArmOfCondition | TextPatterns.ArmOfCountTernary;
            Set(TextPatterns.Element, at.Parent is ExpressionElementSyntax or InitializerExpressionSyntax or ArgumentSyntax { Parent: TupleExpressionSyntax });
        }

        void AddValue(IReadOnlyList<TextPiece> pieces, int at)
        {
            var value = pieces[at].Node;
            var type = model.GetTypeInfo(value).Type;
            string before = at > 0 ? pieces[at - 1].Literal ?? "" : "", after = at + 1 < pieces.Count ? pieces[at + 1].Literal ?? "" : "";
            Set(TextPatterns.TypographicQuotes, before is [.., '“'] && after is ['”', ..]);
            Set(TextPatterns.StraightQuotes, before is [.., '"' or '\''] && after.Length > 0 && after[0] == before[^1]);
            Set(TextPatterns.FormatClause, pieces[at].Format is not null);
            bool isNumber = PluralWording.IsInteger(type) || type?.SpecialType is SpecialType.System_Double or SpecialType.System_Single or SpecialType.System_Decimal;
            Set(TextPatterns.Number, isNumber);
            Set(TextPatterns.NumberBeforeWord, isNumber && after is [' ', var letter, ..] && char.IsLower(letter));
            foreach (var choice in TextShape.Choices(value))
            {
                Set(TextPatterns.ChosenPhrase, choice != TextShape.Bare(value) && TextShape.Of(choice, model) is { HasWords: true });
                if (TextShape.Bare(value) is ConditionalExpressionSyntax condition) Set(TextPatterns.CountTernary, PluralWording.TestOf(condition.Condition, model) is not null);
                Set(TextPatterns.EnumValue, IsEnum(model.GetTypeInfo(choice).Type));
                if (model.GetSymbolInfo(choice).Symbol is not { } symbol) continue;
                Set(TextPatterns.InsertedException, symbol is IPropertySymbol { Name: "Message" } && SymbolNames.IsException(symbol.ContainingType));
                Set(TextPatterns.InsertedText, producers.Contains(SymbolNames.Full(symbol)));
                if (symbol is not IMethodSymbol method) continue;
                Set(TextPatterns.PluralHelper, PluralWording.IsHelper(method, model.Compilation));
                Set(TextPatterns.JoinedList, method is { Name: "Join", ContainingType.SpecialType: SpecialType.System_String });
                Set(TextPatterns.CaseChange, method.Name is "ToLower" or "ToUpper" or "ToLowerInvariant" or "ToUpperInvariant");
                Set(TextPatterns.EnumValue, method.Name == "ToString" && choice is InvocationExpressionSyntax call && TextUses.ReceiverOf(call) is { } receiver && IsEnum(model.GetTypeInfo(receiver).Type));
            }
        }
    }

    /// <summary>The text stands where no accessor may be called: in a constant, a default value or the start of a static member.</summary>
    private static bool IsInDeclaration(Place place) => place.Kind == PlaceKind.Initial && place.Member switch
    {
        IFieldSymbol field => field.IsConst || field.IsStatic,
        ILocalSymbol local => local.IsConst,
        IPropertySymbol property => property.IsStatic,
        IParameterSymbol => true,
        _ => false,
    };

    private static bool IsEnum(ITypeSymbol? type) => type is { TypeKind: TypeKind.Enum }
        || type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [{ TypeKind: TypeKind.Enum }] };
}
