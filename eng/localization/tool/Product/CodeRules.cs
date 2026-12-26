using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>
/// The rules A-02 to A-18 of <c>CONVERSION_RULES.md</c> §9.2 for one file: what code may not do with a text for people, and
/// where a text has to be a <c>LocalizedText</c> or English.
/// </summary>
internal sealed class CodeRules
{
    private const string KeyChord = "FileCat.Core.Commands.KeyChord";
    private const string Fault = DisplayText.Runtime + ".Fault";
    private const string Loc = DisplayText.Runtime + ".Loc";
    private const string TerminalProject = "FileCat.Terminal";

    /// <summary>The one file that gives a text to the clipboard.</summary>
    private const string TextClipboardFile = "src/FileCat.App/Services/TextClipboard.cs";

    /// <summary>The class of an entry point that lists the catalogs of the components in its process.</summary>
    private const string CatalogList = "ProcessCatalogs";

    // The rules that a marker answers. The others are about how a text is handed on, for which there is no exception; A-12
    // is among them for an exception whose whole message is the system's or another program's own (ErrorText.ForPeople
    // frames such a message, which it can do only while no text of FileCat is attached to the exception).
    private static readonly HashSet<string> s_withMarker = new(StringComparer.Ordinal) { "A-02", "A-03", "A-04", "A-05", "A-12", "A-17" };

    // The formatting engine is where texts are joined and read.
    private static readonly HashSet<string> s_notInRuntime = new(StringComparer.Ordinal) { "A-02", "A-03", "A-04", "A-05", "A-06" };

    private static readonly HashSet<string> s_escaping = new(StringComparer.Ordinal)
    {
        "FileCat.App.Services.Formatters.SafeName", "FileCat.Core.Resources.DisplayNameEscaping.Escape", "FileCat.Terminal.TerminalText.Evidence",
        "FileCat.Terminal.TerminalText.NameEvidence", "FileCat.Terminal.TerminalText.PathEvidence",
    };

    private readonly ProductFile _file;
    private readonly SemanticModel _model;
    private readonly TechnicalPositions _positions;
    private readonly PositionsFile _lists;
    private readonly AccessorMessages _messages;
    private readonly CodeMarkers _markers;
    private readonly FileReport _report;
    private readonly ValueSources _sources;
    private readonly DisplayText _texts;
    private readonly TextUses _uses;
    private readonly bool _isRuntime;

    public CodeRules(ProductFile file, SemanticModel model, TechnicalPositions positions, PositionsFile lists, AccessorMessages messages, CodeMarkers markers, FileReport report)
    {
        (_file, _model, _positions, _lists, _messages, _markers, _report) = (file, model, positions, lists, messages, markers, report);
        _sources = new ValueSources(model);
        _texts = new DisplayText(model, _sources);
        _uses = new TextUses(model, _sources, _texts);
        _isRuntime = file.Tree.GetRoot().DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
            .OfType<BaseNamespaceDeclarationSyntax>().Any(n => n.Name.ToString() == DisplayText.Runtime);
    }

