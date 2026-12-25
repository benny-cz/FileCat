using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace FileCat.Localization.Tool;

/// <summary>Plans the conversion of a file: which statements change, to what, and which ones a person has to look at.</summary>
/// <param name="constants">The names of the constants that stand where C# takes nothing but a constant.</param>
internal sealed partial class SitePlanner(PartsFile parts, TechnicalPositions positions, RoleFinder roles, CommandTable commands, IReadOnlySet<string> producers, IReadOnlySet<string> constants)
{
    private const string Runtime = DisplayText.Runtime;
    private const string Terminal = "FileCat.Terminal";

    // A shorter text is more often a name that something is chosen by.
    private const int WordsOfSentence = 4;

    /// <summary>The conversion of every counted text of a file, by statements, in the order of the file.</summary>
    public IReadOnlyList<SitePlan> Plan(ProductFile file)
    {
        var model = file.Compilation.GetSemanticModel(file.Tree);
        var display = new DisplayText(model, new ValueSources(model), producers);
        var texts = new TextPlanner(new PlaceholderRules(v => v.Model == model && display.Is(v.Node)), commands);
        var sites = new Dictionary<SyntaxNode, SitePlan>();
        var frames = new Frames();
        foreach (var root in TextRoots.In(file, model, positions))
        {
            var node = SitePlan.SiteOf(root.Node);
            if (!sites.TryGetValue(node, out var site)) sites.Add(node, site = new SitePlan(file, node));
            Add(site, root, model, texts, frames);
        }
        foreach (var passed in PassedMessage.In(file, model))
        {
            var node = SitePlan.SiteOf(passed.Creation);
            if (!sites.TryGetValue(node, out var site)) sites.Add(node, site = new SitePlan(file, node));
            AddPassed(site, passed, model, frames);
        }
        var planned = sites.Values.SelectMany(s => s.Texts).Select(t => t.Root.Node).ToHashSet<SyntaxNode>();
        var plain = new PlainTexts(planned, model);
        foreach (var (site, message) in frames.Localized) plain.Wrap(site, message);
        return [.. sites.Values.OrderBy(s => s.Node.SpanStart).ThenBy(s => s.Node.Span.End)];
    }

    /// <summary>What was changed around the texts of a file.</summary>
    private sealed class Frames
    {
        private readonly HashSet<SyntaxNode> _known = [];

        /// <summary>The expressions that have to be a <c>LocalizedText</c> now, whatever they choose from.</summary>
        public List<(SitePlan Site, ExpressionSyntax Text)> Localized { get; } = [];

        /// <summary>False when another text has changed the node already.</summary>
        public bool Add(SyntaxNode node) => _known.Add(node);
    }

    private void Add(SitePlan site, TextRoot root, SemanticModel model, TextPlanner planner, Frames frames)
    {
        var names = root.Place.Names;
        if (parts.AreaOf(site.File.Path, names?.Member, names?.Parameter, TechnicalPositions.EnclosingMember(root.Node, model)) is not { } area)
        {
            site.Problem("§8.4: no row of parts.json gives the file an area");
            return;
        }
        if (CatalogBook.IsClosed(area.Component, area.Area))
        {
            site.Problem($"§8.4: the plan writes the messages of the area {area.Area} by hand");
            return;
        }
        bool isException = TechnicalPositions.IsExceptionText(root.Place);
        var (role, isRoleKnown) = RoleOf(root, area, model);
        var context = new TextContext(area, role, isRoleKnown)
        {
            IsDeferred = isException || area.Component == Terminal || IsNotification(root.Place, role) || TakesLocalized(root, model),
            IsException = isException,
            MemberName = MemberReturning(root),
            Mnemonics = GroupOf(root, role),
            ClassName = name => ClassAt(root.Node.SpanStart, name, model),
        };
        var plan = ProblemAround(root) is { } problem ? new TextPlan { Problem = problem } : planner.Plan([.. root.Steps.Select(s => CodeValue.Of(s, model))], context);
        if (root.Node.DescendantTrivia().Any(t => t.IsDirective)) plan.Problem ??= "C-01: the text has a compiler directive in it";
        else if (root.Node.DescendantTrivia().Any(t => (t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia)) && root.Node.Span.Contains(t.Span)))
            plan.Doubt("C-01: a comment in the text goes with it");
        if (IsItem(root) && plan.Messages.Any(m => SourceRules.Words.Count(m.MainText) < WordsOfSentence)) plan.Doubt("C-17: a short text in a list of strings; if the code compares or stores it, keep a token beside it");
        if (plan.Problem is not null) plan.Code = null;

