using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>Which languages a build has (<c>CATALOG_FORMAT.md</c> §7.4).</summary>
internal enum BuildFlavor
{
    /// <summary>Everything that people can choose. A language that is switched off is registered without texts.</summary>
    Release,

    /// <summary>Every language of the list, also those that are switched off and the test languages.</summary>
    Test,

    /// <summary>English alone.</summary>
    English,
}

/// <summary>The two options with which a build says what it is. English alone wins over the test languages.</summary>
internal static class BuildFlavors
{
    public const string TestLanguages = "--test-languages", EnglishOnly = "--english-only";

    public static BuildFlavor Of(Options options) => options.Has(EnglishOnly) ? BuildFlavor.English : options.Has(TestLanguages) ? BuildFlavor.Test : BuildFlavor.Release;
}

/// <summary>A file that a build embeds or compiles.</summary>
internal sealed record CompiledFile(string Name, byte[] Bytes);

/// <summary>
/// Compiles one component's messages in memory: its index, a catalog per language and, for <c>FileCat.Core</c>, the language
/// registry. The source files have passed the rules before.
/// </summary>
internal static class ComponentCompiler
{
    public const string CatalogEnding = ".fcat";
    public const string RegistryName = RegistryFormat.ResourceName + ".bin";
    public const string RegistryComponent = "FileCat.Core";

    private const string Rule = "V-19";

    /// <param name="catalogs">The component's areas, all of them or the ones that the assembly compiles.</param>
    /// <param name="findings">Takes what is wrong with a compiled file (rule V-19).</param>
    /// <param name="translations">A language's texts; without it no language but English has any.</param>
    public static IReadOnlyList<CompiledFile> Compile(SourceSet set, string component, IReadOnlyList<SourceCatalog> catalogs, BuildFlavor flavor,
        string catalogClass, Findings findings, Func<Language, Translation>? translations = null)
    {
        var index = new ComponentIndex(component, catalogs);
        var languages = Registered(set.Languages!.Languages, flavor);
        var files = new List<CompiledFile> { new(IndexWriter.FileName, Encoding.UTF8.GetBytes(IndexWriter.Write(index, catalogClass))) };
        foreach (var language in languages.Where(l => l.Enabled))
        {
            var texts = translations?.Invoke(language);
            byte[] catalog = CatalogWriter.Write(index, language, texts ?? NoTranslation);
            Check(index, language, catalog, new Samples(set, language, texts), findings);
            files.Add(new CompiledFile(language.Id + CatalogEnding, catalog));
        }
        if (component == RegistryComponent)
        {
            byte[] registry = RegistryWriter.Write([.. languages.Select(l => RegistryWriter.Entry(l, set.Plurals!, set.KeyNames!))]);
            if (RegistryFormat.Read(registry, out string? problem) is null)
                findings.Error(Repository.Languages, Rule, $"the compiled language registry cannot be read back: {problem}");
            files.Add(new CompiledFile(RegistryName, registry));
        }
        // The build embeds it like a catalog, and nothing asks for a language of this name.
        if (flavor == BuildFlavor.English) files.Add(new CompiledFile(PayloadAssembly.EnglishOnlyMarker + CatalogEnding, []));
        return files;
    }

    /// <summary>The languages that a build registers. Those that are enabled have catalogs.</summary>
    public static IReadOnlyList<Language> Registered(IEnumerable<Language> all, BuildFlavor flavor) =>
    [
        .. all.Where(l => l.State == LanguageState.Source || (flavor != BuildFlavor.English && (l.State != LanguageState.Test || flavor == BuildFlavor.Test)))
            .Select(l => l with { Enabled = l.Enabled || l.State == LanguageState.Source || flavor == BuildFlavor.Test }),
    ];

    /// <summary>
    /// Rule V-19: the product can read a compiled catalog, every placeholder in its texts has a value, and a text with the
    /// longest values stays within the limit.
    /// </summary>
    public static void Check(ComponentIndex index, Language language, byte[] catalog, Samples samples, Findings findings)
    {
        if (!CatalogReader.TryOpen(catalog, index.ShapeHash, index.Layouts, language.Plural.Count, out var reader, out string? problem))
        {
            findings.Error(Repository.Languages, Rule, $"the compiled catalog {index.Component}/{language.Id} cannot be read back: {problem}");
            return;
        }
        foreach (var (position, message) in index.Messages.Index())
            for (int slot = reader.FirstSlot(position); slot < reader.FirstSlot(position + 1); slot++)
            {
                long length = 0;
                foreach (var part in CompiledText.Parse(reader.Text(slot)))
                {
                    if (part.Kind != CompiledPartKind.Placeholder) length += Encoding.UTF8.GetByteCount(part.Text);
                    else if (part.Position < message.Args.Count) length += Encoding.UTF8.GetByteCount(samples.Longest(message, message.Args[part.Position]) ?? "");
                    else Error(message, slot, $"names the placeholder {part.Position + 1} of {message.Args.Count}");
                }
                if (length > CatalogFormat.LargestText) Error(message, slot, $"has up to {length} bytes with its values; the most is {CatalogFormat.LargestText}");
            }

        void Error(SourceMessage message, int slot, string what) =>
            findings.Error(message.Catalog.Source, message.Offset, Rule, $"{message.Id}: the compiled text {slot} of the language {language.Id} {what}");
    }

    private static (MessageText Text, SlotState State)? NoTranslation(SourceMessage message, string? member, string? category, int? step) => null;
}
