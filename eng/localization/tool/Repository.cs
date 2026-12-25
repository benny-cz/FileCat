namespace FileCat.Localization.Tool;

/// <summary>What a component's texts are read by, which decides what its messages may hold.</summary>
internal enum ComponentKind { Managed, Native, Setup, System }

/// <summary>A source catalog's place: which component and area the folder and the file name say it holds.</summary>
internal sealed record CatalogFile(string Path, string Component, string Area);

/// <summary>The files of the repository that the tool reads. Paths are written from the root, with "/".</summary>
internal sealed class Repository(string root)
{
    public const string Solution = "FileCat.slnx";
    public const string Languages = "lang/languages.json";
    public const string KeyNames = "lang/keynames.json";
    public const string Glossary = "lang/glossary.json";
    public const string Parts = "eng/localization/parts.json";
    public const string Positions = "eng/localization/positions.json";
    public const string Ratchet = "eng/localization/ratchet.json";
    public const string Documents = "eng/localization/docs.json";
    public const string PluralRules = "eng/localization/cldr/plurals.json";
    public const string OtherCatalogs = "eng/localization/messages";
    public const string CatalogEnding = ".messages.json";

    /// <summary>The components of <c>CATALOG_FORMAT.md</c> §2.</summary>
    public static IReadOnlyDictionary<string, ComponentKind> Components { get; } = new Dictionary<string, ComponentKind>(StringComparer.Ordinal)
    {
        ["FileCat.Core"] = ComponentKind.Managed,
        ["FileCat.Application"] = ComponentKind.Managed,
        ["FileCat.Archives"] = ComponentKind.Managed,
        ["FileCat.Platform.Windows"] = ComponentKind.Managed,
        ["FileCat.Remote"] = ComponentKind.Managed,
        ["FileCat.Recovery"] = ComponentKind.Managed,
        ["FileCat.App"] = ComponentKind.Managed,
        ["FileCat.Terminal"] = ComponentKind.Managed,
        ["FileCat.PrivilegedHost"] = ComponentKind.Managed,
        ["FileCat.ShellHost"] = ComponentKind.Managed,
        ["FileCat.Native"] = ComponentKind.Native,
        ["FileCat.Setup"] = ComponentKind.Setup,
        ["FileCat.System"] = ComponentKind.System,
    };

    public string Root { get; } = Path.GetFullPath(root);

    /// <summary>The nearest folder that holds the solution file, from <paramref name="folder"/> upwards.</summary>
    public static string? FindRoot(string folder)
    {
        for (var at = new DirectoryInfo(folder); at is not null; at = at.Parent)
            if (File.Exists(Path.Combine(at.FullName, Solution))) return at.FullName;
        return null;
    }

