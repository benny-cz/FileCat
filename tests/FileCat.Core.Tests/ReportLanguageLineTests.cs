using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.Core.Tests;

/// <summary>
/// A report that a person asks for says in which language it is. Every part that converts a builder of such a report adds it to
/// <see cref="Builders"/>, and every builder of a document that stays English to <see cref="EnglishDocuments"/>.
/// </summary>
public sealed class ReportLanguageLineTests
{
    private const string Line = "Language: ";

    private static readonly Dictionary<string, Func<Task<string>>> Reports = new()
    {
        ["disk usage, Markdown"] = () => AnalysisReportSamples.UsageAsync(AnalysisReportFormat.Markdown),
        ["disk usage, HTML"] = () => AnalysisReportSamples.UsageAsync(AnalysisReportFormat.Html),
        ["disk usage comparison, Markdown"] = () => AnalysisReportSamples.ComparisonAsync(AnalysisReportFormat.Markdown),
        ["disk usage comparison, HTML"] = () => AnalysisReportSamples.ComparisonAsync(AnalysisReportFormat.Html)
    };
    private static readonly Dictionary<string, Func<Task<string>>> English = new()
    {
        ["disk usage, CSV"] = () => AnalysisReportSamples.UsageAsync(AnalysisReportFormat.Csv),
        ["disk usage comparison, CSV"] = () => AnalysisReportSamples.ComparisonAsync(AnalysisReportFormat.Csv)
    };
    public static TheoryData<string> Builders => [.. Reports.Keys];
    public static TheoryData<string> EnglishDocuments => [.. English.Keys];

    [Theory]
    [MemberData(nameof(Builders))]
    public async Task Every_report_builder_writes_the_language_line(string builder)
    {
        using var language = Loc.UseForTest("qps-ploc");
        Assert.Single(AnalysisReportSamples.Texts(await Reports[builder]()), line => line == Expected());
    }

    [Theory]
    [MemberData(nameof(Builders))]
    public async Task Line_follows_the_title_or_is_first(string builder)
    {
        using var language = Loc.UseForTest("qps-ploc");
        int at = Array.IndexOf(AnalysisReportSamples.Texts(await Reports[builder]()), Expected());
        Assert.InRange(at, 0, 1); // the title is one line
    }

    [Theory]
    [MemberData(nameof(Builders))]
    public async Task English_report_has_no_language_line(string builder)
    {
        Assert.True(Loc.Current.IsEnglish); Assert.Null(Fmt.LanguageLine());
        Assert.DoesNotContain(Line, string.Join('\n', AnalysisReportSamples.Texts(await Reports[builder]())));
    }

    [Theory]
    [MemberData(nameof(EnglishDocuments))]
    public async Task Captured_English_documents_have_no_language_line(string builder)
    {
        string english = await English[builder]();
        using var language = Loc.UseForTest("qps-ploc");
        string text = await English[builder]();
        Assert.Equal(english, text); Assert.DoesNotContain(Expected(), text); Assert.DoesNotContain(Line, text);
    }

    [Fact]
    public void Inspection_report_names_its_language_after_the_title()
    {
        var report = new Inspect.InspectionReport(LocalizedText.Rendered("File"), [], [LocalizedText.Rendered("A warning")]);
        Assert.Equal(report.ToText(), report.ToReportText());

        using var language = Loc.UseForTest("qps-ploc");
        Assert.Equal(["File", Expected(), "⚠ A warning", ""], report.ToReportText().ReplaceLineEndings("\n").Split('\n'));
    }

    private static string Expected() => Fmt.LanguageLine()!.ToSegments().ToString();
}
