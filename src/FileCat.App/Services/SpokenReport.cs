using FileCat.App.Messages;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

/// <summary>
/// What a report window's spoken-line readout says for each line of <see cref="InspectionReport.ToText"/>: a section's
/// title as a heading, a warning as a warning, a field as "name: value", a table as its column names and row count, and
/// each row as its cells under their column names. The text itself (shown, found, copied and saved) is unchanged.
/// </summary>
internal static class SpokenReport
{
    /// <summary>
    /// One entry per line of <paramref name="text"/>, which must be <paramref name="report"/>'s own text. Null entries are
    /// read as shown: blank lines, and every line of a part whose value holds a line break. Null as a whole when the report's
    /// structure does not account for every line of the text, so a mismatch never attaches words to the wrong line.
    /// </summary>
    public static string?[]? Lines(InspectionReport report, string text)
    {
        var spoken = new List<string?>();
        void Add(string said, params string[] parts)
        {
            int breaks = 0;
            foreach (string part in parts) breaks += part.AsSpan().Count('\n');
            spoken.Add(breaks == 0 ? said : null);
            for (int i = 0; i < breaks; i++) spoken.Add(null);
        }

        Add(report.Format, report.Format);
        foreach (LocalizedText warning in report.Warnings) Add(ReportTextMsg.SpokenWarning(warning), warning);
        foreach (var section in report.Sections) Section(section, depth: 0);
        return spoken.Count == text.AsSpan().Count('\n') ? spoken.ToArray() : null;

        void Section(InspectionSection section, int depth)
        {
            spoken.Add(null); // the blank line before every title
            Add(depth == 0 ? ReportTextMsg.SpokenSection(section.Title) : ReportTextMsg.SpokenSubsection(section.Title), section.Title);
            foreach (var (name, value) in section.Fields) Add(Fmt.LabelValue(name, value), name, value);
            if (section.Table is { } table)
            {
                if (section.Fields.Count > 0) spoken.Add(null);
                var columns = table.Columns;
                LocalizedText names = Fmt.List(columns, ListKind.Plain);
                Add(table.Rows.Count == 0 ? ReportTextMsg.SpokenTableWithoutRows(names) : ReportTextMsg.SpokenTable(table.Rows.Count, names), [.. columns]);
                spoken.Add(ReportTextMsg.SpokenTableRule);
                for (int r = 0; r < table.Rows.Count; r++)
                {
                    LocalizedText[] row = table.Rows[r];
                    var cells = new List<LocalizedText>();
                    var parts = new List<string>();
                    for (int c = 0; c < columns.Count; c++)
                    {
                        // As the text lays it out: cells past the last column are not shown.
                        string cell = c < row.Length ? row[c].ToString() : "";
                        parts.Add(cell);
                        if (cell.Length > 0) cells.Add(Fmt.LabelValue(columns[c], row[c]));
                    }
                    Add(cells.Count == 0 ? ReportTextMsg.SpokenEmptyRow(r + 1, table.Rows.Count)
                        : ReportTextMsg.SpokenRow(r + 1, table.Rows.Count, Fmt.Clauses([.. cells])), [.. parts]);
                }
                if (table.More is { } more) Add(more, more);
            }
            if (section.Lines.Count > 0)
            {
                if (section.Fields.Count > 0 || section.Table is not null) spoken.Add(null);
                foreach (LocalizedText line in section.Lines) Add(line, line);
            }
            foreach (var child in section.Children) Section(child, depth + 1);
        }
    }
}