    public string Full(string path) => Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));

    public bool Has(string path) => File.Exists(Full(path));

    /// <summary>Reads a file that has to be there. What is null has a finding.</summary>
    public (SourceText? Source, JsonValue? Root) ReadJson(string path, Findings findings)
    {
        if (!Has(path))
        {
            findings.Error(path, "V-02", "the file is missing");
            return (null, null);
        }
        var source = SourceText.Read(this, path, findings);
        return (source, source is null ? null : JsonValue.Parse(source, findings));
    }

    /// <summary>Writes a file in UTF-8, or removes it when the text is null.</summary>
    /// <param name="keepsMark">A byte-order mark that the file has already stays.</param>
    public void Write(string path, string? text, TextWriter output, bool keepsMark = true)
    {
        string full = Full(path);
        if (text is null) File.Delete(full);
        else
        {
            bool hasMark = keepsMark && File.Exists(full) && HasMark(full);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: hasMark));
        }
        output.WriteLine($"{(text is null ? "removed" : "written")}: {path}");
    }

    /// <summary>
    /// Puts new texts in the place of files that were read before; a file that was not there is given without one. When
    /// another program has changed one of the files since, that is a finding and none is replaced.
    /// </summary>
    public bool Replace(IReadOnlyCollection<(string Path, SourceText? Read, string Text)> files, string rule, Findings findings, TextWriter output)
    {
        var staged = new List<(string New, string Full)>();
        try
        {
            foreach (var (path, _, text) in files)
            {
                string full = Full(path), staging = $"{full}.{Guid.NewGuid():N}.new";
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                staged.Add((staging, full));
                File.WriteAllText(staging, text, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            var changed = files.Where(f => Has(f.Path) != (f.Read is not null) || f.Read is not null && SourceText.Read(this, f.Path, new Findings())?.Bytes.SequenceEqual(f.Read.Bytes) != true).ToList();
            foreach (var (path, _, _) in changed) findings.Error(path, rule, "another program has changed the file meanwhile, so nothing is written");
            if (changed.Count > 0) return false;
            foreach (var (staging, full) in staged) File.Move(staging, full, overwrite: true);
            foreach (var (path, _, _) in files) output.WriteLine($"written: {path}");
            return true;
        }
        finally
        {
            foreach (var (staging, _) in staged) File.Delete(staging);
        }
    }

    private static bool HasMark(string file)
    {
        using var stream = File.OpenRead(file);
        Span<byte> start = stackalloc byte[3];
        return stream.ReadAtLeast(start, 3, throwOnEndOfStream: false) == 3 && start.SequenceEqual("\uFEFF"u8);
    }

    /// <summary>The path from the root of a file or folder that a command line names.</summary>
    public string Relative(string path) => Path.GetRelativePath(Root, path).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>The names of the folders directly in a folder, in ordinal order; none when it does not exist.</summary>
    public IReadOnlyList<string> FoldersIn(string path) => Names(path, Directory.EnumerateDirectories);

    /// <summary>The files directly in a folder, in ordinal order.</summary>
    public IEnumerable<string> FilesIn(string path) => Names(path, Directory.EnumerateFiles).Select(n => $"{path}/{n}");

    /// <summary>
    /// Every source catalog: those of the projects under <c>src</c>, those of the components without a C# project, and those
    /// of <c>parts.json</c>'s extra components. They are ordered by component and file name.
    /// </summary>
    public IReadOnlyList<CatalogFile> Catalogs(IEnumerable<ExtraComponent> extra)
    {
        var folders = FoldersIn("src").Select(p => (Component: p, Folder: $"src/{p}/Messages"))
            .Concat(FoldersIn(OtherCatalogs).Select(c => (Component: c, Folder: $"{OtherCatalogs}/{c}")))
            .Concat(extra.Select(e => (e.Component, Folder: e.Messages)));
        return [.. folders.OrderBy(f => f.Component, StringComparer.Ordinal).SelectMany(f => CatalogsIn(f.Folder, f.Component))];
    }

    public IEnumerable<CatalogFile> CatalogsIn(string folder, string component) =>
        Names(folder, Directory.EnumerateFiles).Where(n => n.EndsWith(CatalogEnding, StringComparison.Ordinal))
            .Select(n => new CatalogFile($"{folder}/{n}", component, n[..^CatalogEnding.Length]));

    /// <summary>What the component is; null when no component of that name has its source catalogs in the file's folder.</summary>
    public static ComponentKind? KindOf(CatalogFile file, IEnumerable<ExtraComponent> extra)
    {
        if (extra.Any(e => e.Component == file.Component && file.Path.StartsWith(e.Messages + "/", StringComparison.Ordinal))) return ComponentKind.Managed;
        bool isProject = file.Path.StartsWith("src/", StringComparison.Ordinal);
        return Components.TryGetValue(file.Component, out var kind) && isProject == (kind == ComponentKind.Managed) ? kind : null;
    }

    private IReadOnlyList<string> Names(string path, Func<string, IEnumerable<string>> list)
    {
        string full = Full(path);
        return Directory.Exists(full) ? [.. list(full).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal)] : [];
    }
}
