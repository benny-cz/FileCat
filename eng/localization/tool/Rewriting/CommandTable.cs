using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <param name="Constant">The command's constant in <c>CommandIds</c>, which names its messages.</param>
internal sealed record ProductCommand(string Id, string Constant, string Title, string Context, string FirstChord);

/// <summary>The default keys of FileCat's commands, as <c>CommandRegistry.CreateDefault</c> gives them.</summary>
internal sealed class CommandTable
{
    private const string Source = "src/FileCat.Core/Commands/CommandRegistry.cs";
    private const string Everywhere = "Global";

    // A row's context where the key belongs to the command that the text describes, and where the area has none.
    private const string OwnContext = "command", NoContext = "none";

    private readonly ILookup<string, ProductCommand> _byChord;

    private CommandTable(IEnumerable<ProductCommand> commands) => _byChord = commands.ToLookup(c => c.FirstChord, StringComparer.Ordinal);

    public static CommandTable Read(ProductCode code)
    {
        if (code.Files.FirstOrDefault(f => f.Path == Source) is not { } file) return new CommandTable([]);
        var model = file.Compilation.GetSemanticModel(file.Tree);
        return new CommandTable(file.Tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(c => c.Expression is IdentifierNameSyntax { Identifier.ValueText: "Add" } && c.ArgumentList.Arguments.Count > 2)
            .Select(c => Command(c, model)).OfType<ProductCommand>());
    }

    /// <summary>The only command whose first default key this is, in the context of an area. Null when there is none or more than one.</summary>
    public ProductCommand? Of(string chord, string context) => context == NoContext ? null
        : _byChord[chord].Where(c => context == OwnContext || c.Context == context || c.Context == Everywhere).ToArray() is [var only] ? only : null;

    private static ProductCommand? Command(InvocationExpressionSyntax add, SemanticModel model)
    {
        if (model.GetSymbolInfo(add).Symbol is not IMethodSymbol method) return null;
        string? id = null, constant = null, title = null, chord = null, context = "Panel";
        foreach (var argument in add.ArgumentList.Arguments)
            switch (Place.ParameterOf(method, add.ArgumentList, argument)?.Name)
            {
                case "id":
                    id = Constant(argument);
                    constant = model.GetSymbolInfo(argument.Expression).Symbol?.Name;
                    break;
                case "title":
                    title = TextShape.Choices(argument.Expression).OfType<LiteralExpressionSyntax>().FirstOrDefault()?.Token.ValueText;
                    break;
                case "ctx":
                    context = model.GetSymbolInfo(argument.Expression).Symbol?.Name;
                    break;
                case "gestures":
                    chord ??= Constant(argument);
                    break;
            }
        return id is null || constant is null || title is null || chord is null || context is null ? null : new ProductCommand(id, constant, title, context, KeyTokens.ChordOf(chord));

        string? Constant(ArgumentSyntax argument) => model.GetConstantValue(argument.Expression) is { HasValue: true, Value: string text } ? text : null;
    }
}
