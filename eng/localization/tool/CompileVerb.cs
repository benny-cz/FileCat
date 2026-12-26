using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>
/// <c>compile</c>: what a component's build embeds and compiles. It runs in every build that finds one of its inputs changed,
/// so it prints errors alone, in the form that MSBuild shows as its own.
/// </summary>
internal static partial class CompileVerb
{
    private const string Component = "--component";
    private const string Out = "--out";
    private const string Messages = "--messages";
    private const string Area = "--area";
    private const string CatalogClass = "--catalog-class";

    public static Verb Verb { get; } = new("compile",
        $"{Component} <name> {Out} <folder> [{Messages} <folder>] [{Area} <name>] [{CatalogClass} <name>] [{BuildFlavors.TestLanguages}] [{BuildFlavors.EnglishOnly}]",
        [Component, Out, Messages, Area, CatalogClass], [BuildFlavors.TestLanguages, BuildFlavors.EnglishOnly], Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        if (options.Plain.Count > 0) throw new UsageException($"compile takes no argument {options.Plain[0]}");
        string component = options.One(Component) ?? throw new UsageException($"compile needs {Component}");
        string folder = options.One(Out) ?? throw new UsageException($"compile needs {Out}");
        string catalogClass = options.One(CatalogClass) ?? IndexWriter.DefaultCatalogClass(component);
        if (!ClassName.IsMatch(catalogClass)) throw new UsageException($"{CatalogClass} is no class name: {catalogClass}");
        var flavor = BuildFlavors.Of(options);

        var findings = new Findings();
        var set = SourceSet.Read(repository, c => c == component, findings);
        string messages = set.MessagesFolder(component) ?? throw new UsageException($"{component} is no component with a C# project");
        if (options.One(Messages) is { } given && repository.Relative(given) != messages)
            throw new UsageException($"the source catalogs of {component} are in {messages}, not in {repository.Relative(given)}");
        string? area = options.One(Area);
        var catalogs = set.CatalogsOf(component).Where(c => area is null || c.Area == area).ToList();

        var rules = set.Rules(findings);
        foreach (var catalog in catalogs) rules.Check(catalog);
        if (component == ComponentCompiler.RegistryComponent) set.Languages?.CheckPluralForms();
        if (findings.Errors == 0) Generated.ReportOutdated(Generated.OutdatedAccessors(repository, catalogs, area is null ? [messages] : []), findings);
        IReadOnlyList<CompiledFile> files = [];
        if (findings.Errors == 0)
        {
            var languages = ComponentCompiler.Registered(set.Languages!.Languages, flavor).Where(l => l.Enabled);
            var texts = LanguageTexts.Read(repository, set, languages, c => c == component, findings);
            foreach (var found in texts.Check(c => c == component, errorsOnly: true)) findings.Add(found.Finding);
            if (findings.Errors == 0) files = ComponentCompiler.Compile(set, component, catalogs, flavor, catalogClass, findings, texts.Of);
        }
        if (findings.Errors > 0)
        {
            findings.WriteErrorsTo(output);
            return ToolMain.CheckFailed;
        }
        Directory.CreateDirectory(folder);
        foreach (var file in files) File.WriteAllBytes(Path.Combine(folder, file.Name), file.Bytes);
        return ToolMain.Success;
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9]*\z")]
    private static partial Regex ClassName { get; }
}
