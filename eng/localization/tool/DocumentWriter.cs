using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>
/// Writes the tables of one document again from the catalogs (<c>CONVERSION_RULES.md</c> §8.6). It touches nothing outside
/// the comments that surround them, and of a table that the document owns only the cells with texts.
/// </summary>
internal sealed partial class DocumentWriter(SourceSet set, string path, IReadOnlyList<DocumentTable> tables, Findings findings)
{
    public const string Rule = "L10N-DOCS";

    private readonly ILookup<string, SourceMessage> _byReference = set.Catalogs.SelectMany(c => c.Messages).Where(m => m.Reference is not null).ToLookup(m => m.Reference!, StringComparer.Ordinal);

    /// <summary>The references that the document's tables show.</summary>
    private readonly HashSet<string> _shown = new(StringComparer.Ordinal);

    /// <summary>What the IDs of the document start with, up to their first hyphen.</summary>
    private readonly HashSet<string> _prefixes = new(StringComparer.Ordinal);

    /// <summary>The document as it should be, and the first line that is not so, from 1; null when it is as it should be.</summary>
    public (string Text, int Line)? Write(string text)
    {
        string ending = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var old = text.ReplaceLineEndings("\n").Split('\n');
        var lines = new List<string>();
        int copied = 0;
        foreach (var (table, begin, end) in Places(old))
        {
            lines.AddRange(old[copied..(begin + 1)]);
            lines.AddRange(table.IdColumn is null ? Generated(table) : Owned(table, old, begin + 1, end));
            copied = end;
        }
        lines.AddRange(old[copied..]);
        foreach (var message in set.Catalogs.SelectMany(c => c.Messages))
            if (message.Reference is { } reference && !_shown.Contains(reference) && PrefixOf(reference) is { } prefix && _prefixes.Contains(prefix))
                findings.Error(message.Catalog.Source, message.Offset, Rule, $"{message.Id}: no table of {path} has a cell for {reference}");
        int first = lines.Zip(old).TakeWhile(l => l.First == l.Second).Count();
        return first == lines.Count && first == old.Length ? null : (string.Join(ending, lines), first + 1);
    }

    /// <summary>The tables with the lines of their two comments, in the document's order.</summary>
    private List<(DocumentTable Table, int Begin, int End)> Places(string[] lines)
    {
        var places = new List<(DocumentTable Table, int Begin, int End)>();
        (string Marker, int Line)? open = null;
        foreach (var (i, line) in lines.Index())
            if (BeginComment.Match(line) is { Success: true } begin)
            {
                if (open is not null) Error(open.Value.Line, $"the marker {open.Value.Marker} has no end");
                open = (begin.Groups[1].Value, i);
            }
            else if (EndComment.IsMatch(line))
            {
                if (open is not { } started) Error(i, "the end of a marker without its beginning");
                else if (tables.FirstOrDefault(t => t.Marker == started.Marker) is not { } table) Error(started.Line, $"{Repository.Documents} does not know the marker {started.Marker}");
                else if (places.Any(p => p.Table == table)) Error(started.Line, $"the marker {started.Marker} stands twice in the document");
                else places.Add((table, started.Line, i));
                open = null;
            }
        if (open is not null) Error(open.Value.Line, $"the marker {open.Value.Marker} has no end");
        foreach (var table in tables)
            if (places.All(p => p.Table != table) && !lines.Any(l => BeginComment.Match(l).Groups[1].Value == table.Marker)) Error(0, $"the document has no marker {table.Marker}, which {Repository.Documents} names");
        return places;
    }

    /// <summary>A table that the tool makes: a row for each text, by the reference or the name of its message.</summary>
    private IEnumerable<string> Generated(DocumentTable table)
    {
        var messages = set.Catalogs.Where(c => table.Component is null || c.Component == table.Component && c.Area == table.Area).SelectMany(c => c.Messages)
            .Where(m => table.RefPrefix is null || m.Reference?.StartsWith(table.RefPrefix, StringComparison.Ordinal) == true).ToList();
        if (messages.Count == 0) findings.Error(path, Rule, $"no message belongs to the table {table.Marker}");
        foreach (var message in messages)
            if (message.Reference is { } reference) _shown.Add(reference);
        return
        [
            "", "| ID | Text | Notes |", "|---|---|---|",
            .. messages.SelectMany(m => m.Variants, (m, v) => (Id: (m.Reference ?? m.Name) + v.Key, Text: v.Text.Raw, m.Note)).OrderBy(r => r.Id, StringComparer.Ordinal)
                .Select(r => $"| {Cell(r.Id)} | {Cell(r.Text)} | {Cell(r.Note ?? "")} |"),
            "",
        ];
    }

