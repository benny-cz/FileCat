using System.Runtime.CompilerServices;
using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>
/// <c>rename</c>: gives a message or an area another name, in its catalog and wherever something names it: the translation files
/// and their ledgers, the accessors, the product's code, the tests, <c>parts.json</c> and the accepted conversions
/// (<c>CONVERSION_RULES.md</c> §8.1).
/// </summary>
internal static class RenameVerb
{
    private const string FromOption = "--from", ToOption = "--to";

    // The folders whose C# code can name an accessor or an ID besides the product's.
    private static readonly string[] s_otherCode = ["tests", "tools", "eng"];

    public static Verb Verb { get; } = new("rename", $"{FromOption} <ID> {ToOption} <ID>    (of a message, or of an area)", [FromOption, ToOption], [], Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        if (options.One(FromOption) is not { } from || options.One(ToOption) is not { } to || options.Plain.Count > 0) throw new UsageException($"rename needs {FromOption} and {ToOption}");
        SdkCompiler.Load(repository);
        return Rename(repository, Renaming.Of(from, to), output);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Rename(Repository repository, Renaming renaming, TextWriter output)
    {
        if (CatalogBook.IsClosed(renaming.Component, renaming.Area) || CatalogBook.IsClosed(renaming.Component, renaming.NewArea))
            throw new UsageException("the formatting engine and this tool know the messages of the areas Units and Lists by their names; they are renamed by hand");
        var findings = new Findings();
        var sources = SourceSet.Read(repository, _ => true, findings);
        var code = ProductCode.Read(repository, findings, isBeingEdited: true);
        var translations = new RenamedTranslations(repository, sources, renaming, findings);
        if (findings.Errors > 0) return ToolMain.Report(findings, output);

        // The product's files, in the order in which they are written; a null text is a file that goes.
        var files = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (path, text) in renaming.Catalogs(sources, CatalogBook.Read(repository, sources), findings))
        {
            files[path] = text;
            if (sources.MessagesFolder(renaming.Component) is null || !path.StartsWith(sources.MessagesFolder(renaming.Component)! + "/", StringComparison.Ordinal)) continue;
            string accessor = path[..^Repository.CatalogEnding.Length] + Generated.AccessorEnding;
            if (text is null) files[accessor] = null;
            else if (Read(path, text) is { } catalog) files[accessor] = AccessorWriter.Write(catalog);
        }
        foreach (var file in code.Files)
            if (renaming.Edits(file) is { Count: > 0 } edits) files[file.Path] = CodeEdits.Apply(file.Tree.GetText().ToString(), edits).Text;
        foreach (string path in ProductCode.FilesOnDisk(repository, AxamlScanner.Ending).Where(p => ProductCode.ProjectOf(p) == renaming.Component)) Change(path, renaming.InCode);
        bool isOnly = sources.Catalogs.Count(c => c.Area == renaming.Area && (renaming.Message is null || c.Messages.Any(m => m.Name == renaming.Message))) == 1;
        foreach (string path in s_otherCode.SelectMany(f => ProductCode.FilesBelow(repository, f)).Where(p => p.EndsWith(".cs", StringComparison.Ordinal) && !ProductCode.IsGenerated(p)))
            Change(path, text =>
            {
                string changed = renaming.InText(text);
                if (renaming.InCode(changed) is var both && both == changed) return changed;
                // Two components have an accessor of this name, and only the compiler could tell them apart.
                if (!isOnly) findings.Warning(path, 1, "L10N-RENAME", $"the file may use the accessor that is renamed or that of another component; look at {renaming.Area}Msg there");
                return isOnly ? both : changed;
            });
        if (renaming.Message is null) files[Repository.Parts] = JsonText.File(renaming.In(sources.Parts).ToJson());
        foreach (var (path, text) in AcceptedFile.Changed(repository, renaming.In, findings)) files[path] = text;
        if (findings.Errors > 0) return ToolMain.Report(findings, output);

        foreach (var (path, text) in files) repository.Write(path, text, output);
        foreach (var (path, text) in translations.Changed(SourceSet.Read(repository, _ => true, findings), findings)) repository.Write(path, text, output);
        return ToolMain.Report(findings, output);

        SourceCatalog? Read(string path, string text) => SourceText.Of(path, Encoding.UTF8.GetBytes(text), findings) is { } source
            ? SourceCatalogReader.Read(source, new CatalogFile(path, renaming.Component, Path.GetFileName(path)[..^Repository.CatalogEnding.Length]), Repository.Components[renaming.Component], findings) : null;

        void Change(string path, Func<string, string> change)
        {
            string text = File.ReadAllText(repository.Full(path));
            if (change(text) is var changed && changed != text) files[path] = changed;
        }
    }
}
