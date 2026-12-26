using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>
/// Finds the role of a text by what shows it (<c>CONVERSION_RULES.md</c> §2.3). A text that goes through variables, parameters
/// and members of FileCat's is followed to the places that read those.
/// </summary>
internal sealed partial class RoleFinder(ProductCode code, TechnicalPositions positions, SemanticModels models)
{
    private const int MostSteps = 4, MostUses = 300, WordsOfASentence = 4;

    // The rows of the table: of the places that show one text, the first row decides.
    private static readonly string[] s_order =
    [
        "error", "commandTitle", "keyBar", "commandDescription", "keywords", "accessibleName", "accessibleHelp", "announcement", "tooltip", "button", "menuItem", "menuHeader",
        "title", "dialogBody", "question", "placeholderText", "column", "inspectorLabel", "inspectorValue", "choice", "notification", "status", "hint", "installer", "native", "system",
        "proposedName", "typedWord", "help", "report", "consoleHelp", "label",
    ];

    // Both are made at once: a search that waited for them on the threads of the pool would stop the others.
    private readonly ILookup<string, (ProductFile File, SimpleNameSyntax Name)> _uses = Uses(code, models);
    private readonly ILookup<string, (ProductFile File, BaseMethodDeclarationSyntax Method)> _methods = Methods(code);
    private readonly ConcurrentDictionary<string, IReadOnlyList<Use>> _usesOfHolders = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Holder, int Steps), Found> _found = new();

    /// <summary>What holds a text on its way: a member, or a variable, a parameter or a local function in one file.</summary>
    /// <param name="Model">The semantic model of a variable's file; null for a member.</param>
    private sealed record Holder(string Key, ISymbol Symbol, SemanticModel? Model);

    /// <summary>One place that a text goes to: one that shows it, or one that holds it.</summary>
    /// <param name="IsPart">The place takes a longer text, which has the text in it.</param>
    private readonly record struct Use(string? Role, Holder? Holder, bool IsPart);

    /// <summary>The best role so far; a role of the text itself is better than any of a longer text.</summary>
    private readonly record struct Found(int Row, bool IsPart)
    {
        public static Found None => new(int.MaxValue, IsPart: true);

        public string? Role => Row < s_order.Length ? s_order[Row] : null;

        public Found Or(Found other) => (IsPart, Row).CompareTo((other.IsPart, other.Row)) <= 0 ? this : other;
    }

    /// <summary>The role that the places which show the text give it; null when none is known.</summary>
    public string? Of(Place place, SemanticModel model) => Of(UseOf(place, model, isPart: false), MostSteps).Role;

    /// <summary>The role of a text of which nothing but its words is known: a sentence or a label.</summary>
    public static string ByWords(string text) => SentenceEnd().IsMatch(text) || SourceRules.Words.Count(text) >= WordsOfASentence ? "status" : "label";

    private Found Of(Use use, int steps)
    {
        if (use.Role is { } role) return new Found(Array.IndexOf(s_order, role) is >= 0 and var row ? row : int.MaxValue, use.IsPart);
        if (use.Holder is not { } holder || steps == 0) return Found.None;
        if (!_found.TryGetValue((holder.Key, steps), out var best))
        {
            best = Found.None;
            foreach (var next in _usesOfHolders.GetOrAdd(holder.Key, _ => UsesOf(holder))) best = best.Or(Of(next, steps - 1));
            _found[(holder.Key, steps)] = best;
        }
        return best with { IsPart = best.IsPart || use.IsPart };
    }

    private Use UseOf(Place place, SemanticModel model, bool isPart)
    {
        if (positions.RoleOf(place) is { } role) return new Use(role, null, isPart);
        // In code that is converted already, a text goes through the mechanism: into another text, or into its wrapper.
        if (place is { Kind: PlaceKind.Argument, Member: IMethodSymbol method, Node.Parent.Parent: InvocationExpressionSyntax call })
        {
            if (DisplayText.IsAccessor(method) || method.ContainingType is { Name: "Fmt" } helper && SymbolNames.Full(helper) == DisplayText.Runtime + ".Fmt") return UseOf(Place.Of(call, model), model, isPart: true);
            if (DisplayText.IsLocalized(method.ContainingType)) return UseOf(Place.Of(call, model), model, isPart);
        }
        return new Use(null, HolderOf(place, model), isPart);
    }

    private Holder? HolderOf(Place place, SemanticModel model)
    {
        switch (place.Kind, place.Member)
        {
            case (PlaceKind.Assigned or PlaceKind.Initial or PlaceKind.Returned, { } member):
                return HolderOf(member, model);
            case (PlaceKind.Argument, IMethodSymbol { Name: "Add" or "AddRange" or "Insert" or "Append" or "AppendLine" or "Enqueue" or "Push", DeclaringSyntaxReferences.IsEmpty: true } add)
                when add.ContainingType is { } type && (type.Name == "StringBuilder" || type.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable)):
                return place.Node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } call && TextUses.ReceiverOf(call) is { } list && model.GetSymbolInfo(list).Symbol is { } held ? HolderOf(held, model) : null;
            case (PlaceKind.Argument, IMethodSymbol method) when place.Parameter is { } parameter:
                return HolderOf(method, parameter, model);
            default:
                return null;
        }
    }

    private static Holder? HolderOf(ISymbol symbol, SemanticModel model) => symbol switch
    {
        ILocalSymbol or IParameterSymbol or IMethodSymbol { MethodKind: MethodKind.LocalFunction } => Variable(symbol.OriginalDefinition, model),
        IFieldSymbol or IPropertySymbol or IMethodSymbol { MethodKind: MethodKind.Ordinary } => new Holder(SymbolNames.Full(symbol), symbol, null),
        _ => null,
    };

    /// <summary>What a method of FileCat's does with a value that it is given; for a record, what reads the property.</summary>
    private Holder? HolderOf(IMethodSymbol method, IParameterSymbol parameter, SemanticModel model)
    {
        if (method.MethodKind == MethodKind.Constructor && method.ContainingType.GetMembers(parameter.Name).OfType<IPropertySymbol>().FirstOrDefault() is { } property) return HolderOf(property, model);
        var definition = parameter.OriginalDefinition;
        if (definition.DeclaringSyntaxReferences is [var declaration, ..])
            return declaration.SyntaxTree == model.SyntaxTree ? Variable(definition, model)
                : model.Compilation.ContainsSyntaxTree(declaration.SyntaxTree) ? Variable(definition, models.Of(declaration.SyntaxTree, model.Compilation)) : null;

        // A method of another project comes from its assembly here; its source is among the product's files.
        string name = SymbolNames.Full(method), simple = method.MethodKind == MethodKind.Constructor ? method.ContainingType.Name : method.Name;
        foreach (var (file, source) in _methods[simple])
            if (source.ParameterList.Parameters.Count == method.Parameters.Length && models.Of(file) is var own && own.GetDeclaredSymbol(source) is { } declared && SymbolNames.Full(declared) == name
                && declared.Parameters.FirstOrDefault(p => p.Name == parameter.Name) is { } same && same.Type.Name == parameter.Type.Name)
                return Variable(same, own);
        return null;
    }

    private static Holder? Variable(ISymbol variable, SemanticModel model) => variable.DeclaringSyntaxReferences is [var declaration, ..] && declaration.SyntaxTree == model.SyntaxTree
        ? new Holder($"{declaration.SyntaxTree.FilePath}:{declaration.Span.Start}:{variable.Name}", variable, model) : null;

    private IReadOnlyList<Use> UsesOf(Holder holder)
    {
        if (holder.Model is not { } model) return [.. _uses[holder.Key].Take(MostUses).Select(u => UseOf(u.Name, models.Of(u.File))).OfType<Use>()];
        // What reads a variable stands in the member that declares it.
        var declaration = holder.Symbol.DeclaringSyntaxReferences[0].GetSyntax();
        SyntaxNode scope = declaration.FirstAncestorOrSelf<MemberDeclarationSyntax>(m => m is not GlobalStatementSyntax) ?? model.SyntaxTree.GetRoot();
        return [.. scope.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(n => n.Identifier.ValueText == holder.Symbol.Name && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(n).Symbol?.OriginalDefinition, holder.Symbol))
            .Take(MostUses).Select(n => UseOf(n, model)).OfType<Use>()];
    }

    /// <summary>Where the value goes that a name stands for; null where the name is given a value.</summary>
    private Use? UseOf(SimpleNameSyntax name, SemanticModel model)
    {
        ExpressionSyntax value = name;
        if (value.Parent is MemberAccessExpressionSyntax access && access.Name == value) value = access;
        if (value.Parent is MemberBindingExpressionSyntax binding) value = binding;
        if (value.Parent is InvocationExpressionSyntax call && call.Expression == value) value = call;
        if (value is MemberBindingExpressionSyntax or InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax } && value.FirstAncestorOrSelf<ConditionalAccessExpressionSyntax>() is { } conditional) value = conditional;
        if (value.Parent is AssignmentExpressionSyntax assignment && assignment.Left == value || value.Parent is NameColonSyntax or NameEqualsSyntax) return null;
        var place = Place.Of(value, model);
        bool isPart = value.Ancestors().TakeWhile(a => a != place.Node).Any(a => a is InterpolationSyntax || a.IsKind(SyntaxKind.AddExpression));
        return UseOf(place, model, isPart);
    }

    /// <summary>Where the product names a member that can hold a text, by the member's full name.</summary>
    private static ILookup<string, (ProductFile File, SimpleNameSyntax Name)> Uses(ProductCode code, SemanticModels models)
    {
        var names = code.Files.AsParallel().SelectMany(f => f.Tree.GetRoot().DescendantNodes().SelectMany(NamesOfTexts)).ToHashSet(StringComparer.Ordinal);
        return code.Files.AsParallel().AsOrdered().SelectMany(file =>
        {
            var model = models.Of(file);
            return file.Tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>().Where(n => names.Contains(n.Identifier.ValueText))
                .Select(n => (Member: model.GetSymbolInfo(n).Symbol is { Kind: SymbolKind.Field or SymbolKind.Property or SymbolKind.Method } symbol ? SymbolNames.Full(symbol) : null, Use: (file, n)))
                .Where(u => u.Member is not null).ToArray();
        }).ToLookup(u => u.Member!, u => u.Use, StringComparer.Ordinal);
    }

    /// <summary>The methods and constructors of the product that take a text.</summary>
    private static ILookup<string, (ProductFile File, BaseMethodDeclarationSyntax Method)> Methods(ProductCode code) =>
        code.Files.AsParallel().AsOrdered().SelectMany(f => f.Tree.GetRoot().DescendantNodes().OfType<BaseMethodDeclarationSyntax>()
                .Where(m => m.ParameterList.Parameters.Any(p => p.Type is { } type && HoldsText(type))).Select(m => (f, m)))
            .ToLookup(m => m.m switch { MethodDeclarationSyntax method => method.Identifier.ValueText, ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText, _ => "" }, StringComparer.Ordinal);

    private static IEnumerable<string> NamesOfTexts(SyntaxNode node) => node switch
    {
        MethodDeclarationSyntax method when HoldsText(method.ReturnType) => [method.Identifier.ValueText],
        PropertyDeclarationSyntax property when HoldsText(property.Type) => [property.Identifier.ValueText],
        FieldDeclarationSyntax field when HoldsText(field.Declaration.Type) => field.Declaration.Variables.Select(v => v.Identifier.ValueText),
        ParameterSyntax { Type: { } type, Parent.Parent: TypeDeclarationSyntax } parameter when HoldsText(type) => [parameter.Identifier.ValueText],
        _ => [],
    };

    private static bool HoldsText(TypeSyntax type) => type.ToString() is var name && (name.Contains("string", StringComparison.Ordinal) || name.Contains("LocalizedText", StringComparison.Ordinal));

    [GeneratedRegex(@"[.!?…][”""’')\]]*\z|[.!?] ")]
    private static partial Regex SentenceEnd();
}
