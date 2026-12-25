using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;

namespace FileCat.Localization.Tool;

/// <summary>One semantic model for each file, for analyses that ask about the same code: a model keeps what it has found out.</summary>
internal sealed class SemanticModels
{
    private readonly ConcurrentDictionary<SyntaxTree, SemanticModel> _models = new();

    public SemanticModel Of(ProductFile file) => Of(file.Tree, file.Compilation);

    public SemanticModel Of(SyntaxTree tree, Compilation compilation) => _models.GetOrAdd(tree, t => compilation.GetSemanticModel(t));
}
