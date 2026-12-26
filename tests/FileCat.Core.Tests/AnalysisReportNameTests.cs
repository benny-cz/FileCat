using FileCat.Core.Analysis;

namespace FileCat.Core.Tests;

// L-27: a human report's extension selects its format in any letter case, and .htm is HTML as well as .html.
public sealed class AnalysisReportNameTests
{
    [Theory]
    [InlineData("usage.md", AnalysisReportFormat.Markdown)] [InlineData("usage.MD", AnalysisReportFormat.Markdown)]
    [InlineData("usage.html", AnalysisReportFormat.Html)] [InlineData("usage.HTML", AnalysisReportFormat.Html)]
    [InlineData("usage.htm", AnalysisReportFormat.Html)] [InlineData("usage.Htm", AnalysisReportFormat.Html)]
    [InlineData("usage.csv", AnalysisReportFormat.Csv)] [InlineData("usage.CSV", AnalysisReportFormat.Csv)]
    public void A_report_extension_selects_its_format_in_any_letter_case(string name, AnalysisReportFormat format)
    {
        Assert.Equal(format, AnalysisExportDestination.ReportFormatOf(name));
        AnalysisExportDestination.ValidateName(name);
    }

    [Theory]
    [InlineData("usage.txt")] [InlineData("usage.mdx")] [InlineData("usage.html.bak")] [InlineData("usage")]
    public void Other_names_select_no_report_format(string name)
    {
        Assert.Null(AnalysisExportDestination.ReportFormatOf(name));
        Assert.Throws<ArgumentException>(() => AnalysisExportDestination.ValidateName(name));
    }

    [Fact]
    public void Other_outputs_keep_their_exact_extensions()
    {
        AnalysisExportDestination.ValidateName("inventory.fcdsa");
        Assert.Throws<ArgumentException>(() => AnalysisExportDestination.ValidateName("inventory.FCDSA"));
    }
}
