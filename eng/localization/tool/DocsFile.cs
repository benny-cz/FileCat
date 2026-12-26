using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>A table of a document that shows texts of the catalogs. One of the three groups of members says which.</summary>
/// <param name="Marker">The name that the document's comments around the table have.</param>
/// <param name="RefPrefix">The tool writes the table: the messages whose <c>ref</c> starts like this.</param>
/// <param name="Area">The tool writes the table: the messages of one area of <paramref name="Component"/>.</param>
/// <param name="IdColumn">The document owns the table, and this column has the <c>ref</c> of each row.</param>
/// <param name="TextColumns">The columns of such a table that the tool writes.</param>
/// <param name="ShowsOne">Such a table shows the text for one where a message has several.</param>
internal sealed partial record DocumentTable(string File, string Marker, string? RefPrefix, string? Component, string? Area, string? IdColumn, IReadOnlyList<string> TextColumns, bool ShowsOne)
{
    private const int Version = 1;

    /// <summary>The entries of <c>eng/localization/docs.json</c> (<c>CONVERSION_RULES.md</c> §8.6).</summary>
    public static IReadOnlyList<DocumentTable> Read(Repository repository, Findings findings)
    {
        if (repository.ReadJson(Repository.Documents, findings) is not ({ } source, { } root)) return [];
        var file = new Fields(root, "the list of the documents", source, findings);
        file.Integer("version", Version, Version, required: true);
        var tables = new List<DocumentTable>();
        foreach (var item in file.List("tables", required: true)?.Items ?? [])
        {
            var fields = new Fields(item, "a table", source, findings);
            string path = fields.Text("file", required: true) ?? "", marker = fields.Text("marker", required: true) ?? "";
            string? prefix = null, component = null, area = null, id = null;
            string[] columns = [];
            bool showsOne = false;
            if (item["refPrefix"] is not null) prefix = fields.Text("refPrefix");
            else if (item["component"] is not null) (component, area) = (fields.Text("component"), fields.Text("area", required: true));
            else
            {
                (id, columns) = (fields.Text("idColumn", required: true), [.. (fields.Texts("textColumns", required: true) ?? []).Select(c => c.Text)]);
                showsOne = fields.Choice("form", CatalogSchema.EnglishCategories) == CatalogSchema.EnglishCategories[0];
                if (columns.Length == 0 && item["textColumns"] is { } none) findings.Error(source, none.Offset, "V-02", "a table that the document owns has at least one text column");
            }
            fields.Done();
            if (marker.Length > 0 && !Name.IsMatch(marker)) findings.Error(source, item["marker"]!.Offset, "V-02", $"{Findings.Quote(marker)} is no name of a marker: lower-case letters, digits and hyphens");
            if (path.Length > 0 && !repository.Has(path)) findings.Error(source, item["file"]!.Offset, "V-02", $"there is no document {path}");
            if (tables.Any(t => t.File == path && t.Marker == marker)) findings.Error(source, item.Offset, "V-02", $"the document has two entries for the marker {marker}");
            tables.Add(new DocumentTable(path, marker, prefix, component, area, id, columns, showsOne));
        }
        file.Done();
        return tables;
    }

    [GeneratedRegex(@"^[a-z0-9]+(-[a-z0-9]+)*\z")]
    private static partial Regex Name { get; }
}
