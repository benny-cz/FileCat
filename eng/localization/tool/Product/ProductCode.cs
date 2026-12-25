using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace FileCat.Localization.Tool;

/// <summary>A C# file of the product, in the compilation of the project that its folder belongs to.</summary>
internal sealed record ProductFile(string Path, string Project, SyntaxTree Tree, CSharpCompilation Compilation);

/// <summary>
/// The product's C# code as the compiler saw it in the last Release build: each project's compilation, made from the
/// arguments that the target <c>FileCatWriteCompilerArguments</c> wrote.
/// </summary>
internal sealed partial class ProductCode
{
    public const string Source = "src/";
    public const string OtherPeoplesSource = "src/ThirdParty/";
    public const string Configuration = "Release";

    private const string Rule = "L10N-BUILD";
    private const string ConfigurationLine = "# Configuration=";

    /// <summary>The C# files that people write, in ordinal order of their paths. Each stands here once.</summary>
    public IReadOnlyList<ProductFile> Files { get; private init; } = [];

    /// <summary>The name of the project that a file of the product belongs to; null for a file outside the product.</summary>
    public static string? ProjectOf(string path) =>
        path.StartsWith(Source, StringComparison.Ordinal) && !path.StartsWith(OtherPeoplesSource, StringComparison.Ordinal)
            && path.IndexOf('/', Source.Length) is > 0 and var end ? path[Source.Length..end] : null;

    /// <summary>A file that a tool or the compiler writes.</summary>
    public static bool IsGenerated(string path) =>
        path.EndsWith(".g.cs", StringComparison.Ordinal) || path.Contains("/obj/", StringComparison.Ordinal) || path.Contains("/bin/", StringComparison.Ordinal);

    /// <summary>The files of the product with one of the endings, without generated ones.</summary>
    public static IEnumerable<string> FilesOnDisk(Repository repository, params string[] endings) =>
        repository.FoldersIn("src").Select(f => Source + f).Where(f => f + "/" != OtherPeoplesSource)
            .SelectMany(f => Below(repository.Full(f))).Where(p => endings.Contains(System.IO.Path.GetExtension(p), StringComparer.Ordinal))
            .Select(repository.Relative).Where(p => !IsGenerated(p)).Order(StringComparer.Ordinal);

    /// <summary>The files of a folder of the repository and of those below it, without what a build writes.</summary>
    public static IEnumerable<string> FilesBelow(Repository repository, string folder) =>
        Directory.Exists(repository.Full(folder)) ? Below(repository.Full(folder)).Select(repository.Relative) : [];

    /// <summary>
    /// Reads every project directly under <c>src</c>. A project without compiler arguments, with those of another
    /// configuration, or with a source file that is newer than they are has a finding.
    /// </summary>
    /// <param name="isBeingEdited">
    /// The sources may have changed since the last build, as they do while they are converted: a file may be newer than the
    /// arguments, gone, or not among them yet.
    /// </param>
    public static ProductCode Read(Repository repository, Findings findings, bool isBeingEdited = false)
    {
        var projects = new List<(string Name, string Project, string Arguments)>();
        foreach (string name in repository.FoldersIn("src"))
            foreach (string project in repository.FilesIn(Source + name).Where(f => f.EndsWith(".csproj", StringComparison.Ordinal)))
                if (Arguments(repository, name, project, findings, isBeingEdited) is { } arguments) projects.Add((name, project, arguments));
        if (findings.Errors > 0) return new ProductCode();

        var references = new ConcurrentDictionary<(string Path, MetadataReferenceProperties Properties), MetadataReference>();
        var compilations = new CSharpCompilation?[projects.Count];
        Parallel.For(0, projects.Count, i => compilations[i] = Compilation(repository, projects[i].Name, projects[i].Project, projects[i].Arguments, references, findings, isBeingEdited));
        if (isBeingEdited) AddNewFiles(repository, [.. projects.Select(p => p.Name)], compilations);

        // A file that several projects compile is read in its own project; the archive writer links files of FileCat.Archives.
        var files = new SortedDictionary<string, ProductFile>(StringComparer.Ordinal);
        foreach (bool own in (ReadOnlySpan<bool>)[true, false])
            for (int i = 0; i < projects.Count; i++)
                foreach (var tree in compilations[i]?.SyntaxTrees ?? [])
                {
                    string path = repository.Relative(tree.FilePath);
                    if (ProjectOf(path) is { } project && project == projects[i].Name == own && !IsGenerated(path))
                        files.TryAdd(path, new ProductFile(path, project, tree, compilations[i]!));
                }
        foreach (string path in FilesOnDisk(repository, ".cs"))
            if (!files.ContainsKey(path)) findings.Error(path, Rule, "no project compiled this file; build the solution in the configuration Release first");
        return new ProductCode { Files = [.. files.Values] };
    }

