using System.Collections.Immutable;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.Core.Tests;

/// <summary>The two disk usage reports with facts that no scan had to find.</summary>
internal static class AnalysisReportSamples
{
    internal const string Name = "photo.jpg", Location = @"C:\Pictures\photo.jpg";
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>The report about one scan, with one row.</summary>
    internal static Task<string> UsageAsync(AnalysisReportFormat format, string name = Name, string location = Location, bool redact = false)
    {
        var missing = ImmutableDictionary<MeasurementState, ulong>.Empty.Add(MeasurementState.Unsupported, 4321);
        var totals = new AnalysisTotals(1_234_567, 2_345_678, 1, missing, true); var logical = new AnalysisLogicalTotals(3_456_789, 4_567, missing);
        var header = new AnalysisReportHeader(AnalysisMetric.OnDisk, AnalysisReportScope.FilteredView, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1),
            NamespaceCoverage.Partial, AnalysisFreshness.PossiblyStale, AnalysisTaint.OrdinarySensitive, totals, logical, AnalysisNames.Value(AnalysisNames.Display(name)), 1)
        {
            FilterContext = new("name:photo", true, false, false), MeasurementBases = new(["standard"], false), FilterTimeZone = "UTC",
            ViewKind = AnalysisReportViewKind.SmallItems, TableOrder = new(AnalysisTableSort.ActiveMetric, true)
        };
        return TextAsync(output => AnalysisHumanReport.WriteAsync(output, header, Each(new AnalysisReportRow(At(name), location, totals, logical, true, true)), format, redact, Cancellation));
    }

    /// <summary>The report about two scans, with a row that has changed and one that has no counterpart.</summary>
    internal static Task<string> ComparisonAsync(AnalysisReportFormat format, string location = Location, bool redact = false)
    {
        var missing = ImmutableDictionary<MeasurementState, ulong>.Empty.Add(MeasurementState.Unsupported, 4321);
        AnalysisComparisonReportSide Side(ulong known, int hours) => new(new(Guid.Empty, 1, 1, "sample", DateTimeOffset.UnixEpoch.AddHours(hours), DateTimeOffset.UnixEpoch.AddHours(hours + 1)),
            NamespaceCoverage.CompleteUnderPolicy, AnalysisFreshness.Observed, new(known, 0, 0, missing, true));
        var one = new AnalysisComparisonReportPaths([AnalysisHumanReport.Safe(location)], 1);
        var facts = new AnalysisComparisonReportFacts(AnalysisReportScope.FilteredView, new() { Metric = AnalysisMetric.FileSize, Query = "name:photo" },
            new(true, true, true, false, true, true, []), Side(1_234_567, 0), Side(3_456_789, 2), new(false, 2_222_222), 2, 2, AnalysisTaint.OrdinarySensitive, Indexed: false);
        return TextAsync(output => AnalysisComparisonReportForm.WriteAsync(output, facts, Each(
            new AnalysisComparisonReportRow(AnalysisChange.Growing, one, one, AnalysisMeasurement.Known(1_234_567), AnalysisMeasurement.Known(3_456_789),
                new(false, 2_222_222), 180, AnalysisComparisonEvidence.PathBased, Messages.AnalysisMsg.ObservedMetricDifferenceText),
            new AnalysisComparisonReportRow(AnalysisChange.MetadataChanged, one, one with { Total = 5_201 }, AnalysisMeasurement.Known(1), AnalysisMeasurement.Missing(MeasurementState.Failed),
                null, null, AnalysisComparisonEvidence.Structural, Messages.AnalysisMsg.DifferenceNotSupportedText)), format, redact, Cancellation));
    }

    /// <summary>An HTML report as a reader sees it: without the elements that keep a value's direction.</summary>
    internal static string WithoutElements(string html) => Regex.Replace(html, "</?bdi( dir=\"ltr\")?>", "");

    /// <summary>The headings, paragraphs and cells of a Markdown or HTML report, as a reader sees them.</summary>
    internal static string[] Texts(string report)
    {
        if (report.StartsWith("<!DOCTYPE html>", StringComparison.Ordinal))
            return [.. Regex.Split(WithoutElements(report[report.IndexOf("<h1>", StringComparison.Ordinal)..]), "<[^>]+>").Select(text => WebUtility.HtmlDecode(text.Trim())).Where(text => text.Length != 0)];
        return [.. report.Split('\n').Select(line => line.Trim()).Where(line => line.Length != 0 && !line.StartsWith("| ---", StringComparison.Ordinal))
            .SelectMany(line => line.StartsWith('|') ? line[2..^2].Split(" | ") : [line.TrimStart('#', ' ')]).Select(text => Regex.Replace(text, @"\\(.)", "$1"))];
    }

    private static AnalysisPathMetadata At(string name) => new(42, "root", 0, name, AnalysisKind.File, "object", null, null, null,
        MeasurementState.Known, true, "utf8", [.. Encoding.UTF8.GetBytes(name)], null, "identity");
    private static async IAsyncEnumerable<T> Each<T>(params T[] rows) { await Task.CompletedTask; foreach (var row in rows) yield return row; }
    private static async Task<string> TextAsync(Func<Stream, Task> write)
    {
        using var stream = new MemoryStream(); await write(stream); return Encoding.UTF8.GetString(stream.ToArray());
    }
}
