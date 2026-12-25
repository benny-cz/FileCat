extern alias tool;

using FileCat.Core.Localization;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests.Support;

/// <summary>
/// A component's messages, compiled by the tool in the test process and handed to the runtime as an assembly would hand
/// them. A test can change the bytes of a catalog before the table opens it.
/// </summary>
internal sealed class FixtureCatalogs
{
    private readonly IReadOnlyList<CompiledFile> _files;

    /// <param name="translations">A language's texts, by the language's ID.</param>
    public FixtureCatalogs(FixtureRepository repository, string component = "FileCat.Core", BuildFlavor flavor = BuildFlavor.Test,
        Func<string, Translation>? translations = null)
    {
        var findings = new Findings();
        Set = SourceSet.Read(new Repository(repository.Root), _ => true, findings);
        var catalogs = Set.CatalogsOf(component).ToList();
        Index = new ComponentIndex(component, catalogs);
        _files = ComponentCompiler.Compile(Set, component, catalogs, flavor, IndexWriter.DefaultCatalogClass(component), findings,
            translations is null ? null : language => translations(language.Id));
        var problems = new StringWriter();
        findings.WriteErrorsTo(problems);
        Assert.Equal("", problems.ToString());

        Catalogs = _files.Where(f => f.Name.EndsWith(ComponentCompiler.CatalogEnding, StringComparison.Ordinal))
            .ToDictionary(f => Path.GetFileNameWithoutExtension(f.Name), f => f.Bytes);
        if (component == ComponentCompiler.RegistryComponent) Languages = LanguageRegistry.Parse(File(ComponentCompiler.RegistryName));
    }

    /// <summary>What the tool has read from the repository.</summary>
    public SourceSet Set { get; }

    public ComponentIndex Index { get; }

    /// <summary>The compiled catalogs by the ID of their language.</summary>
    public Dictionary<string, byte[]> Catalogs { get; }

    /// <summary>The languages of the fixture's list, as <c>FileCat.Core</c> reads them.</summary>
    public IReadOnlyList<UiLanguage> Languages { get; } = [];

    public byte[] File(string name) => _files.Single(f => f.Name == name).Bytes;

    public UiLanguage Language(string id) => Languages.Single(l => l.Id == id);

    /// <summary>The position of a message of the area <c>Sample</c>.</summary>
    public int Message(string name) => Index.Messages.Index().Single(m => m.Item.Catalog.Area == "Sample" && m.Item.Name == name).Index;

    /// <summary>A new table, which has opened nothing.</summary>
    public MessageTable Table(IReadOnlyDictionary<string, byte[]>? catalogs = null) =>
        MessageTable.ForTest(Index.Component, catalogs ?? Catalogs, Index.ShapeHash, Index.Layouts, Index.Descriptors);

    public bool TryOpen(string language, byte[] bytes, out CatalogReader? catalog, out string? problem) =>
        CatalogReader.TryOpen(bytes, Index.ShapeHash, Index.Layouts, Language(language).Categories.Length, out catalog, out problem);

    /// <summary>A copy of the bytes with some of them changed.</summary>
    public static byte[] With(byte[] bytes, int at, params byte[] changed)
    {
        byte[] copy = [.. bytes];
        changed.CopyTo(copy, at);
        return copy;
    }
}
