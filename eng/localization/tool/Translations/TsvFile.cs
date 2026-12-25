namespace FileCat.Localization.Tool;

/// <summary>A line of a table with tabs between its columns.</summary>
/// <param name="Offset">Where the line begins in its file.</param>
internal sealed record TsvRow(int Offset, IReadOnlyList<string> Cells)
{
    public string this[int column] => Cells[column];
}

/// <summary>The tables under <c>lang/</c>: no header line, tabs between the columns, sorted by the first one, which names the row.</summary>
internal static class TsvFile
{
    private const string Rule = "V-02";

    /// <summary>The rows that have the right number of columns. The others, a row out of order and a second row of a name are findings.</summary>
    /// <param name="hasComment">The first line is no row; its reader has judged it.</param>
    public static IEnumerable<TsvRow> Rows(SourceText source, int columns, Findings findings, bool hasComment = false)
    {
        string? last = null;
        foreach (var (number, line) in source.Text.TrimEnd('\n').Split('\n').Index().Skip(hasComment ? 1 : 0))
        {
            if (line.Length == 0 && number == 0) yield break; // an empty file
            int offset = source.Offset(number, 0);
            string[] cells = line.TrimEnd('\r').Split('\t');
            if (cells.Length != columns)
            {
                findings.Error(source, offset, Rule, $"the line has {cells.Length} columns, not {columns}");
                continue;
            }
            int order = last is null ? -1 : string.CompareOrdinal(last, cells[0]);
            if (order == 0) findings.Error(source, offset, Rule, $"{Findings.Quote(cells[0])} has two lines");
            else if (order > 0) findings.Error(source, offset, Rule, $"{Findings.Quote(cells[0])} stands after {Findings.Quote(last!)}; the lines are sorted by their first column");
            last = cells[0];
            yield return new TsvRow(offset, cells);
        }
    }

    /// <summary>The rows in the order given. A tab or a line break in a cell would break the table, so each becomes a space.</summary>
    public static string Text(IEnumerable<IReadOnlyList<string>> rows) =>
        string.Concat(rows.Select(r => string.Join('\t', r.Select(c => c.Replace('\t', ' ').Replace('\n', ' '))) + "\n"));
}
