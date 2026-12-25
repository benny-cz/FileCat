// l10n-file: technical (the markup of a report, whose words come from the catalog)
using System.Net;
using FileCat.Core.Localization;

namespace FileCat.Core.Analysis;

/// <summary>A report for people in one of its two forms: Markdown, or a page in HTML. It is in the language of the interface.</summary>
internal sealed class AnalysisReportPage(AnalysisReportFormat format, string style)
{
    internal const string ReportStyle = "body{font:1rem system-ui,sans-serif;max-width:80rem;margin:2rem auto;padding:0 1rem;color:#171717;background:#fff}table{border-collapse:collapse;width:100%}td,th{border:1px solid #777;padding:.5rem;vertical-align:top;overflow-wrap:anywhere;text-align:start}td{font-variant-numeric:tabular-nums}.notice{font-weight:bold}";
    internal const string ComparisonStyle = "body{font:1rem system-ui,sans-serif;margin:2rem;color:#171717;background:#fff}table{border-collapse:collapse}td,th{border:1px solid #777;padding:.5rem;overflow-wrap:anywhere}";
    private readonly bool _html = format == AnalysisReportFormat.Html;

    /// <summary>The title, and after it the line that names the language; a report in English has none.</summary>
    internal string Head(LocalizedText title)
    {
        var language = Fmt.LanguageLine();
        if (!_html) return "# " + Markdown(title) + "\n" + (language is null ? "" : "\n" + Markdown(language) + "\n");
        return "<!DOCTYPE html><html lang=\"" + Loc.Language.Id + (Loc.IsRightToLeft ? "\" dir=\"rtl" : "") + "\"><head><meta charset=\"utf-8\"><title>" + WebUtility.HtmlEncode(title.ToSegments().ToString()) +
            "</title><style>" + style + "</style></head><body><h1>" + Html(title) + "</h1>" + (language is null ? "" : Paragraph(language));
    }

    internal string Paragraph(LocalizedText text) => _html ? "<p>" + Html(text) + "</p>" : Markdown(text) + "\n";
    internal string Heading(LocalizedText text) => _html ? "<h2>" + Html(text) + "</h2>" : "## " + Markdown(text) + "\n\n";

    /// <param name="amounts">The columns that hold numbers, which Markdown sets to the right.</param>
    internal string Columns(IReadOnlyList<LocalizedText> columns, params int[] amounts) => _html
        ? "<table><thead><tr>" + string.Concat(columns.Select(column => "<th>" + Html(column) + "</th>")) + "</tr></thead><tbody>"
        // A heading holds no name from outside, so only what would end its cell is written out.
        : "| " + string.Join(" | ", columns.Select(column => column.ToSegments().ToString().Replace("|", "\\|", StringComparison.Ordinal))) + " |\n| " +
            string.Join(" | ", columns.Select((_, index) => amounts.Contains(index) ? "---:" : "---")) + " |";

    internal string Row(IEnumerable<TextSegments> cells) => _html
        ? "<tr>" + string.Concat(cells.Select(cell => "<td>" + cell.ToHtml() + "</td>")) + "</tr>"
        : "| " + string.Join(" | ", cells.Select(cell => AnalysisHumanReport.Markdown(cell.ToString()))) + " |";

    /// <summary>What ends the page; null in Markdown, which needs nothing.</summary>
    internal string? End => _html ? "</tbody></table></body></html>" : null;

    private static string Html(LocalizedText text) => text.ToSegments().ToHtml();
    private static string Markdown(LocalizedText text) => AnalysisHumanReport.Markdown(text.ToSegments().ToString());
}
