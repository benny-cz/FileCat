using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

/// <summary>One of the two compared scans, as the head of a report names it.</summary>
internal sealed record AnalysisComparisonReportSide(SessionIdentity Identity, NamespaceCoverage Coverage, AnalysisFreshness Freshness, AnalysisTotals Totals);

/// <param name="Indexed">The rows come from files on the disk, so that a cell holds as many paths as have room.</param>
internal sealed record AnalysisComparisonReportFacts(AnalysisReportScope Scope, AnalysisComparisonView View, AnalysisComparisonCompatibility Compatibility,
    AnalysisComparisonReportSide Previous, AnalysisComparisonReportSide Current, AnalysisDelta? NetChange, ulong Rows, ulong MatchingRows, AnalysisTaint Taint, bool Indexed)
{
    internal bool DetailLimited => Rows != MatchingRows;
}

/// <param name="Shown">The first locations, safe to show; null for one that is longer than a report holds.</param>
/// <param name="Total">How many locations the item has.</param>
internal readonly record struct AnalysisComparisonReportPaths(ImmutableArray<string?> Shown, ulong Total)
{
    internal static AnalysisComparisonReportPaths None { get; } = new([], 0);
    internal bool IsCut => (ulong)Shown.Length != Total;
}

internal sealed record AnalysisComparisonReportRow(AnalysisChange Change, AnalysisComparisonReportPaths PreviousPaths, AnalysisComparisonReportPaths CurrentPaths,
    AnalysisMeasurement? Previous, AnalysisMeasurement? Current, AnalysisDelta? Delta, double? RelativePercent, AnalysisComparisonEvidence Evidence, LocalizedText Explanation);

/// <summary>Writes the report about a comparison, for the comparison in memory and for the indexed one.</summary>
internal static class AnalysisComparisonReportForm
{
    internal static async Task WriteAsync(Stream output, AnalysisComparisonReportFacts facts, IAsyncEnumerable<AnalysisComparisonReportRow> rows,
        AnalysisReportFormat format, bool redact, CancellationToken cancellation)
    {
        using var writer = new StreamWriter(output, new UTF8Encoding(false, true), 64 * 1024, leaveOpen: true);
        if (format == AnalysisReportFormat.Csv)
        {
            // A program reads this form, so it is in English whatever the language of the interface is.
            using var english = Loc.EnglishScope();
            await Line(AnalysisReportCsv.ComparisonHead()).ConfigureAwait(false);
            await Line(AnalysisReportCsv.ComparisonMetadata(facts, redact, Context(facts, redact, forPrograms: true))).ConfigureAwait(false);
            await foreach (var row in rows.ConfigureAwait(false)) await Line(AnalysisReportCsv.ComparisonItem(facts, row, redact)).ConfigureAwait(false);
        }
        else
        {
            var page = new AnalysisReportPage(format, AnalysisReportPage.ComparisonStyle);
            string gap = format == AnalysisReportFormat.Markdown ? "\n" : "";
            await Shown(page.Head(AnalysisMsg.ComparisonReportText) + gap + page.Paragraph(Context(facts, redact, forPrograms: false)) + gap + page.Columns([
                AnalysisMsg.ReportColumnChangeText, AnalysisMsg.ReportColumnPreviousPathsText, AnalysisMsg.ReportColumnCurrentPathsText,
                AnalysisMsg.ReportColumnPreviousValueText, AnalysisMsg.ReportColumnCurrentValueText, AnalysisMsg.ReportColumnDifferenceText,
                AnalysisMsg.ReportColumnRelativeChangeText, AnalysisMsg.ReportColumnEvidenceText, AnalysisMsg.ReportColumnNotesText])).ConfigureAwait(false);
            await foreach (var row in rows.ConfigureAwait(false)) await Shown(page.Row(Cells(facts, row, redact))).ConfigureAwait(false);
            if (page.End is { } end) await Shown(end).ConfigureAwait(false);
        }
        await writer.FlushAsync(cancellation).ConfigureAwait(false);
        Task Line(string value) => writer.WriteLineAsync(value.AsMemory(), cancellation);
        Task Shown(string value) => Line(TextDirection.StripIsolates(value)); // What a person reads; the table for programs holds the paths as they are.
    }

