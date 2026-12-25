using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace FileCat.Localization.Tool;

/// <summary>The product's code while the rewriter changes it. A change gives a new workspace; the old one stays as it is.</summary>
internal sealed class ProductWorkspace
{
    private readonly Repository _repository;
    private readonly ImmutableDictionary<string, CSharpCompilation> _projects;
    private readonly ImmutableDictionary<string, SyntaxTree> _trees;

    private ProductWorkspace(Repository repository, ImmutableDictionary<string, CSharpCompilation> projects, ImmutableDictionary<string, SyntaxTree> trees) =>
        (_repository, _projects, _trees) = (repository, projects, trees);

    public static ProductWorkspace Of(Repository repository, ProductCode code)
    {
        var projects = ImmutableDictionary.CreateBuilder<string, CSharpCompilation>(StringComparer.Ordinal);
        var trees = ImmutableDictionary.CreateBuilder<string, SyntaxTree>(StringComparer.Ordinal);
        foreach (var file in code.Files.Where(f => !projects.ContainsKey(f.Project) && f.Compilation.SyntaxTrees.Contains(f.Tree))) projects[file.Project] = file.Compilation;
        foreach (var (project, compilation) in projects)
            foreach (var tree in compilation.SyntaxTrees)
                if (repository.Relative(tree.FilePath) is var path && ProductCode.ProjectOf(path) == project && !path.Contains("/obj/", StringComparison.Ordinal)) trees[path] = tree;
        foreach (var file in code.Files) trees[file.Path] = file.Tree;
        return new ProductWorkspace(repository, projects.ToImmutable(), trees.ToImmutable());
    }

    /// <summary>The compilation of a project; null when it was not built.</summary>
    public CSharpCompilation? ProjectOf(string name) => _projects.GetValueOrDefault(name);

    /// <summary>A file of the product as it is now; null when there is none, or its project was not built.</summary>
    public ProductFile? File(string path) => _trees.TryGetValue(path, out var tree) && ProductCode.ProjectOf(path) is { } project && _projects.TryGetValue(project, out var compilation)
        ? new ProductFile(path, project, tree, compilation) : null;

    /// <summary>The same code with other texts for some files; a file that is not there yet joins the project of its folder.</summary>
    public ProductWorkspace With(IEnumerable<(string Path, string Text)> files)
    {
        var (projects, trees) = (_projects.ToBuilder(), _trees.ToBuilder());
        foreach (var project in files.GroupBy(f => ProductCode.ProjectOf(f.Path)!))
        {
            if (!projects.TryGetValue(project.Key, out var compilation)) continue;
            var options = compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions;
            foreach (var (path, text) in project)
            {
                var tree = CSharpSyntaxTree.ParseText(Microsoft.CodeAnalysis.Text.SourceText.From(text, System.Text.Encoding.UTF8), options, Path.GetFullPath(_repository.Full(path)));
                compilation = trees.TryGetValue(path, out var old) && compilation.ContainsSyntaxTree(old) ? compilation.ReplaceSyntaxTree(old, tree) : compilation.AddSyntaxTrees(tree);
                trees[path] = tree;
            }
            projects[project.Key] = compilation;
        }
        return new ProductWorkspace(_repository, projects.ToImmutable(), trees.ToImmutable());
    }

    /// <summary>The compiler's errors in some files, by file.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<Diagnostic>> Errors(IReadOnlyList<string> paths)
    {
        var errors = new IReadOnlyList<Diagnostic>[paths.Count];
        Parallel.For(0, paths.Count, i => errors[i] = File(paths[i]) is not { } file ? []
            : [.. file.Compilation.GetSemanticModel(file.Tree).GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)]);
        return paths.Zip(errors).ToDictionary(p => p.First, p => p.Second, StringComparer.Ordinal);
    }
}
