using System.Net;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.Core.Tests;

/// <summary>The two disk usage reports in other languages: what follows the language of the interface, and what does not.</summary>
public sealed class AnalysisReportLanguageTests
{
    private static readonly string LongName = "תמונה <b>|*_" + new string('x', 300) + (char)0x202E + ".jpg. ";

    [Theory]
    [InlineData("en", "<!DOCTYPE html><html lang=\"en\"><head>")]
    [InlineData("qps-ploc", "<!DOCTYPE html><html lang=\"qps-ploc\"><head>")]
    [InlineData("qps-plocm", "<!DOCTYPE html><html lang=\"qps-plocm\" dir=\"rtl\"><head>")]
    public async Task Html_root_has_lang_and_dir(string language, string root)
    {
        using var scope = Loc.UseForTest(language);
        Assert.StartsWith(root, await AnalysisReportSamples.UsageAsync(AnalysisReportFormat.Html), StringComparison.Ordinal);
        Assert.StartsWith(root, await AnalysisReportSamples.ComparisonAsync(AnalysisReportFormat.Html), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AnalysisReportFormat.Markdown)] [InlineData(AnalysisReportFormat.Html)]
    public async Task Markdown_and_html_are_in_the_UI_language(AnalysisReportFormat format)
    {
        string[] english = [.. AnalysisReportSamples.Texts(await AnalysisReportSamples.UsageAsync(format)), .. AnalysisReportSamples.Texts(await AnalysisReportSamples.ComparisonAsync(format))];
        using var scope = Loc.UseForTest("qps-ploc");
        string[] pseudo = [.. AnalysisReportSamples.Texts(await AnalysisReportSamples.UsageAsync(format)), .. AnalysisReportSamples.Texts(await AnalysisReportSamples.ComparisonAsync(format))];
        Assert.Equal(english.Length + 2, pseudo.Length); // each has the line that names the language
        // Only a name, a location and a number stay as they are.
        string[] values = [AnalysisReportSamples.Name, AnalysisReportSamples.Location, "1234567", "2345678", "3456789", "4567", "+2222222", "180%", "1"];
        Assert.Equal(values.Order(StringComparer.Ordinal), pseudo.Intersect(english).Order(StringComparer.Ordinal));
        Assert.All(pseudo.Except(values), text => Assert.Contains('[', text));
    }

    [Theory]
    [InlineData("en")] [InlineData("qps-ploc")] [InlineData("qps-plocm")]
    public async Task Numbers_are_invariant_under_a_regional_format_with_other_separators(string language)
    {
        string[] expected, actual;
        using (Loc.UseForTest(language, regional: RegionalFormat.Invariant)) expected = await All();
        using (Loc.UseForTest(language, regional: RegionalFormat.ForTest("de-DE")))
        {
            Assert.Equal("1.234.567", Fmt.Count(1_234_567));
            actual = await All();
        }
        Assert.Equal(expected, actual);
        Assert.All(actual.Take(2), text => { Assert.Contains("1,234,567", text); Assert.Contains("1234567", text); Assert.DoesNotContain("1.234.567", text); });

        static async Task<string[]> All()
        {
            var texts = new List<string>();
            foreach (var format in new[] { AnalysisReportFormat.Markdown, AnalysisReportFormat.Html, AnalysisReportFormat.Csv })
                texts.AddRange([await AnalysisReportSamples.UsageAsync(format), await AnalysisReportSamples.ComparisonAsync(format)]);
            return [.. texts];
        }
    }

    [Theory]
    [InlineData("en")] [InlineData("qps-ploc")] [InlineData("qps-plocm")]
    public async Task Names_and_locations_are_whole_and_escaped_as_at_the_baseline(string language)
    {
        using var scope = Loc.UseForTest(language, isolation: true);
        string location = @"C:\Users\" + LongName, name = AnalysisNames.Display(LongName, 4096, escapeTrailing: true), shown = AnalysisNames.Display(location, 4096, escapeTrailing: true);
        Assert.EndsWith(@"\u202E.jpg\u002E\u0020", name); Assert.True(name.Length > 300);

        string markdown = await AnalysisReportSamples.UsageAsync(AnalysisReportFormat.Markdown, LongName, location);
        Assert.Contains("| " + AnalysisHumanReport.Markdown(name) + " | " + AnalysisHumanReport.Markdown(shown) + " |", markdown);
        Assert.Contains(" " + AnalysisHumanReport.Markdown(shown) + " |", await AnalysisReportSamples.ComparisonAsync(AnalysisReportFormat.Markdown, location));

        string html = AnalysisReportSamples.WithoutElements(await AnalysisReportSamples.UsageAsync(AnalysisReportFormat.Html, LongName, location));
        Assert.Contains("<td>" + WebUtility.HtmlEncode(name) + "</td><td>" + WebUtility.HtmlEncode(shown) + "</td>", html);
        Assert.Contains("<td>" + WebUtility.HtmlEncode(shown) + "</td>",
            AnalysisReportSamples.WithoutElements(await AnalysisReportSamples.ComparisonAsync(AnalysisReportFormat.Html, location)));

        string csv = await AnalysisReportSamples.UsageAsync(AnalysisReportFormat.Csv, LongName, location);
        Assert.Contains("\"" + name + "\",", csv); Assert.Contains("\"" + shown + "\",", csv);
    }

    [Theory]
    [InlineData("en")] [InlineData("qps-plocm")]
    public async Task Html_isolates_paths_with_bdi_and_has_no_isolate_characters(string language)
    {
        using var scope = Loc.UseForTest(language, isolation: true);
        const string location = @"C:\תמונות\a & b.jpg";
        const string cell = @"<td><bdi dir=""ltr"">C:\<bdi dir=""ltr"">תמונות</bdi>\<bdi dir=""ltr"">a &amp; b.jpg</bdi></bdi></td>";
        string usage = await AnalysisReportSamples.UsageAsync(AnalysisReportFormat.Html, "תמונה.jpg", location), comparison = await AnalysisReportSamples.ComparisonAsync(AnalysisReportFormat.Html, location);
        Assert.Contains("<td><bdi>תמונה.jpg</bdi></td>" + cell, usage); Assert.Contains(cell + cell, comparison);
        foreach (var format in Enum.GetValues<AnalysisReportFormat>())
            Assert.All([await AnalysisReportSamples.UsageAsync(format, "תמונה.jpg", location), await AnalysisReportSamples.ComparisonAsync(format, location)],
                text => Assert.Equal(TextDirection.StripControls(text), text));
    }

    [Fact]
    public async Task Csv_is_English_with_invariant_numbers_under_a_pseudo_language()
    {
        string usage = await AnalysisReportSamples.UsageAsync(AnalysisReportFormat.Csv), comparison = await AnalysisReportSamples.ComparisonAsync(AnalysisReportFormat.Csv);
        Assert.StartsWith("\"row_kind\",\"format_version\",", usage, StringComparison.Ordinal);
        Assert.Contains("1234567", usage); Assert.Contains("1234567", comparison); Assert.Contains("\"Unsupported: 4321\"", usage); Assert.Contains("PathBased", comparison);
        foreach (string language in new[] { "qps-ploc", "qps-ploca", "qps-plocm" })
        {
            using var scope = Loc.UseForTest(language, isolation: true, regional: RegionalFormat.ForTest("de-DE"));
            Assert.Equal(usage, await AnalysisReportSamples.UsageAsync(AnalysisReportFormat.Csv));
            Assert.Equal(comparison, await AnalysisReportSamples.ComparisonAsync(AnalysisReportFormat.Csv));
        }
    }
}