    /// <summary>The facts about the whole report.</summary>
    /// <param name="forPrograms">With the identifiers of states and choices, and with plain digits.</param>
    private static LocalizedText Context(AnalysisComparisonReportFacts facts, bool redact, bool forPrograms)
    {
        var view = facts.View; var compatible = facts.Compatibility; var metric = AnalysisMsg.ReportMetricNameText(view.Metric);
        return Fmt.Sentences(
            facts.Scope == AnalysisReportScope.EntireResult ? AnalysisMsg.EntireComparisonText(metric) : AnalysisMsg.FilteredComparisonText(metric),
            AnalysisMsg.MetricDefinitionText(view.Metric),
            AnalysisMsg.ComparisonObservationsText(Stamp(facts.Previous.Identity.StartedUtc), Stamp(facts.Previous.Identity.ObservedUtc),
                Stamp(facts.Current.Identity.StartedUtc), Stamp(facts.Current.Identity.ObservedUtc)),
            AnalysisMsg.ComparisonCompatibilityText(Is(compatible.SamePolicy), Is(compatible.SameBasis), Is(compatible.SameScope), Is(compatible.VerifiedIdentityContext)),
            AnalysisMsg.PreviousCoverageText(Word(facts.Previous.Coverage, facts.Previous.Coverage.DisplayName()), Word(facts.Previous.Freshness, facts.Previous.Freshness.DisplayName())),
            AnalysisMsg.CurrentCoverageText(Word(facts.Current.Coverage, facts.Current.Coverage.DisplayName()), Word(facts.Current.Freshness, facts.Current.Freshness.DisplayName())),
            AnalysisMsg.FullInputTotalsText(Totals(facts.Previous.Totals), Totals(facts.Current.Totals),
                facts.NetChange is { } change ? LocalizedText.Of(MessageArg.Code(Sign(change) + Digits(change.Magnitude))) : AnalysisMsg.UnknownDifferenceText),
            AnalysisMsg.ComparisonSelectionText(Word(view.Cohort, view.Cohort.DisplayName()), Word(view.Order, view.Order.DisplayName()),
                Word(view.QuerySide, view.QuerySide.DisplayName()), Is(view.CaseSensitive), Is(view.ShowUnknown)),
            AnalysisMsg.ComparisonQueryText(redact ? AnalysisMsg.ValueOmittedText : view.Query.Length == 0 ? AnalysisMsg.QueryNoneText : AnalysisHumanReport.Whole(view.Query)),
            AnalysisMsg.DeclaredItemRowsText(Digits(facts.Rows), Digits(facts.MatchingRows)),
            !facts.DetailLimited ? null : facts.Indexed ? AnalysisMsg.ComparisonDetailLimitedCsvText(AnalysisLimits.ChartLeaves) : AnalysisMsg.ComparisonDetailLimitedText(AnalysisLimits.ChartLeaves),
            redact ? AnalysisMsg.ComparisonNamesOmittedText : AnalysisMsg.ComparisonPathsIncludedText,
            facts.Taint.HasFlag(AnalysisTaint.PrivilegedDerived) ? AnalysisMsg.ContainsPrivilegedObservationsText : null,
            facts.Taint.HasFlag(AnalysisTaint.ImportedUnverified) ? AnalysisMsg.ContainsImportedObservationsText : null,
            AnalysisMsg.ComparisonAccountingNotesText, facts.Indexed ? AnalysisMsg.PathCellsBoundedText : null, AnalysisMsg.ComparisonFidelityText);

        LocalizedText Word<TEnum>(TEnum value, LocalizedText shown) where TEnum : struct, Enum => forPrograms ? LocalizedText.Of(MessageArg.Code(value.ToString())) : shown;
        static LocalizedText Is(bool value) => value ? AnalysisMsg.ReportTrueText : AnalysisMsg.ReportFalseText;
        string Digits(UInt128 value) => forPrograms ? AnalysisReportCsv.Digits(value) : AnalysisHumanReport.Grouped(value);
        LocalizedText Totals(AnalysisTotals totals)
        {
            var missing = forPrograms ? LocalizedText.Of(MessageArg.Code(AnalysisReportCsv.States(totals.Missing, ", "))) : Fmt.List(AnalysisHumanReport.States(totals.Missing), ListKind.Plain);
            return totals.CompatibleBasis ? AnalysisMsg.ComparisonTotalsText(Digits(totals.Known), Digits(totals.IdentityUnverified), missing) : AnalysisMsg.IncomparableTotalsText(missing);
        }
    }

    private static TextSegments[] Cells(AnalysisComparisonReportFacts facts, AnalysisComparisonReportRow row, bool redact) =>
    [
        row.Change.DisplayName().ToSegments(), Paths(row.PreviousPaths, facts.Indexed), Paths(row.CurrentPaths, facts.Indexed), Value(row.Previous), Value(row.Current),
        row.Delta is { } delta ? AnalysisHumanReport.Signed(Difference(delta)) : AnalysisMsg.UnknownDifferenceText.ToSegments(),
        row.Delta is null ? AnalysisMsg.UnknownDifferenceText.ToSegments() : row.RelativePercent is { } percent ? AnalysisHumanReport.Signed(Percent(percent)) : AnalysisMsg.NewZeroBaselineText.ToSegments(),
        row.Evidence.DisplayName().ToSegments(), (redact ? AnalysisMsg.ExplanationsOmittedText : row.Explanation).ToSegments()
    ];
    private static TextSegments Paths(AnalysisComparisonReportPaths paths, bool indexed)
    {
        if (paths.Total == 0) return default;
        var shown = Fmt.Clauses([.. paths.Shown.Select(path => path is null ? AnalysisReportLineage.TooLong : AnalysisHumanReport.Location(path))]);
        long first = paths.Shown.Length, total = checked((long)paths.Total);
        return Fmt.Sentences(shown, !paths.IsCut ? null : indexed ? AnalysisMsg.FirstAliasesFitText(first, total) : AnalysisMsg.FirstAliasesShownText(first, total)).ToSegments();
    }
    private static TextSegments Value(AnalysisMeasurement? value) => value is not { } captured ? AnalysisMsg.ValueNotObservedText.ToSegments()
        : captured.IsKnown ? AnalysisHumanReport.Digits(captured.Value!.Value) : AnalysisMsg.MissingStateText(captured.State).ToSegments();

    [return: Technical]
    internal static string Stamp(DateTimeOffset time) => time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    [return: Technical]
    internal static string Difference(AnalysisDelta delta) => Sign(delta) + AnalysisReportCsv.Digits(delta.Magnitude);
    [return: Technical]
    internal static string Percent(double value) => value.ToString("G17", CultureInfo.InvariantCulture) + "%";
    private static string Sign(AnalysisDelta delta) => delta.Magnitude == 0 ? "" : delta.Negative ? "-" : "+";
}