    public void Check()
    {
        foreach (var node in _file.Tree.GetRoot().DescendantNodes())
        {
            CheckUse(node);
            switch (node)
            {
                case InterpolatedStringExpressionSyntax or BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression }:
                    CheckKeys((ExpressionSyntax)node);
                    break;
                case InvocationExpressionSyntax call:
                    if (_model.GetSymbolInfo(call).Symbol is IMethodSymbol method) CheckCall(call, method);
                    break;
                case BaseObjectCreationExpressionSyntax { ArgumentList: { } list } creation:
                    if (_model.GetSymbolInfo(creation).Symbol is not IMethodSymbol constructor) break;
                    CheckArguments(constructor, list);
                    if (SymbolNames.IsException(constructor.ContainingType) && !IsAttached(creation)) CheckException(constructor, list, null);
                    break;
                case ConstructorInitializerSyntax initializer:
                    if (_model.GetSymbolInfo(initializer).Symbol is IMethodSymbol inherited && SymbolNames.IsException(inherited.ContainingType))
                        CheckException(inherited, initializer.ArgumentList, initializer.Parent as ConstructorDeclarationSyntax);
                    break;
                case PrimaryConstructorBaseTypeSyntax initializer:
                    if (_model.GetSymbolInfo(initializer).Symbol is IMethodSymbol primary && SymbolNames.IsException(primary.ContainingType))
                        CheckException(primary, initializer.ArgumentList, null);
                    break;
                case AssignmentExpressionSyntax assignment:
                    CheckAssignment(assignment);
                    break;
                case IdentifierNameSyntax name:
                    CheckName(name);
                    break;
                case FieldDeclarationSyntax { Modifiers: var modifiers } field when modifiers.Any(SyntaxKind.StaticKeyword):
                    foreach (var variable in field.Declaration.Variables) CheckEarly(variable.Initializer?.Value);
                    break;
                case PropertyDeclarationSyntax { Initializer.Value: var value, Modifiers: var modifiers } when modifiers.Any(SyntaxKind.StaticKeyword):
                    CheckEarly(value);
                    break;
                case ConstructorDeclarationSyntax { Modifiers: var modifiers } first when modifiers.Any(SyntaxKind.StaticKeyword):
                    CheckEarly((SyntaxNode?)first.Body ?? first.ExpressionBody);
                    break;
                case ParameterSyntax { Default.Value: var value }:
                    CheckEarly(value);
                    break;
            }
            if (_lists.EnglishDocuments.Any && node is BaseMethodDeclarationSyntax or PropertyDeclarationSyntax) CheckEnglishDocument((MemberDeclarationSyntax)node);
        }
    }

    // A-02, A-03, A-04
    private void CheckUse(SyntaxNode node)
    {
        if (_isRuntime || _uses.Of(node) is not { } use) return;
        string text = Findings.Quote(Code(use.Text));
        switch (use.Operation)
        {
            case TextOperation.Compare: Report("A-02", node, $"compares {text}, a text for people; compare what the text is made from"); break;
            case TextOperation.Search: Report("A-02", node, $"searches in or for {text}, a text for people; look at what the text is made from"); break;
            case TextOperation.Cut: Report("A-02", node, $"cuts {text}, a text for people; write the part that is needed as a message"); break;
            case TextOperation.Case: Report("A-03", node, $"changes the case of {text}, a text for people; write the message in the case that it shows"); break;
            case TextOperation.Pad: Report("A-03", node, $"pads {text}, a text for people, by characters; pad it by cells"); break;
            case TextOperation.Join when !IsForLog(node): Report("A-04", node, $"joins {text}, a text for people, with another text; make them one message, or use a joiner of Fmt"); break;
        }
    }

    // A-06, A-08, A-09, A-14, A-17, A-18 and the arguments of A-05
    private void CheckCall(InvocationExpressionSyntax call, IMethodSymbol method)
    {
        string member = SymbolNames.Full(method);
        CheckArguments(method, call.ArgumentList);
        if (member == Loc + ".UseForTest") Report("A-06", call, "UseForTest is for tests");
        else if (member == Loc + ".EnglishScope" && !IsIn(call, _lists.EnglishScopeSites) || member == Loc + ".LanguageScope" && !IsIn(call, _lists.LanguageScopeSites))
            Report("A-06", call, $"{TechnicalPositions.EnclosingMember(call, _model)} is in no list of {Repository.Positions} for calls of {method.Name}");
        else if (member == Fault + ".New" && method.TypeArguments is [INamedTypeSymbol type] && !HasConstructor(type, withInner: method.Parameters.Length == 2))
            Report("A-07", call, $"{type.Name} has no public constructor for a message{(method.Parameters.Length == 2 ? " and an inner exception" : "")}; create it with its own and use Fault.Attach");
        else if (method is { Name: "Join", ContainingType.SpecialType: SpecialType.System_String })
        {
            foreach (var argument in call.ArgumentList.Arguments)
                if (IsKey(_model.GetTypeInfo(argument.Expression).Type) && !IsForLog(call)) Report("A-17", argument, KeyMessage);
        }
        else if (member == KeyChord + ".ToString" || method is { Name: "ToString", Parameters.Length: 0 } && call.Expression is MemberAccessExpressionSyntax on && IsKey(_model.GetTypeInfo(on.Expression).Type))
        {
            if (!IsForLog(call)) Report("A-17", call, KeyMessage);
        }
        else if (s_escaping.Contains(member))
        {
            foreach (var argument in call.ArgumentList.Arguments)
                if (_texts.IsString(argument.Expression)) Report("A-09", argument, $"{method.Name} escapes {Findings.Quote(Code(argument.Expression))}, whose values are escaped already");
        }
        else if (member is "Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync" or "Avalonia.Input.Platform.IClipboard.SetTextAsync" && _file.Path != TextClipboardFile)
            Report("A-18", call, "a text goes to the clipboard past TextClipboard, which takes the direction marks out of a shown text and leaves the person's own as it is");
        else if (TechnicalPositions.IsConsoleWrite(member, call) && !_isRuntime && !_positions.IsWorker(call, _file.Path, _model))
        {
            foreach (var argument in call.ArgumentList.Arguments)
                if (_texts.Is(argument.Expression)) Report("A-18", argument, $"{Findings.Quote(Code(argument.Expression))} goes to the console; give its LocalizedText to ConsoleText");
        }
    }

    private void CheckArguments(IMethodSymbol method, ArgumentListSyntax list)
    {
        string member = SymbolNames.Full(method);
        var message = DisplayText.IsAccessor(method) ? _messages.Find(method) : null;
        foreach (var argument in list.Arguments)
        {
            var parameter = Place.ParameterOf(method, list, argument);
            string? role = _positions.RoleOf(member, parameter?.Name);
            if (_positions.IsLog(method, parameter)) CheckEnglish(argument.Expression, parameter);
            else if (role == "notification" && method.Name == "Notify") CheckNotification(argument.Expression, parameter);
            if (role is not null) CheckFormatting(argument.Expression);
            if (_file.Project == TerminalProject && _lists.TerminalSinks.Matches(member, parameter?.Name) && _texts.OriginOf(argument.Expression) == TextOrigin.Rendered)
                Report("A-14", argument, $"{method.Name} needs the LocalizedText of {Findings.Quote(Code(argument.Expression))}, not its string");
            if (message?.Arg(parameter?.Name ?? "") is not { } placeholder) continue;
            if (placeholder.Kind is PlaceholderKind.Text or PlaceholderKind.Name or PlaceholderKind.Code) CheckFormatting(argument.Expression);
            if (placeholder.Kind is PlaceholderKind.Text or PlaceholderKind.Name or PlaceholderKind.Path)
                foreach (var source in _sources.PartsOf(argument.Expression))
                    if (source is InvocationExpressionSyntax escaping && _model.GetSymbolInfo(escaping).Symbol is { } function && s_escaping.Contains(SymbolNames.Full(function)))
                        Report("A-09", argument, $"the placeholder {{{placeholder.Name}}} escapes its value; pass it without {function.Name}");
        }
    }

    // A-08
    private void CheckEnglish(ExpressionSyntax value, IParameterSymbol? parameter)
    {
        foreach (var part in _sources.PartsOf(value))
        {
            var type = _model.GetTypeInfo(part).Type;
            if (SymbolNames.IsException(type))
            {
                // A log that takes the exception itself writes it in English.
                if (!SymbolNames.IsException(parameter?.Type)) Report("A-08", In(value, part), "an exception writes its message in the language of the interface; log Fault.EnglishDetails of it");
            }
            else if (IsExceptionMessage(part)) Report("A-08", In(value, part), "the message of an exception is in the language of the interface; log Fault.English of it");
            else if (!DisplayText.IsLocalized(parameter?.Type) && _texts.Direct(part) != TextOrigin.None)
                Report("A-08", In(value, part), $"{Findings.Quote(Code(part))} is in the language of the interface, and a log is in English");
        }
    }

    private void CheckNotification(ExpressionSyntax value, IParameterSymbol? parameter)
    {
        foreach (var part in _sources.PartsOf(value))
            if (IsExceptionMessage(part) || IsRendered(part) || !DisplayText.IsLocalized(parameter?.Type) && _texts.Direct(part) == TextOrigin.Rendered)
                Report("A-08", In(value, part), $"a notification needs the LocalizedText of {Findings.Quote(Code(part))}, which knows its English");
    }

    private bool IsExceptionMessage(ExpressionSyntax value) => value is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Message" } message
        && SymbolNames.IsException(_model.GetTypeInfo(message.Expression).Type);

    private bool IsRendered(ExpressionSyntax value) => value is InvocationExpressionSyntax call && _model.GetSymbolInfo(call).Symbol is IMethodSymbol { Name: "Rendered" } method
        && DisplayText.IsLocalized(method.ContainingType);

    // A-05: the value reaches a text sink, or a placeholder that shows it as it is.
    private void CheckFormatting(ExpressionSyntax value)
    {
        foreach (var formatted in FormattedIn(value, ValueSources.NoVariables()))
            Report("A-05", In(value, formatted), $"{Findings.Quote(Code(formatted))} formats a value for people; pass the value to a placeholder of its type, or use Fmt");
    }

    /// <summary>Where a finding stands: at the part of a value, or at the value when the part comes from a statement further up.</summary>
    private static SyntaxNode In(ExpressionSyntax value, SyntaxNode part) => value.Span.Contains(part.Span) ? part : value;

    private IEnumerable<ExpressionSyntax> FormattedIn(ExpressionSyntax value, HashSet<ISymbol> seen)
    {
        foreach (var source in _sources.Of(value, seen))
        {
            var text = source;
            if (source is InvocationExpressionSyntax call && _model.GetSymbolInfo(call).Symbol is IMethodSymbol method)
            {
                var arguments = call.ArgumentList.Arguments;
                bool isInvariant = arguments.Any(a => IsInvariantCulture(a.Expression));
                if (method.Name == "ToString" && arguments.Count > 0 && TextUses.ReceiverOf(call) is { } receiver && IsNumberOrTime(_model.GetTypeInfo(receiver).Type))
                {
                    // With a pattern of its own and no culture it is a stamp, which is an identifier.
                    if (!isInvariant || !arguments.Any(a => _model.GetConstantValue(a.Expression) is { HasValue: true, Value: string })) yield return source;
                    continue;
                }
                if (method is not { Name: "Create", ContainingType.SpecialType: SpecialType.System_String } || isInvariant || arguments.Count == 0) continue;
                text = arguments[^1].Expression;
            }
            // A text that is in no catalog has its finding.
            if (TextShape.PiecesIn(text, _model) is not { } pieces || TextShape.Of(text, _model) is { HasWords: true }) continue;
            foreach (var piece in pieces.Where(p => p.Literal is null))
                if (piece.Format is not null && IsNumberOrTime(_model.GetTypeInfo(piece.Node).Type)) yield return piece.Node;
                else
                    foreach (var inner in FormattedIn(piece.Node, seen)) yield return inner;
        }
    }

    private bool IsInvariantCulture(ExpressionSyntax value) => _model.GetSymbolInfo(value).Symbol is IPropertySymbol { Name: "InvariantCulture" or "InvariantInfo" };

    private static bool IsNumberOrTime(ITypeSymbol? type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var value] } ? IsNumberOrTime(value)
        : type is not null && TechnicalPositions.IsNumberOrTime(SymbolNames.Full(type));

    // A-07 and A-12
    private void CheckException(IMethodSymbol constructor, ArgumentListSyntax list, ConstructorDeclarationSyntax? ownConstructor)
    {
        foreach (var argument in list.Arguments)
        {
            var parameter = Place.ParameterOf(constructor, list, argument);
            if (parameter?.Type.SpecialType != SpecialType.System_String || TechnicalPositions.IsParameterName(constructor, parameter) || IsOwnParameter(argument.Expression)) continue;
            if (_texts.Is(argument.Expression))
            {
                if (ownConstructor is null || !AttachesText(ownConstructor))
                    Report("A-07", argument, $"the exception loses the message that {Findings.Quote(Code(argument.Expression))} is made from; use Fault");
            }
            else if (_messages.IsMessage(parameter, _file.Compilation) && _sources.Of(argument.Expression).Any(IsWordedElsewhere))
                Report("A-12", argument, $"the exception's message comes from {Findings.Quote(Code(argument.Expression))}; make that a LocalizedText and use Fault");
        }
    }

    /// <summary>A constructor hands its own parameter to the one it calls; what it was given is checked where it was given.</summary>
    private bool IsOwnParameter(ExpressionSyntax value) => TextShape.Bare(value) is IdentifierNameSyntax name && _model.GetSymbolInfo(name).Symbol is IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Constructor } method }
        && SymbolNames.IsException(method.ContainingType) && value.FirstAncestorOrSelf<SyntaxNode>(n => n is ConstructorInitializerSyntax or PrimaryConstructorBaseTypeSyntax) is not null;

    /// <summary>The value is no literal: those are texts in no catalog, and one without a word is no message. A name in the code is none either.</summary>
    private bool IsWordedElsewhere(ExpressionSyntax value) => !value.IsKind(SyntaxKind.NullLiteralExpression) && TextShape.Of(value, _model) is null && !IsNameOf(value)
        && !(value is InvocationExpressionSyntax call && call.ArgumentList.Arguments.Any(a => TextShape.Of(TextShape.Bare(a.Expression), _model) is { HasWords: true })
            && _model.GetSymbolInfo(call).Symbol is IMethodSymbol { ContainingType.Name: "String" or "FormattableString" });

    private bool IsNameOf(ExpressionSyntax value) =>
        value is InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } } && _model.GetConstantValue(value).HasValue;

    private bool IsAttached(BaseObjectCreationExpressionSyntax creation) =>
        creation.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } && IsAttach(call);

    private bool AttachesText(ConstructorDeclarationSyntax constructor) => constructor.DescendantNodes().OfType<InvocationExpressionSyntax>()
        .Any(c => IsAttach(c) && c.ArgumentList.Arguments is [{ Expression: ThisExpressionSyntax }, ..]);

    private bool IsAttach(InvocationExpressionSyntax call) => _model.GetSymbolInfo(call).Symbol is IMethodSymbol { Name: "Attach" } method && SymbolNames.Full(method.ContainingType) == Fault;

    private static bool HasConstructor(INamedTypeSymbol type, bool withInner) => type.InstanceConstructors.Any(c => c.DeclaredAccessibility == Accessibility.Public
        && c.Parameters is [{ Type.SpecialType: SpecialType.System_String }, ..] && (withInner ? c.Parameters.Length == 2 && c.Parameters[1].Type is { Name: "Exception" } : c.Parameters.Length == 1));

    // A-06, A-05 and A-14 for a property
    private void CheckAssignment(AssignmentExpressionSyntax assignment)
    {
        if (_model.GetSymbolInfo(assignment.Left).Symbol is not { } member || member is ILocalSymbol or IParameterSymbol) return;
        if (member.Name is "CurrentCulture" or "CurrentUICulture" or "DefaultThreadCurrentCulture" or "DefaultThreadCurrentUICulture" && IsOfCulture(member))
            Report("A-06", assignment, $"sets {member.Name}; the language and the regional format of a process are set once, at its start");
        else if (_positions.RoleOf(SymbolNames.Full(member), null) is not null) CheckFormatting(assignment.Right);
        if (_file.Project == TerminalProject && _lists.TerminalSinks.Matches(SymbolNames.Full(member), null) && _texts.OriginOf(assignment.Right) == TextOrigin.Rendered)
            Report("A-14", assignment.Right, $"{member.Name} needs the LocalizedText of {Findings.Quote(Code(assignment.Right))}, not its string");
    }

    // A-06 and A-15
    private void CheckName(IdentifierNameSyntax name)
    {
        string text = name.Identifier.ValueText;
        if (text is "CurrentUICulture" or "DefaultThreadCurrentUICulture")
        {
            bool isAssigned = name.FirstAncestorOrSelf<AssignmentExpressionSyntax>() is { } assignment && assignment.Left.Span.Contains(name.Span);
            if (!isAssigned && _model.GetSymbolInfo(name).Symbol is { } property && IsOfCulture(property)) Report("A-06", name, $"reads {text}; the language of the interface is Loc.Language");
        }
        else if (text.EndsWith("Msg", StringComparison.Ordinal) || text.EndsWith("Catalog", StringComparison.Ordinal))
        {
            if (_model.GetSymbolInfo(name).Symbol is not INamedTypeSymbol type || !DisplayText.IsMessagesType(type)
                || SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, _file.Compilation.Assembly)) return;
            bool isCatalogOfProcess = text.EndsWith("Catalog", StringComparison.Ordinal) && name.FirstAncestorOrSelf<TypeDeclarationSyntax>()?.Identifier.ValueText == CatalogList;
            if (!isCatalogOfProcess) Report("A-15", name, $"{text} belongs to {type.ContainingAssembly.Name}, which words its own texts");
        }
    }

    private static bool IsOfCulture(ISymbol member) => member.ContainingType?.Name is "CultureInfo" or "Thread" && SymbolNames.Full(member.ContainingType) is "System.Globalization.CultureInfo" or "System.Threading.Thread";

    // A-13: what runs once, before the language is known, and in a test before the test sets one.
    private void CheckEarly(SyntaxNode? code)
    {
        if (code is null) return;
        foreach (var node in code.DescendantNodesAndSelf(n => n is not LocalFunctionStatementSyntax && (n is not AnonymousFunctionExpressionSyntax function || RunsAtOnce(function))))
            if (node is InvocationExpressionSyntax or MemberAccessExpressionSyntax or IdentifierNameSyntax && IsWholeName(node) && node is ExpressionSyntax value
                && _texts.Direct(value) is not TextOrigin.None and var origin && (origin == TextOrigin.Rendered || !DisplayText.IsLocalized(_model.GetTypeInfo(value).ConvertedType)))
                Report("A-13", value, $"{Findings.Quote(Code(value))} is rendered once, before the language is final; keep the LocalizedText, or render it where it is used");
    }

    /// <summary>A function runs while the code around it runs when that code hands it to LINQ or to a method of a collection. Any other function runs later.</summary>
    private bool RunsAtOnce(AnonymousFunctionExpressionSyntax function) =>
        function.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }
        && _model.GetSymbolInfo(call).Symbol?.ContainingType is { } type
        && (SymbolNames.Full(type) == "System.Array" || SymbolNames.Full(type) is var name && (name.StartsWith("System.Linq.", StringComparison.Ordinal) || name.StartsWith("System.Collections.", StringComparison.Ordinal)));

    /// <summary>The node is no part of a longer name or call, which is looked at itself.</summary>
    private static bool IsWholeName(SyntaxNode node) =>
        node.Parent is not InvocationExpressionSyntax && !(node.Parent is MemberAccessExpressionSyntax member && member.Name == node);

    // A-16
    private void CheckEnglishDocument(MemberDeclarationSyntax member)
    {
        if (_model.GetDeclaredSymbol(member) is not { } symbol || !_lists.EnglishDocuments.Matches(SymbolNames.Full(symbol), null)) return;
        foreach (var parameter in (symbol as IMethodSymbol)?.Parameters ?? [])
            if (DisplayText.IsMarked(parameter) && parameter.DeclaringSyntaxReferences is [var place, ..])
                Report("A-16", place.GetSyntax(), $"{symbol.Name} writes English and takes {parameter.Name}, a text in the language of the interface");
        foreach (var name in member.DescendantNodes().OfType<SimpleNameSyntax>())
            if (_model.GetSymbolInfo(name).Symbol is { Kind: SymbolKind.Property or SymbolKind.Field or SymbolKind.Method } read && DisplayText.IsMarked(read))
                Report("A-16", name, $"{symbol.Name} writes English and reads {read.Name}, a text in the language of the interface");
    }

    private const string KeyMessage = "a key chord writes its stored form; use KeyNames.Display, or ToInvariantString for a record";

    // A-17
    private void CheckKeys(ExpressionSyntax text)
    {
        if (text is BinaryExpressionSyntax && text.Parent is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression }) return;
        foreach (var piece in TextShape.PiecesIn(text, _model) ?? [])
            if (piece.Literal is null && IsKey(_model.GetTypeInfo(piece.Node).Type) && !IsForLog(text)) Report("A-17", piece.Node, KeyMessage);
    }

    private static bool IsKey(ITypeSymbol? type) => type switch
    {
        null => false,
        INamedTypeSymbol { Name: "KeyChord" } => SymbolNames.Full(type) == KeyChord,
        IArrayTypeSymbol { ElementType: var element } => IsKey(element),
        INamedTypeSymbol { TypeArguments: [var element] } => IsKey(element),
        _ => false,
    };

    private bool IsForLog(SyntaxNode text) =>
        text is ExpressionSyntax value && Place.Of(value, _model) is { Kind: PlaceKind.Argument, Member: IMethodSymbol method } place && _positions.IsLog(method, place.Parameter);

    private bool IsIn(SyntaxNode node, MemberPatterns members) => TechnicalPositions.EnclosingMember(node, _model) is { } member && members.Matches(member, null);

    private void Report(string rule, SyntaxNode node, string message)
    {
        if (_isRuntime && s_notInRuntime.Contains(rule)) return;
        if (_markers.Of(node) is { } marker && (marker.Kind == Marker.Pending || s_withMarker.Contains(rule))) return;
        var at = _file.Tree.GetLineSpan(node.Span).StartLinePosition;
        _report.Findings.Add(new Finding(_file.Path, at.Line + 1, at.Character + 1, FindingLevel.Error, rule, message));
    }

    /// <summary>The code of an expression as a finding shows it: on one line and not longer than a glance.</summary>
    private static string Code(SyntaxNode node)
    {
        string code = string.Join(' ', node.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return code.Length <= 60 ? code : code[..59] + "…";
    }
}
