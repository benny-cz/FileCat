using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>
/// Multiplies a text out (<c>CONVERSION_RULES.md</c> §3.4 and §3.5): one outcome for each combination of the phrases that code
/// chooses for it.
/// </summary>
internal static partial class TextOutcomes
{
    /// <summary>More outcomes than this are no text that a table could hold.</summary>
    private const int Most = 64;

    private static readonly MemberDecision s_system = new("Loc.Host", DisplayText.Runtime + ".HostSystem", ["Windows", "MacOS", "Linux"]);

    /// <summary>
    /// The outcomes of each piece that a text is joined from, in their order; a text in one piece has its own alone. Null for a
    /// piece with too many.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<Outcome>?> OfPieces(CodeValue text) => text.Node switch
    {
        InterpolatedStringExpressionSyntax interpolated => [.. interpolated.Contents.Select(content => content switch
        {
            InterpolatedStringTextSyntax words => [Outcome.Of(TextShape.WordsOf(words))],
            InterpolationSyntax hole => OfHole(text.Inner(hole.Expression), hole.FormatClause?.FormatStringToken.ValueText),
            _ => null,
        })],
        BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } sum when TextShape.Operands(sum, text.Model) is { Count: > 1 } operands =>
            [.. operands.SelectMany(o => OfPieces(text.Inner(o)))],
        InvocationExpressionSyntax { ArgumentList.Arguments: [.., var inner] } call when text.Symbol is IMethodSymbol method && OnlyPassesOn(method) => OfPieces(text.Inner(inner.Expression)),
        _ => [Of(text)],
    };

    /// <summary>Null when there are too many.</summary>
    public static IReadOnlyList<Outcome>? Of(CodeValue text)
    {
        switch (text.Node)
        {
            case LiteralExpressionSyntax literal when literal.Token.Value is string or char:
                return [Outcome.Of(literal.Token.ValueText)];
            case LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression }:
                return [Outcome.Of("")];
            case InterpolatedStringExpressionSyntax:
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } sum when TextShape.Operands(sum, text.Model).Count > 1:
                return Joined(OfPieces(text));
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } either:
                // The default of a helper's parameter is known to be null.
                return text.Inner(either.Left).Node.IsKind(SyntaxKind.NullLiteralExpression) ? Of(text.Inner(either.Right))
                    : text.Inner(either.Left).Node.IsKind(SyntaxKind.StringLiteralExpression) ? Of(text.Inner(either.Left)) : [OfValue(text, null)];
            case ConditionalExpressionSyntax condition when IsChoice(text, [condition.WhenTrue, condition.WhenFalse]):
                return OfCondition(text, condition);
            case SwitchExpressionSyntax choice when IsChoice(text, choice.Arms.Select(a => a.Expression)):
                return OfSwitch(text, choice);
            case InvocationExpressionSyntax call when text.Symbol is IMethodSymbol method:
                return OfCall(text, call, method);
            case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Empty" } when text.Symbol is IFieldSymbol { ContainingType.SpecialType: SpecialType.System_String }:
                return [Outcome.Of("")];
            case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "NewLine" } when text.Symbol is IPropertySymbol { ContainingType.Name: "Environment" }:
                return [Outcome.Of("\n")];
            default:
                return [OfValue(text, null)];
        }
    }

    /// <summary>
    /// The members that each arm of a <c>switch</c> over an enum is for. Null when an arm tests something else, or is for all the
    /// members that no arm names: the code has to keep that choice.
    /// </summary>
    public static IReadOnlyList<Choice>? MembersOf(SwitchExpressionSyntax choice, CodeValue subject)
    {
        if (subject.Type is not INamedTypeSymbol { TypeKind: TypeKind.Enum } type) return null;
        string? otherwise = choice.Arms.Select(a => a.Expression).OfType<ThrowExpressionSyntax>().FirstOrDefault()?.ToString();
        var decision = new MemberDecision(subject.Code, SymbolNames.Full(type), [.. type.GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue).Select(f => f.Name)])
            { Name = PlaceholderRules.NameOf(subject), IsVisible = IsVisible(type), Throw = otherwise };
        var arms = new List<Choice>();
        foreach (var arm in choice.Arms)
            if (arm.Expression is ThrowExpressionSyntax) arms.Add(new Choice(decision, arms.Count, []));
            else if (arm.WhenClause is null && Named(arm.Pattern)?.ToArray() is { } members) arms.Add(new Choice(decision, arms.Count, members));
            else return null;
        return arms;

        IEnumerable<string>? Named(PatternSyntax pattern) => pattern switch
        {
            ConstantPatternSyntax { Expression: var member } when subject.Model.GetSymbolInfo(member).Symbol is IFieldSymbol field && SymbolEqualityComparer.Default.Equals(field.ContainingType, type) => [field.Name],
            BinaryPatternSyntax { RawKind: (int)SyntaxKind.OrPattern } both when Named(both.Left) is { } left && Named(both.Right) is { } right => left.Concat(right),
            ParenthesizedPatternSyntax inner => Named(inner.Pattern),
            _ => null,
        };
    }

    /// <summary>The choice that a test for the operating system makes: when it holds, and when it does not.</summary>
    public static (Choice Holds, Choice Fails)? SystemOf(ExpressionSyntax condition)
    {
        if (TextShape.Bare(condition) is PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not) return SystemOf(not.Operand) is var (holds, fails) ? (fails, holds) : null;
        string? system = TextShape.Bare(condition).ToString() switch
        {
            "OperatingSystem.IsWindows()" => "Windows",
            "OperatingSystem.IsMacOS()" => "MacOS",
            "OperatingSystem.IsLinux()" => "Linux",
            _ => null,
        };
        return system is null ? null : (new Choice(s_system, 0, [system]), new Choice(s_system, 1, [.. s_system.Members.Where(m => m != system)]));
    }

    /// <summary>An accessor of the same assembly can name the type.</summary>
    private static bool IsVisible(ITypeSymbol type) =>
        type.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal && (type.ContainingType is null || IsVisible(type.ContainingType));

    private static Outcome OfValue(CodeValue value, string? format) => new([], [new OutcomePart(null, value, format)]);

    private static IReadOnlyList<Outcome>? OfHole(CodeValue value, string? format) => format is null ? Of(value) : [OfValue(value, format)];

    private static IReadOnlyList<Outcome>? OfCondition(CodeValue text, ConditionalExpressionSyntax condition)
    {
        Choice holds, fails;
        if (PluralWording.TestOf(condition.Condition, text.Model) is var (number, isForOne))
        {
            var count = new CountDecision(text.Inner(number));
            (holds, fails) = (new Choice(count, isForOne ? 0 : 1), new Choice(count, isForOne ? 1 : 0));
        }
        else if (SystemOf(condition.Condition) is var (here, elsewhere)) (holds, fails) = (here, elsewhere);
        else
        {
            var test = new ConditionDecision(text.Inner(condition.Condition).Code);
            (holds, fails) = (new Choice(test, 0), new Choice(test, 1));
        }
        return Chosen([(holds, Of(text.Inner(condition.WhenTrue))), (fails, Of(text.Inner(condition.WhenFalse)))]);
    }

    private static IReadOnlyList<Outcome>? OfSwitch(CodeValue text, SwitchExpressionSyntax choice)
    {
        var subject = text.Inner(choice.GoverningExpression);
        var arms = MembersOf(choice, subject);
        if (arms is null)
        {
            var decision = new SwitchDecision(subject.Code, [.. choice.Arms.Select(a => new SwitchArm(a.Pattern + (a.WhenClause is null ? "" : " " + a.WhenClause), (a.Expression as ThrowExpressionSyntax)?.ToString()))]);
            arms = [.. choice.Arms.Select((_, i) => new Choice(decision, i))];
        }
        // An arm that throws has no text.
        return Chosen([.. choice.Arms.Zip(arms).Where(a => a.First.Expression is not ThrowExpressionSyntax).Select(a => (a.Second, Of(text.Inner(a.First.Expression))))]);
    }

    private static IReadOnlyList<Outcome>? OfCall(CodeValue text, InvocationExpressionSyntax call, IMethodSymbol method)
    {
        var arguments = call.ArgumentList.Arguments;
        if (OnlyPassesOn(method) && arguments is [.., var passed]) return Of(text.Inner(passed.Expression));
        switch (method.ContainingType?.Name, method.Name)
        {
            case ("String", "Concat") when method.Parameters.All(p => p.Type is not INamedTypeSymbol { TypeArguments.Length: > 0 }):
                return Joined(arguments.Select(a => Of(text.Inner(a.Expression))));
            case ("String", "Format"):
                return OfFormat(text, [.. arguments.Select(a => a.Expression)]);
            case (_, "ToString") when TextUses.ReceiverOf(call) is { } receiver && text.Model.GetTypeInfo(receiver).Type is { } type && TechnicalPositions.IsNumberOrTime(SymbolNames.Full(type)):
                return [OfValue(text.Inner(receiver), arguments.Select(a => TextShape.Bare(a.Expression)).OfType<LiteralExpressionSyntax>().Select(l => l.Token.ValueText).FirstOrDefault())];
        }
        if (!PluralWording.IsHelper(method, text.Model.Compilation) || PluralWording.ResultOf(method) is not { } result || text.ResultOf(call, method, result) is not { } worded) return [OfValue(text, null)];
        // A helper that does more than to word a count stays a value.
        return Of(worded) is { } outcomes && outcomes.All(o => o.Parts.All(p => p.Value is null || PluralWording.IsInteger(p.Value.Type))) ? outcomes : [OfValue(text, null)];
    }

    /// <summary>
    /// The call gives its last argument on as it is: a formatting call, or the wrapper for a text that had no message yet.
    /// </summary>
    private static bool OnlyPassesOn(IMethodSymbol method) =>
        (method.ContainingType?.Name, method.Name) is ("FormattableString", "Invariant" or "CurrentCulture") or ("String", "Create") or ("LocalizedText", "Rendered");

    /// <summary><c>string.Format</c> with its text as a literal; with another text it is a value.</summary>
    private static IReadOnlyList<Outcome>? OfFormat(CodeValue text, IReadOnlyList<ExpressionSyntax> arguments)
    {
        int at = arguments.Index().FirstOrDefault(a => TextShape.Bare(a.Item).IsKind(SyntaxKind.StringLiteralExpression), (-1, null!)).Index;
        if (at < 0) return [OfValue(text, null)];
        string words = ((LiteralExpressionSyntax)TextShape.Bare(arguments[at])).Token.ValueText;
        var parts = new List<IReadOnlyList<Outcome>?>();
        int end = 0;
        foreach (Match item in FormatItem().Matches(words))
        {
            parts.Add([Outcome.Of(Unescaped(words[end..item.Index]))]);
            int argument = at + 1 + int.Parse(item.Groups[1].ValueSpan, CultureInfo.InvariantCulture);
            if (argument >= arguments.Count) return [OfValue(text, null)];
            parts.Add(OfHole(text.Inner(arguments[argument]), item.Groups[2].Success ? item.Groups[2].Value : null));
            end = item.Index + item.Length;
        }
        parts.Add([Outcome.Of(Unescaped(words[end..]))]);
        return Joined(parts);

        static string Unescaped(string words) => words.Replace("{{", "{", StringComparison.Ordinal).Replace("}}", "}", StringComparison.Ordinal);
    }

    /// <summary>One of the arms is a text, so that the others are phrases of it too.</summary>
    private static bool IsChoice(CodeValue text, IEnumerable<ExpressionSyntax> arms) =>
        arms.SelectMany(TextShape.Choices).Any(a => TextShape.Of(text.Inner(a).Node, text.Inner(a).Model) is not null);

    private static IReadOnlyList<Outcome>? Chosen(IReadOnlyList<(Choice Choice, IReadOnlyList<Outcome>? Outcomes)> arms)
    {
        var all = new List<Outcome>();
        foreach (var (choice, outcomes) in arms)
        {
            if (outcomes is null) return null;
            // What an arm decides once more is decided already.
            all.AddRange(outcomes.Select(o => new Outcome([choice], []).Then(o)).OfType<Outcome>());
        }
        return all.Count <= Most ? all : null;
    }

    /// <summary>The outcomes of pieces that stand side by side; null when there are too many.</summary>
    public static IReadOnlyList<Outcome>? Joined(IEnumerable<IReadOnlyList<Outcome>?> parts)
    {
        List<Outcome> all = [Outcome.Of("")];
        foreach (var part in parts)
        {
            if (part is null) return null;
            all = [.. all.SelectMany(before => part.Select(before.Then)).OfType<Outcome>()];
            if (all.Count > Most) return null;
        }
        return all;
    }

    [GeneratedRegex(@"\{(\d+)(?:,-?\d+)?(?::([^{}]*))?\}")]
    private static partial Regex FormatItem();
}