        var text = new PlannedText(root, context, plan) { NeedsString = !IsTyped(root) };
        site.Texts.Add(text);
        if (plan.Problem is not null)
        {
            site.Problem(plan.Problem);
            return;
        }
        foreach (string doubt in plan.Doubts) site.Doubt(doubt);
        AddFrame(site, text, model, frames);
        AddInitializer(site, text, model, frames);
    }

    private (string Role, bool IsKnown) RoleOf(TextRoot root, AreaRow area, SemanticModel model)
    {
        string words = TextShape.Of(TextShape.Choices(root.Steps[0]).First(), model)?.Text
            ?? string.Concat(root.Steps[0].DescendantTokens().Where(t => t.IsKind(SyntaxKind.StringLiteralToken) || t.IsKind(SyntaxKind.InterpolatedStringTextToken)).Select(t => t.ValueText));
        if (area.Component == Terminal && IsHintRow(words, root.IsRow)) return ("hint", true);
        if (root.IsRow) return ("status", true);
        return roles.Of(root.Place, model) is { } role ? (role, true) : (RoleFinder.ByWords(words), false);
    }

    /// <summary>Two items or more with a gap between them, that name keys.</summary>
    private static bool IsHintRow(string words, bool isRow)
    {
        string[] items = [.. Gap().Split(words.Trim(' ')).Where(i => i.Length > 0)];
        int keys = items.Count(i => KeyTokens.Find(i, isHint: true) is [{ Start: 0, Decision: KeyDecision.Key }, ..]);
        return isRow ? items.Length > 1 || keys == items.Length : items.Length > 1 && 2 * keys >= items.Length;
    }

    /// <summary>The text is an element of an array or another collection.</summary>
    private static bool IsItem(TextRoot root)
    {
        SyntaxNode at = root.Node;
        while (at.Parent is ParenthesizedExpressionSyntax or ConditionalExpressionSyntax or SwitchExpressionArmSyntax or SwitchExpressionSyntax) at = at.Parent;
        return at.Parent is ExpressionElementSyntax or InitializerExpressionSyntax { RawKind: (int)SyntaxKind.ArrayInitializerExpression or (int)SyntaxKind.CollectionInitializerExpression };
    }

    /// <summary>A notification takes the message, not its words (rule A-08).</summary>
    private static bool IsNotification(Place place, string role) => role == "notification" && place is { Kind: PlaceKind.Argument, Member.Name: "Notify" };

    private static bool TakesLocalized(TextRoot root, SemanticModel model)
    {
        if (root.Node is InvocationExpressionSyntax call && !root.IsRow && IsRendered(call, model) || WrapperOf(root.Place, model) is not null) return true;
        var type = root.Place switch
        {
            { Kind: PlaceKind.Argument, Parameter: { } parameter } => parameter.Type,
            { Member: IPropertySymbol property } => property.Type,
            { Member: IFieldSymbol field } => field.Type,
            { Member: ILocalSymbol local } => local.Type,
            { Kind: PlaceKind.Returned, Member: IMethodSymbol method } => method.ReturnType,
            _ => null,
        };
        return Holds(type);

        static bool Holds(ITypeSymbol? type) => type switch
        {
            null => false,
            IArrayTypeSymbol array => Holds(array.ElementType),
            INamedTypeSymbol { TypeArguments.Length: > 0 } generic when !DisplayText.IsLocalized(type) => generic.TypeArguments.Any(Holds),
            _ => DisplayText.IsLocalized(type),
        };
    }

    /// <summary>The wrapper around a choice between texts.</summary>
    private static InvocationExpressionSyntax? WrapperOf(Place place, SemanticModel model) =>
        place is { Kind: PlaceKind.Argument, Node.Parent.Parent: InvocationExpressionSyntax wrapper } && IsRendered(wrapper, model) ? wrapper : null;

    private static bool IsRendered(InvocationExpressionSyntax call, SemanticModel model) =>
        model.GetSymbolInfo(call).Symbol is IMethodSymbol { Name: "Rendered" } method && SymbolNames.Full(method.ContainingType) == Runtime + ".LocalizedText";

    /// <summary>The member whose whole work is to return the text (§2.2, rule 0).</summary>
    private static string? MemberReturning(TextRoot root)
    {
        SyntaxNode at = root.Node;
        while (at.Parent is ParenthesizedExpressionSyntax parentheses) at = parentheses;
        var body = at.Parent is ReturnStatementSyntax { Parent: BlockSyntax { Statements.Count: 1 } block } ? block : at.Parent;
        return body is not (ArrowExpressionClauseSyntax or BlockSyntax or EqualsValueClauseSyntax) ? null : body.Parent switch
        {
            MethodDeclarationSyntax method => method.Identifier.ValueText,
            PropertyDeclarationSyntax property when IsStaticOrComputed(property, body) => property.Identifier.ValueText,
            AccessorDeclarationSyntax { Keyword.ValueText: "get", Parent.Parent: PropertyDeclarationSyntax property } => property.Identifier.ValueText,
            VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax field } variable when IsStatic(field.Modifiers) => FieldPrefix().Replace(variable.Identifier.ValueText, ""),
            _ => null,
        };

        static bool IsStaticOrComputed(PropertyDeclarationSyntax property, SyntaxNode body) => body is ArrowExpressionClauseSyntax || IsStatic(property.Modifiers);
    }

    private static bool IsStatic(SyntaxTokenList modifiers) => modifiers.Any(SyntaxKind.StaticKeyword) || modifiers.Any(SyntaxKind.ConstKeyword);

    /// <summary>The group in which the text's access key is unique (§8.3).</summary>
    private static string? GroupOf(TextRoot root, string role)
    {
        if (!CatalogSchema.AccessKeyRoles.Contains(role)) return null;
        var type = root.Node.FirstAncestorOrSelf<BaseTypeDeclarationSyntax>();
        if (type?.Identifier.ValueText == "MainMenuModel" || role == "menuHeader")
        {
            string? menu = root.Node.Ancestors().OfType<TupleExpressionSyntax>().Select(t => t.Arguments[0].Expression).OfType<LiteralExpressionSyntax>().FirstOrDefault(l => l != root.Node)?.Token.ValueText;
            return menu is null ? "mainMenu" : "mainMenu." + menu.Replace("_", "", StringComparison.Ordinal).ToLowerInvariant().Replace(' ', '-');
        }
        if (role != "menuItem") return type is null ? null : "dialog." + type.Identifier.ValueText;
        return root.Node.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText is { } method ? "context." + method : null;
    }

    /// <summary>What the code between the text and its place does with it, when no message can take that over.</summary>
    private static string? ProblemAround(TextRoot root)
    {
        if (root.Node is InvocationExpressionSyntax append && TextShape.Appended(append).Count > 1) return "C-03: the text is appended piece by piece";
        foreach (var around in TextRoots.Around(root))
            if (around is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } call)
                switch (member.Name.Identifier.ValueText)
                {
                    case "Join" when call.ArgumentList.Span.Contains(root.Node.Span):
                        return "C-07: the text is an item of a list that the code joins, or stands between its items";
                    case "Trim" or "TrimStart" or "TrimEnd" or "PadLeft" or "PadRight" or "ToUpper" or "ToUpperInvariant" or "ToLower" or "ToLowerInvariant" or "Replace" or "Insert":
                        return $"C-14: the code changes the finished text with {member.Name.Identifier.ValueText}";
                    case "Concat" when !root.Node.Span.Contains(call.Span) && member.Expression.ToString() is "string" or "String":
                        return "C-03: the text is joined to others";
                }
        return root.Place switch
        {
            { Kind: PlaceKind.Assigned, Node: AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.AddAssignmentExpression } } => "C-03: the text is added to another one with +=",
            { Kind: PlaceKind.Argument, Member: IMethodSymbol { Name: "AppendFormat" or "AppendJoin" or "Insert", ContainingType.Name: "StringBuilder" } } => "C-03: the text is a piece of another one",
            { Kind: PlaceKind.Argument, Node.Parent.Parent: ConstructorInitializerSyntax or PrimaryConstructorBaseTypeSyntax, Member: IMethodSymbol method } when SymbolNames.IsException(method.ContainingType) =>
                "C-10: the exception type words its own message; give it a constructor that takes a LocalizedText",
            { Kind: PlaceKind.Read, Member.Name: "Substring" or "Split" or "Remove" } => $"C-14: the code cuts the text with {root.Place.Member!.Name}",
            _ => null,
        };
    }

    /// <summary>Changes what is directly around the text: an exception's constructor, a wrapper, an append.</summary>
    private static void AddFrame(SitePlan site, PlannedText text, SemanticModel model, Frames frames)
    {
        var place = text.Root.Place;
        if (text.Context.IsException && place.Node is ArgumentSyntax { Parent.Parent: BaseObjectCreationExpressionSyntax creation } message)
        {
            if (!TakesLocalized(text.Root, model)) AddException(site, text, creation, message, (IMethodSymbol)place.Member!, model, frames);
            return;
        }
        if (place.Kind != PlaceKind.Argument) return;
        // A wrapper that is left around a choice between converted texts.
        if (WrapperOf(place, model) is { } wrapper && frames.Add(wrapper))
        {
            // The parentheses stay where the choice needs them.
            var (open, close) = (wrapper.ArgumentList.OpenParenToken, wrapper.ArgumentList.CloseParenToken);
            bool isAlone = wrapper.Parent is ArgumentSyntax or ArrowExpressionClauseSyntax or EqualsValueClauseSyntax or ReturnStatementSyntax or AssignmentExpressionSyntax or SwitchExpressionArmSyntax or ExpressionElementSyntax;
            site.Frame.Add(new FrameEdit(new CodeEdit(TextSpan.FromBounds(wrapper.SpanStart, isAlone ? open.Span.End : open.SpanStart), "")));
            if (isAlone) site.Frame.Add(new FrameEdit(new CodeEdit(close.Span, "")));
            site.Doubt("C-10: the wrapper LocalizedText.Rendered goes");
            frames.Localized.Add((site, wrapper.ArgumentList.Arguments[0].Expression));
        }
        if (place.Member is IMethodSymbol { Name: "Append", ContainingType.Name: "StringBuilder" }) site.Doubt("C-03: the text is a piece of a longer one, or a text of its own");
    }

    /// <summary><c>new X("…")</c> becomes <c>Fault.New&lt;X&gt;(…)</c>, or <c>Fault.Attach(new X(…), …)</c> when the exception takes more (C-10, item 1).</summary>
    private static void AddException(SitePlan site, PlannedText text, BaseObjectCreationExpressionSyntax creation, ArgumentSyntax message, IMethodSymbol constructor, SemanticModel model, Frames frames)
    {
        text.Plan.Rules.Add("C-10");
        if (!frames.Add(creation)) return; // the other arm of a choice
        site.Namespaces.Add(Runtime);
        if (AddNew(site, creation, message, constructor, model))
        {
            frames.Localized.Add((site, message.Expression));
            return;
        }
        if (TextShape.Bare(message.Expression) != TextShape.Bare(text.Root.Node))
        {
            site.Problem("C-10: the exception takes more than its message, and the message is one of several");
            return;
        }
        if (creation.Initializer is not null) site.Doubt("C-10: the exception gets more values after its construction");
        // The text is made twice: once as the message and once for Fault.
        if (!text.Plan.Messages.SelectMany(m => m.Placeholders).All(p => p.Draft.Code is null || IsPlainValue().IsMatch(p.Draft.Code))) site.Doubt("C-10: the values of the message are read twice");
        bool isImplicit = creation is ImplicitObjectCreationExpressionSyntax;
        site.Frame.Add(new FrameEdit(new CodeEdit(new TextSpan(creation.SpanStart, isImplicit ? creation.NewKeyword.Span.Length : 0),
            $"{ClassAt(creation.SpanStart, "Fault", model)}.Attach({(isImplicit ? $"new {TypeOf(creation, constructor, model)}" : "")}")));
        site.Frame.Add(new FrameEdit(new CodeEdit(new TextSpan(creation.Span.End, 0), ", "), text));
    }

    /// <summary>A message that another exception had goes on as a text for people (C-10, item 7).</summary>
    private static void AddPassed(SitePlan site, PassedMessage passed, SemanticModel model, Frames frames)
    {
        if (!frames.Add(passed.Creation)) return; // the message is one of several, and one of the others is a text
        if (!AddNew(site, passed.Creation, passed.Message, passed.Constructor, model))
        {
            site.Problem("C-10: the exception takes more than another one's message; attach the text to it");
            return;
        }
        site.Namespaces.UnionWith([Runtime, PlaceholderRules.Jobs]);
        site.Frame.Add(new FrameEdit(new CodeEdit(passed.Message.Expression.Span, PlaceholderRules.ForPeople(passed.From.ToString()))));
        site.Doubt("C-10: another exception's message, framed when it is not FileCat's own");
    }

    /// <summary>Turns <c>new X(</c> into <c>Fault.New&lt;X&gt;(</c>; false for an exception that takes more than a message and an inner exception.</summary>
    private static bool AddNew(SitePlan site, BaseObjectCreationExpressionSyntax creation, ArgumentSyntax message, IMethodSymbol constructor, SemanticModel model)
    {
        var arguments = creation.ArgumentList!.Arguments;
        bool hasInner = arguments.Count == 2 && SymbolNames.IsException(model.GetTypeInfo(arguments[1].Expression).Type);
        if (creation.Initializer is not null || arguments[0] != message || arguments.Count > 1 && !hasInner || !HasPublicConstructor(constructor.ContainingType, hasInner)) return false;
        site.Frame.Add(new FrameEdit(new CodeEdit(TextSpan.FromBounds(creation.SpanStart, creation.ArgumentList.OpenParenToken.SpanStart), $"{ClassAt(creation.SpanStart, "Fault", model)}.New<{TypeOf(creation, constructor, model)}>")));
        foreach (var argument in arguments.Where(a => a.NameColon is not null))
            site.Frame.Add(new FrameEdit(new CodeEdit(TextSpan.FromBounds(argument.SpanStart, argument.Expression.SpanStart), "")));
        return true;
    }

    private static string TypeOf(BaseObjectCreationExpressionSyntax creation, IMethodSymbol constructor, SemanticModel model) =>
        creation is ObjectCreationExpressionSyntax named ? named.Type.ToString() : constructor.ContainingType.ToMinimalDisplayString(model, creation.SpanStart);

    /// <summary>The name of a class of the localization runtime, in full where a member or a class with the same name hides it.</summary>
    private static string ClassAt(int position, string name, SemanticModel model) =>
        model.LookupSymbols(position, name: name).Any(s => s is not INamedTypeSymbol known || SymbolNames.Full(known) != $"{Runtime}.{name}") ? $"{Runtime}.{name}" : name;

    private static bool HasPublicConstructor(INamedTypeSymbol type, bool withInner) => type.InstanceConstructors.Any(c => c.DeclaredAccessibility == Accessibility.Public
        && c.Parameters.Length == (withInner ? 2 : 1) && c.Parameters[0].Type.SpecialType == SpecialType.System_String && (!withInner || SymbolNames.Full(c.Parameters[1].Type) == "System.Exception"));

    /// <summary>A constant and a static field cannot hold a text in the language of the interface; a property can (C-01a).</summary>
    private void AddInitializer(SitePlan site, PlannedText text, SemanticModel model, Frames frames)
    {
        SyntaxNode? inside = null;
        foreach (var around in text.Root.Node.Ancestors())
        {
            if (around is AnonymousFunctionExpressionSyntax) return; // it runs when it is called
            if (around is ParameterSyntax)
            {
                site.Problem("C-01a: a default value; make the parameter null and give it the text in the method");
                return;
            }
            if (around is ConstructorDeclarationSyntax constructor && constructor.Modifiers.Any(SyntaxKind.StaticKeyword))
            {
                site.Problem("C-01a: a static constructor runs before the language is known");
                return;
            }
            if (around is LocalDeclarationStatementSyntax local)
            {
                if (!local.IsConst || !frames.Add(local)) return;
                text.Plan.Rules.Add("C-01a");
                if (local.Declaration.Variables.FirstOrDefault(v => constants.Contains(v.Identifier.ValueText) || IsUsedInStaticFunction(v)) is { } needed)
                {
                    site.Problem($"C-01a: C# needs {needed.Identifier.ValueText} as a constant somewhere: a case, another constant, a static function in the method");
                    return;
                }
                site.Frame.Add(new FrameEdit(new CodeEdit(TextSpan.FromBounds(local.Modifiers[0].SpanStart, local.Declaration.SpanStart), "")));
                return;
            }
            if (around is StatementSyntax or AccessorDeclarationSyntax or ArrowExpressionClauseSyntax) return;
            if (around is EqualsValueClauseSyntax) inside = around;
            if (around is FieldDeclarationSyntax field)
            {
                if (IsStatic(field.Modifiers) && frames.Add(field)) AddField(site, text, field, (EqualsValueClauseSyntax)inside!, model);
                return;
            }
            if (around is PropertyDeclarationSyntax property)
            {
                if (!IsStatic(property.Modifiers) || !frames.Add(property)) return;
                text.Plan.Rules.Add("C-01a");
                if (property.AccessorList!.Accessors.Any(a => !a.IsKind(SyntaxKind.GetAccessorDeclaration)))
                {
                    site.Problem("C-01a: a static property that can be set starts with the text");
                    return;
                }
                site.Doubt("C-01a: a static property gets its text each time it is read");
                site.Frame.Add(new FrameEdit(new CodeEdit(TextSpan.FromBounds(property.AccessorList!.SpanStart, property.Initializer!.EqualsToken.Span.End), "=>")));
                return;
            }
        }
    }

    /// <summary>A static local function reads no variable of its method, but a constant.</summary>
    private static bool IsUsedInStaticFunction(VariableDeclaratorSyntax constant) => constant.FirstAncestorOrSelf<BlockSyntax>()?.DescendantNodes().OfType<IdentifierNameSyntax>()
        .Any(n => n.Identifier.ValueText == constant.Identifier.ValueText && n.Ancestors().TakeWhile(a => a is not MemberDeclarationSyntax)
            .Any(a => a is LocalFunctionStatementSyntax function && IsStatic(function.Modifiers) || a is AnonymousFunctionExpressionSyntax lambda && IsStatic(lambda.Modifiers))) == true;

    private void AddField(SitePlan site, PlannedText text, FieldDeclarationSyntax field, EqualsValueClauseSyntax value, SemanticModel model)
    {
        text.Plan.Rules.Add("C-01a");
        var variables = field.Declaration.Variables;
        bool isConstant = field.Modifiers.Any(SyntaxKind.ConstKeyword);
        if (variables.Count > 1 || !isConstant && !field.Modifiers.Any(SyntaxKind.ReadOnlyKeyword))
        {
            site.Problem(variables.Count > 1 ? "C-01a: one declaration has several constants" : "C-01a: a static variable starts with the text");
            return;
        }
        if (isConstant && constants.Contains(variables[0].Identifier.ValueText))
        {
            site.Problem($"C-01a: C# needs {variables[0].Identifier.ValueText} as a constant somewhere: an attribute, a case, another constant");
            return;
        }
        var type = model.GetTypeInfo(field.Declaration.Type).Type;
        if (type?.SpecialType != SpecialType.System_String)
        {
            if (type is not IArrayTypeSymbol && type?.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable) != true)
            {
                site.Problem("C-01a: a static object holds the text");
                return;
            }
            site.Doubt("C-01a: a static collection is made each time it is read");
        }
        foreach (var modifier in field.Modifiers)
            if (modifier.IsKind(SyntaxKind.ConstKeyword)) site.Frame.Add(new FrameEdit(new CodeEdit(modifier.Span, "static")));
            else if (modifier.IsKind(SyntaxKind.ReadOnlyKeyword)) site.Frame.Add(new FrameEdit(new CodeEdit(TextSpan.FromBounds(modifier.SpanStart, modifier.GetNextToken().SpanStart), "")));
        site.Frame.Add(new FrameEdit(new CodeEdit(value.EqualsToken.Span, "=>")));
    }

    /// <summary>The place asks for a string, so that a <c>LocalizedText</c> turns into one by itself.</summary>
    private static bool IsTyped(TextRoot root)
    {
        if (root.Node.Parent is ConditionalExpressionSyntax or SwitchExpressionArmSyntax or BinaryExpressionSyntax) return false;
        return root.Place switch
        {
            { Kind: PlaceKind.Argument, Parameter.Type.SpecialType: SpecialType.System_String } => true,
            { Kind: PlaceKind.Assigned, Member: IPropertySymbol { Type.SpecialType: SpecialType.System_String } or IFieldSymbol { Type.SpecialType: SpecialType.System_String } or ILocalSymbol { Type.SpecialType: SpecialType.System_String } } => true,
            { Kind: PlaceKind.Initial, Node.Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Type.IsVar: true } } } => false,
            { Kind: PlaceKind.Initial } => true,
            { Kind: PlaceKind.Returned, Member: IMethodSymbol { ReturnType.SpecialType: SpecialType.System_String } or IPropertySymbol { Type.SpecialType: SpecialType.System_String } } => true,
            _ => false,
        };
    }

    [GeneratedRegex(@"  +")]
    private static partial Regex Gap();

    [GeneratedRegex(@"\A(?:s_|_)")]
    private static partial Regex FieldPrefix();

    /// <summary>A name, a chain of members or a number: reading it twice makes no difference.</summary>
    [GeneratedRegex(@"\A(?:\(long\))?(?:PathValue\.Local\()?[\p{L}\p{N}_.!]+\)?\z")]
    private static partial Regex IsPlainValue();
}
