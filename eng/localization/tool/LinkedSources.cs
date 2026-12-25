using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace FileCat.Localization.Tool;

/// <summary>
/// The sources that a project compiles from another project's folder. When its assembly holds the messages of one area alone
/// (<c>FileCatMessagesArea</c>), as that of <c>FileCat.Archives.Writing</c> does, such a source can use the accessors of that
/// area only. The finding names the file and the area; the compiler would just not know a type, and only in the other project.
/// </summary>
internal static partial class LinkedSources
{
    public static void Check(Repository repository, IReadOnlyList<SourceCatalog> catalogs, Findings findings)
    {
        foreach (string project in repository.FoldersIn("src"))
            foreach (string file in repository.FilesIn($"src/{project}").Where(f => f.EndsWith(".csproj", StringComparison.Ordinal)))
                Check(repository, project, file, catalogs, findings);
    }

    private static void Check(Repository repository, string project, string file, IReadOnlyList<SourceCatalog> catalogs, Findings findings)
    {
        XDocument document;
        try
        {
            document = XDocument.Load(repository.Full(file));
        }
        catch (XmlException ex)
        {
            findings.Error(file, Generated.Rule, "the project file cannot be read: " + ex.Message);
            return;
        }
        string? Property(string name) => document.Descendants(name).LastOrDefault()?.Value.Trim() is { Length: > 0 } value ? value : null;
        if (Property("FileCatMessagesArea") is not { } area) return;
        string component = Property("FileCatComponent") ?? project;
        var others = catalogs.Where(c => c.Component == component && c.Area != area).Select(c => c.Area).ToHashSet(StringComparer.Ordinal);
        foreach (string source in Linked(repository, project, document).Distinct(StringComparer.Ordinal))
        {
            string text = File.ReadAllText(repository.Full(source));
            foreach (var use in AccessorClass.Matches(text).Where(u => others.Contains(u.Groups[1].Value)))
            {
                int line = text.AsSpan(0, use.Index).Count('\n') + 1, column = use.Index - text.LastIndexOf('\n', use.Index);
                findings.Add(new Finding(source, line, column, FindingLevel.Error, Generated.Rule,
                    $"{project} compiles this file too and has the messages of the area {area} alone, so the file cannot use one of the area {use.Groups[1].Value}"));
            }
        }
    }

    /// <summary>The C# files of other folders that the project's items name.</summary>
    private static IEnumerable<string> Linked(Repository repository, string project, XDocument document)
    {
        foreach (var item in document.Descendants("Compile"))
        {
            var included = Paths(project, item.Attribute("Include")?.Value);
            var files = new FileSet(included, Paths(project, item.Attribute("Exclude")?.Value));
            foreach (string pattern in included)
            {
                string folder = repository.Full(pattern[..pattern.LastIndexOf('/', Wildcard(pattern))]);
                if (!Directory.Exists(folder)) continue;
                foreach (string path in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories).Select(repository.Relative).Order(StringComparer.Ordinal))
                    if (files.Contains(path)) yield return path;
            }
        }
    }

    /// <summary>The place of the first wildcard, or the last character of a path without one.</summary>
    private static int Wildcard(string pattern) => pattern.AsSpan().IndexOfAny('*', '?') is >= 0 and var at ? at : pattern.Length - 1;

    /// <summary>The paths of a list in a project file, from the repository's root. Those inside the project are no links.</summary>
    private static List<string> Paths(string project, string? list)
    {
        var paths = new List<string>();
        foreach (string path in (list ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (path.Contains('$')) continue; // a property's value is not known here
            var parts = new List<string> { "src", project };
            foreach (string part in path.Replace('\\', '/').Split('/'))
            {
                if (part == ".." && parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                else if (part is not ("." or "" or "..")) parts.Add(part);
            }
            string full = string.Join('/', parts);
            if (parts.Count > 1 && !full.StartsWith($"src/{project}/", StringComparison.Ordinal)) paths.Add(full);
        }
        return paths;
    }

    /// <summary>The name of an accessor class: an area's name and <c>Msg</c>.</summary>
    [GeneratedRegex(@"\b([A-Z][A-Za-z0-9]*)Msg\b", RegexOptions.CultureInvariant)]
    private static partial Regex AccessorClass { get; }
}
