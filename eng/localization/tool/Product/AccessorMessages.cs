using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>What the source catalogs and the declarations of exception types say about an argument.</summary>
internal sealed class AccessorMessages(SourceSet sources)
{
    private const string Accessors = "Msg", Messages = ".Messages", Deferred = "Text";

    private readonly ConcurrentDictionary<ISymbol, bool> _isMessage = new(SymbolEqualityComparer.Default);

    /// <summary>The message that a member of a generated accessor class shows; null when the catalogs have it no more.</summary>
    public SourceMessage? Find(IMethodSymbol accessor) => IdOf(accessor) is { } id ? sources.Find(id) : null;

    /// <summary>The ID of the message that a member shows; null for one that no catalog gave.</summary>
    public static string? IdOf(ISymbol member)
    {
        var shown = member switch { IMethodSymbol method => method.ReturnType, IPropertySymbol property => property.Type, _ => null };
        if (shown is null || member.ContainingType is not { ContainingType: null } type || !type.Name.EndsWith(Accessors, StringComparison.Ordinal)
            || SymbolNames.Full(type.ContainingNamespace) is var space && !space.EndsWith(Messages, StringComparison.Ordinal)) return null;
        string name = DisplayText.IsLocalized(shown) && member.Name.EndsWith(Deferred, StringComparison.Ordinal) ? member.Name[..^Deferred.Length] : member.Name;
        return new MessageId(space[..^Messages.Length], type.Name[..^Accessors.Length], name).ToString();
    }

    /// <summary>
    /// The parameter of an exception's constructor is its message: it is called so, or the constructor hands it on as one.
    /// </summary>
    public bool IsMessage(IParameterSymbol parameter, Compilation compilation) =>
        parameter.Name == "message" || _isMessage.GetOrAdd(parameter, p => IsHandedOn((IParameterSymbol)p, compilation));

    private bool IsHandedOn(IParameterSymbol parameter, Compilation compilation)
    {
        if (parameter.ContainingSymbol is not IMethodSymbol { DeclaringSyntaxReferences: [var place, ..] } || !compilation.ContainsSyntaxTree(place.SyntaxTree)) return false;
        SyntaxNode? initializer = place.GetSyntax() switch
        {
            ConstructorDeclarationSyntax { Initializer: { } called } => called,
            TypeDeclarationSyntax { BaseList: { } bases } => bases.Types.OfType<PrimaryConstructorBaseTypeSyntax>().FirstOrDefault(),
            _ => null,
        };
        if (initializer?.ChildNodes().OfType<ArgumentListSyntax>().FirstOrDefault() is not { } list
            || compilation.GetSemanticModel(place.SyntaxTree).GetSymbolInfo(initializer).Symbol is not IMethodSymbol inherited) return false;
        return list.Arguments.Any(a => TextShape.Bare(a.Expression) is IdentifierNameSyntax name && name.Identifier.ValueText == parameter.Name
            && Place.ParameterOf(inherited, list, a) is { } given && IsMessage(given, compilation));
    }
}