    /// <summary>The path of the file with a project's compiler arguments; null, with a finding, when it cannot be used.</summary>
    private static string? Arguments(Repository repository, string name, string project, Findings findings, bool isBeingEdited)
    {
        string output = $"{Source}{name}/obj/{Configuration}";
        string? path = repository.FoldersIn(output).Select(f => (Folder: f, Version: VersionOf(f))).Where(f => repository.Has(PathIn(f.Folder)))
            .OrderBy(f => f.Version).Select(f => PathIn(f.Folder)).LastOrDefault();
        if (path is null)
        {
            findings.Error(project, Rule, $"there are no compiler arguments at {PathIn("net10.0")}; build the solution in the configuration {Configuration} first");
            return null;
        }
        string full = repository.Full(path);
        using (var reader = new StreamReader(full))
            if (reader.ReadLine() is var first && first != ConfigurationLine + Configuration)
            {
                findings.Error(path, Rule, $"the first line is {Findings.Quote(first ?? "")}, not {Findings.Quote(ConfigurationLine + Configuration)}; build the solution in that configuration");
                return null;
            }
        if (isBeingEdited) return path;
        var written = File.GetLastWriteTimeUtc(full);
        var newer = Below(repository.Full(Source + name)).Where(f => f.EndsWith(".cs", StringComparison.Ordinal) && !IsGenerated(repository.Relative(f)))
            .FirstOrDefault(f => File.GetLastWriteTimeUtc(f) > written);
        if (newer is null) return path;
        findings.Error(repository.Relative(newer), Rule, $"the file is newer than the compiler arguments of its project; build the solution in the configuration {Configuration} first");
        return null;

        string PathIn(string framework) => $"{output}/{framework}/l10n/csc.rsp";
    }

    private static CSharpCompilation? Compilation(Repository repository, string name, string project, string path,
        ConcurrentDictionary<(string, MetadataReferenceProperties), MetadataReference> references, Findings findings, bool isBeingEdited)
    {
        string folder = repository.Full(Source + name);
        var arguments = CSharpCommandLineParser.Default.Parse(["@" + repository.Full(path)], folder, sdkDirectory: null);
        // A generated file is among the sources when the build made it, and in this folder when a generator did.
        var sources = arguments.SourceFiles.Select(f => f.Path)
            .Concat(arguments.GeneratedFilesOutputDirectory is { } generated && Directory.Exists(generated)
                ? Directory.EnumerateFiles(generated, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal) : []).ToArray();
        if (isBeingEdited) sources = [.. sources.Where(File.Exists)];
        string? missing = sources.Concat(arguments.MetadataReferences.Select(r => r.Reference)).FirstOrDefault(f => !File.Exists(f));
        if (missing is not null)
        {
            lock (findings) findings.Error(project, Rule, $"the compiler read a file that is gone: {repository.Relative(missing)}; build the solution in the configuration {Configuration} first");
            return null;
        }
        var trees = new SyntaxTree[sources.Length];
        // Names in documentation comments change with what they name.
        var parsing = isBeingEdited ? arguments.ParseOptions.WithDocumentationMode(DocumentationMode.Parse) : arguments.ParseOptions;
        Parallel.For(0, sources.Length, i => trees[i] = Parse(sources[i], parsing));
        // What may be null matters only to code that is written now, and finding it out is most of the work.
        var options = isBeingEdited ? arguments.CompilationOptions : arguments.CompilationOptions.WithNullableContextOptions(NullableContextOptions.Disable);
        return CSharpCompilation.Create(arguments.CompilationName ?? name, trees,
            arguments.MetadataReferences.Select(r => references.GetOrAdd((r.Reference, r.Properties), k => MetadataReference.CreateFromFile(k.Item1, k.Item2))), options);
    }

    private static SyntaxTree Parse(string path, CSharpParseOptions? options)
    {
        using var stream = File.OpenRead(path);
        return CSharpSyntaxTree.ParseText(Microsoft.CodeAnalysis.Text.SourceText.From(stream, Encoding.UTF8), options, path);
    }

    /// <summary>Adds the files that no project compiled in the last build to the project whose folder they lie in.</summary>
    private static void AddNewFiles(Repository repository, IReadOnlyList<string> projects, CSharpCompilation?[] compilations)
    {
        var known = compilations.SelectMany(c => c?.SyntaxTrees ?? []).Select(t => repository.Relative(t.FilePath)).ToHashSet(StringComparer.Ordinal);
        for (int i = 0; i < compilations.Length; i++)
            if (compilations[i] is { } compilation)
            {
                var options = compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions;
                SyntaxTree[] added = [.. FilesBelow(repository, Source + projects[i]).Where(f => f.EndsWith(".cs", StringComparison.Ordinal) && known.Add(f))
                    .Select(f => Parse(System.IO.Path.GetFullPath(repository.Full(f)), options))];
                compilations[i] = compilation.AddSyntaxTrees(added);
            }
    }

    /// <summary>The files of a folder and those below it, without what a build writes.</summary>
    private static IEnumerable<string> Below(string folder)
    {
        foreach (string file in Directory.EnumerateFiles(folder)) yield return file;
        foreach (string inner in Directory.EnumerateDirectories(folder))
            if (System.IO.Path.GetFileName(inner) is not ("obj" or "bin"))
                foreach (string file in Below(inner)) yield return file;
    }

    private static Version VersionOf(string framework) =>
        Framework().Match(framework) is { Success: true } match ? Version.Parse(match.Groups[1].ValueSpan) : new Version(0, 0);

    [GeneratedRegex(@"^net(\d+\.\d+)")]
    private static partial Regex Framework();
}