    /// <summary>The document's own table with the text cells of the catalogs.</summary>
    private string[] Owned(DocumentTable table, string[] document, int from, int to)
    {
        var lines = document[from..to];
        int header = Array.FindIndex(lines, l => l.TrimStart().StartsWith('|'));
        if (header < 0 || header + 1 == lines.Length || !Delimiters.IsMatch(lines[header + 1]))
        {
            Error(from - 1, $"there is no table inside the marker {table.Marker}");
            return lines;
        }
        var titles = CellsOf(lines[header]).Select(c => lines[header][c].Trim()).ToList();
        int id = titles.IndexOf(table.IdColumn!);
        var columns = table.TextColumns.Select(c => (Title: c, Index: titles.IndexOf(c))).OrderByDescending(c => c.Index).ToList();
        foreach (string missing in columns.Where(c => c.Index < 0).Select(c => c.Title).Concat(id < 0 ? [table.IdColumn!] : []))
            Error(from + header, $"the table {table.Marker} has no column {Findings.Quote(missing)}");
        if (id < 0 || columns.Any(c => c.Index < 0)) return lines;

        for (int row = header + 2; row < lines.Length && lines[row].TrimStart().StartsWith('|'); row++)
        {
            var cells = CellsOf(lines[row]);
            if (cells.Count != titles.Count)
            {
                Error(from + row, $"the row has {cells.Count} cells and the table {titles.Count} columns");
                continue;
            }
            // Words after an ID belong to the document: “CAB-RV-04 (`{n}` is 1)”.
            string name = lines[row][cells[id]].Trim().Split(' ')[0].Trim('`');
            if (PrefixOf(name) is { } prefix) _prefixes.Add(prefix);
            var texts = columns.Select(c => (c.Title, c.Index, Text: TextOf(name, table.TextColumns.Count > 1 ? c.Title : null, table.ShowsOne))).ToList();
            if (texts.All(t => t.Text is null)) Error(from + row, $"no message has the reference {name}");
            foreach (var (title, index, shown) in texts) // from the last column to the first, so that the places stay right
                if (shown is not null) lines[row] = $"{lines[row][..cells[index].Start]} {Cell(shown)} {lines[row][cells[index].End..]}";
                else if (texts.Any(t => t.Text is not null)) findings.Add(new Finding(path, from + row + 1, 1, FindingLevel.Note, Rule, $"no message has the reference {name}/{title}, so the cell stays as it is"));
        }
        return lines;
    }

    /// <summary>The English text that a reference stands for: those of its messages, with a space between two of them.</summary>
    private string? TextOf(string id, string? column, bool showsOne)
    {
        string reference = column is null ? id : $"{id}/{column}";
        // The table with the texts for one says nothing of the column that a text has in its own table; only one of them counts.
        if (showsOne && !_byReference.Contains(reference))
            reference = _byReference.Where(r => r.Key.StartsWith(id + "/", StringComparison.Ordinal) && r.Any(m => m.Plural is not null)).Select(r => r.Key).FirstOrDefault() ?? reference;
        if (!_byReference.Contains(reference)) return null;
        _shown.Add(reference);
        return string.Join(' ', _byReference[reference].Select(m => EnglishOf(m, showsOne)));
    }

    /// <summary>A message's text without a choice: the one for one or for several, of the first member and the widest step.</summary>
    public static string EnglishOf(SourceMessage message, bool showsOne = false)
    {
        string? category = message.Plural is null ? null : CatalogSchema.EnglishCategories[showsOne ? 0 : ^1];
        return message.Variants.First(v => v.Category == category).Text.Raw;
    }

    private static string? PrefixOf(string reference) => reference.IndexOf('-') is > 0 and var hyphen ? reference[..(hyphen + 1)] : null;

    private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", "<br>", StringComparison.Ordinal);

    /// <summary>The places between the bars of a table row. A bar after a backslash is a character of its cell.</summary>
    private static List<Range> CellsOf(string line)
    {
        var bars = line.Index().Where(c => c.Item == '|' && (c.Index == 0 || line[c.Index - 1] != '\\')).Select(c => c.Index).ToList();
        return [.. bars.Zip(bars.Skip(1), (a, b) => (a + 1)..b)];
    }

    private void Error(int line, string message) => findings.Add(new Finding(path, line + 1, 1, FindingLevel.Error, Rule, message));

    [GeneratedRegex(@"^\s*<!-- l10n:begin (\S+) -->\s*\z")]
    private static partial Regex BeginComment { get; }

    [GeneratedRegex(@"^\s*<!-- l10n:end -->\s*\z")]
    private static partial Regex EndComment { get; }

    [GeneratedRegex(@"^\s*\|(\s*:?-+:?\s*\|)+\s*\z")]
    private static partial Regex Delimiters { get; }
}
