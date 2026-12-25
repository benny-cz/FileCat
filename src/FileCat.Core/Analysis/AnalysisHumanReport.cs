using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

public enum AnalysisReportFormat { Markdown, Html, Csv }
public enum AnalysisReportScope { FilteredView, SelectedRows, EntireResult }
public enum AnalysisReportViewKind { NamespaceRows, GroupOverview, GroupMembers, SmallItems, SmallGroups, SmallGroupMembers }

/// <summary>Captured accounting, never recomputed from the display rows and never a source capability.</summary>
public sealed record AnalysisReportHeader(AnalysisMetric Metric, AnalysisReportScope Scope, DateTimeOffset StartedUtc, DateTimeOffset ObservedUtc,
    NamespaceCoverage Coverage, AnalysisFreshness Freshness, AnalysisTaint Taint, AnalysisTotals Totals, AnalysisLogicalTotals Logical,
    LocalizedText ScopeLabel, ulong Rows, bool DetailLimited = false)
{
    public bool SummaryDescribesSourceScope { get; init; }
    public bool NamespaceRowsOnly { get; init; }
    public bool HasUnmeasuredEvidence { get; init; }
    public bool HasUnmeasuredLogicalEvidence { get; init; }
    public AnalysisReportFilterContext? FilterContext { get; init; }
    public AnalysisReportBases? MeasurementBases { get; init; }
    public bool DetailedAllocation { get; init; }
    public AnalysisReportViewKind ViewKind { get; init; }
    public bool IncludesAccountingReferences { get; init; }
    public AnalysisReportOrder? TableOrder { get; init; }
    public string? FilterTimeZone { get; init; }
}
public sealed record AnalysisReportRow(AnalysisPathMetadata Path, string? DisplayLocation, AnalysisTotals Totals, AnalysisLogicalTotals Logical,
    bool NamespaceIncomplete, bool HasChargesElsewhere, bool IsFilterContext = false)
{
    public bool IsAccountingGroup { get; init; }
    /// <summary>What an accounting group is called; null for a captured entry.</summary>
    public LocalizedText? GroupLabel { get; init; }
    /// <summary>The location is longer than a report holds, so there is no <see cref="DisplayLocation"/>.</summary>
    public bool LocationTooLong { get; init; }
    public bool HasUnmeasuredEvidence { get; init; }
    public bool HasUnmeasuredLogicalEvidence { get; init; }
    public bool IsAccountingReference { get; init; }
    public bool LogicalNotApplicable { get; init; }
}

/// <summary>Inert streamed human output. Redaction omits all source names, locators and identifiers, including hidden metadata.</summary>
public static partial class AnalysisHumanReport
{
    public static async Task WriteAsync(Stream output, AnalysisReportHeader header, IAsyncEnumerable<AnalysisReportRow> rows,
        AnalysisReportFormat format, bool redactPaths, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(output); ArgumentNullException.ThrowIfNull(header); ArgumentNullException.ThrowIfNull(rows);
        if (!Enum.IsDefined(format) || !Enum.IsDefined(header.Metric) || !Enum.IsDefined(header.Scope) || !Enum.IsDefined(header.ViewKind) || !Enum.IsDefined(header.Coverage) ||
            !Enum.IsDefined(header.Freshness) || header.ObservedUtc < header.StartedUtc || header.Rows > AnalysisLimits.Observations ||
            header.Taint == 0 || (header.Taint & ~AnalysisPrivacy.All) != 0 ||
            format == AnalysisReportFormat.Csv && header.DetailLimited ||
            format != AnalysisReportFormat.Csv && header.Rows > AnalysisLimits.ChartLeaves || header.ScopeLabel.ToString().Length > AnalysisLimits.LocatorBytes)
            throw Fault.New<InvalidDataException>(AnalysisMsg.CapturedReportExceedsItsFormatDetailText);
        if (header.FilterContext is { } filterContext && (filterContext.Query is null || filterContext.Query.Length > AnalysisLimits.QueryBytes) ||
            header.TableOrder is { } order && !Enum.IsDefined(order.Sort) || header.FilterTimeZone?.Length > 256 ||
            header.MeasurementBases is { } bases && (bases.Labels.IsDefault || bases.Labels.Length > AnalysisLimits.Components || bases.Labels.Any(label => label is null || label.Length > 256) || bases.Labels.Sum(label => label.Length) > 65536))
            throw Fault.New<InvalidDataException>(AnalysisMsg.CapturedReportContextExceedsItsBoundsText);
        using var writer = new StreamWriter(output, new UTF8Encoding(false, true), 64 * 1024, leaveOpen: true);
        if (format == AnalysisReportFormat.Csv)
        {
            // A program reads this form, so it is in English whatever the language of the interface is.
            using var english = Loc.EnglishScope();
            await Line(AnalysisReportCsv.Head()).ConfigureAwait(false);
            await Line(AnalysisReportCsv.Metadata(header, redactPaths, Notes(header, redactPaths))).ConfigureAwait(false);
            await foreach (var (row, number) in DeclaredAsync(rows, header, cancellation).ConfigureAwait(false))
                await Line(AnalysisReportCsv.Item(header, row, number, redactPaths)).ConfigureAwait(false);
        }
        else
        {
            var page = new AnalysisReportPage(format, AnalysisReportPage.ReportStyle);
            await Shown(page.Head(AnalysisMsg.DiskSpaceReportText)).ConfigureAwait(false);
            foreach (var text in Paragraphs(header, redactPaths)) await Shown(page.Paragraph(text)).ConfigureAwait(false);
            await Shown(page.Heading(AnalysisMsg.ReportItemsText) + page.Columns([AnalysisMsg.ReportColumnItemText, AnalysisMsg.ReportColumnLocationText,
                AnalysisMsg.ReportColumnKnownValueText, AnalysisMsg.ReportColumnUnverifiedText, AnalysisMsg.ReportColumnMissingStatesText,
                AnalysisMsg.ReportColumnFileSizeBytesText, AnalysisMsg.ReportColumnFilePathsText, AnalysisMsg.ReportColumnCaveatsText], amounts: [2, 3, 5, 6])).ConfigureAwait(false);
            await foreach (var (row, number) in DeclaredAsync(rows, header, cancellation).ConfigureAwait(false))
                await Shown(page.Row(Cells(header, row, number, redactPaths))).ConfigureAwait(false);
            if (page.End is { } end) await Shown(end).ConfigureAwait(false);
        }
        await writer.FlushAsync(cancellation).ConfigureAwait(false);
        Task Line(string value) => writer.WriteLineAsync(value.AsMemory(), cancellation);
        Task Shown(string value) => Line(TextDirection.StripIsolates(value)); // What a person reads; the table for programs holds the paths as they are.
    }
    /// <summary>The rows with their numbers. They must be those that the header declares.</summary>
    private static async IAsyncEnumerable<(AnalysisReportRow Row, ulong Number)> DeclaredAsync(IAsyncEnumerable<AnalysisReportRow> rows, AnalysisReportHeader header,
        [EnumeratorCancellation] CancellationToken cancellation)
    {
        ulong count = 0;
        await foreach (var row in rows.WithCancellation(cancellation).ConfigureAwait(false))
        {
            cancellation.ThrowIfCancellationRequested();
            if (++count > header.Rows || !Enum.IsDefined(row.Path.Kind) || row.Path.Name.Length > AnalysisLimits.RawNameBytes * 2 || row.DisplayLocation?.Length > AnalysisLimits.LocatorBytes)
                throw Fault.New<InvalidDataException>(AnalysisMsg.ReportRowsDifferFromDeclaredCapturedText);
            yield return (row, count);
        }
        if (count != header.Rows) throw Fault.New<InvalidDataException>(AnalysisMsg.ReportEndedBeforeEveryDeclaredCapturedText);
    }

    private static LocalizedText[] Paragraphs(AnalysisReportHeader header, bool redact) =>
    [
        AnalysisMsg.ReportScopeText(header.Scope, redact ? AnalysisMsg.CapturedScopeText : header.ScopeLabel),
        AnalysisMsg.ReportObservedUtcText(Stamp(header.StartedUtc), Stamp(header.ObservedUtc)),
        Fmt.Sentences(AnalysisMsg.ReportMetricText(AnalysisMsg.ReportMetricNameText(header.Metric)), AnalysisMsg.MetricDefinitionText(header.Metric)),
        header.Coverage == NamespaceCoverage.CompleteUnderPolicy ? AnalysisMsg.TraversalCompleteText : AnalysisMsg.PartialObservationsText,
        AnalysisMsg.ReportFreshnessText(header.Freshness.DisplayName()),
        Privacy(header, redact), Context(header, redact), Summary(header), Accounting(header), AnalysisMsg.ReportFidelityText,
        header.DetailLimited ? AnalysisMsg.BoundedCapturedDetailText : AnalysisMsg.CapturedReportRowsText(checked((long)header.Rows)),
        AnalysisMsg.NoInsightResultsText
    ];
    /// <summary>What the form for programs says about the whole report, in the cell for notes.</summary>
    private static LocalizedText Notes(AnalysisReportHeader header, bool redact) => Fmt.Sentences(AnalysisMsg.MetricDefinitionText(header.Metric),
        Context(header, redact), Privacy(header, redact), Accounting(header), AnalysisMsg.ReportFidelityText);
    private static LocalizedText Privacy(AnalysisReportHeader header, bool redact) => Fmt.Sentences(
        redact ? AnalysisMsg.NamesAndLocatorsOmittedText : AnalysisMsg.SensitiveLocationsIncludedText,
        header.Taint.HasFlag(AnalysisTaint.PrivilegedDerived) ? AnalysisMsg.IncludesPrivilegedObservationsText : null);
    private static LocalizedText Accounting(AnalysisReportHeader header) => Fmt.Sentences(AnalysisMsg.FolderRollupsOverlapText,
        header.SummaryDescribesSourceScope ? AnalysisMsg.SummaryDescribesSourceScopeText : null,
        header.NamespaceRowsOnly ? AnalysisMsg.TableHoldsNamespaceRowsText : null,
        header.IncludesAccountingReferences ? AnalysisMsg.GroupsAndReferencePathsDifferText : null);
    private static LocalizedText Context(AnalysisReportHeader header, bool redact)
    {
        static LocalizedText Choice(bool? value) => value is null ? AnalysisMsg.AnswerNotCapturedText : value.Value ? AnalysisMsg.AnswerYesText : AnalysisMsg.AnswerNoText;
        return Fmt.Sentences(
        [
            header.FilterContext is not { } filter ? AnalysisMsg.NoDisplayPredicateText : AnalysisMsg.CapturedFilterQueryText(
                redact ? AnalysisMsg.ValueOmittedText : filter.Query.Length != 0 ? Whole(filter.Query)
                    : filter.RootScoped is null ? AnalysisMsg.QueryTextNotCapturedText : AnalysisMsg.NoTextPredicateText,
                Choice(filter.CaseSensitive), Choice(filter.RootScoped), Choice(filter.UnknownOnly)),
            header.FilterContext?.UsesPanelFilter == true ? AnalysisMsg.PanelFilterLimitsViewText : null,
            header.FilterContext is null ? null : AnalysisMsg.RecordedFilterTimeZoneText(
                redact ? AnalysisMsg.ValueOmittedText : header.FilterTimeZone is { } zone ? Whole(zone) : AnalysisMsg.AnswerNotCapturedText),
            AnalysisMsg.CapturedViewText(header.ViewKind),
            AnalysisMsg.RowOrderText(header.TableOrder?.Describe() ?? (header.Scope == AnalysisReportScope.SelectedRows ? AnalysisMsg.MarkOrderText : AnalysisMsg.SourceOrderText)),
            header.DetailedAllocation ? AnalysisMsg.DetailedAllocationPolicyText : AnalysisMsg.StandardAllocationPolicyText,
            .. Basis()
        ]);
        IEnumerable<LocalizedText?> Basis() => header.Metric != AnalysisMetric.OnDisk ? [AnalysisMsg.MetricUsesLogicalRecordsText]
            : header.MeasurementBases is not { } bases ? [AnalysisMsg.AllocationLabelsNotCapturedText]
            :
            [
                AnalysisMsg.AllocationLabelsUsedText(redact ? AnalysisMsg.AllocationLabelsOmittedText : bases.Labels.IsEmpty ? AnalysisMsg.NoAllocationLabelsText
                    : Fmt.Clauses([.. bases.Labels.Select(label => LocalizedText.Of(MessageArg.Code(Safe(label))))])),
                bases.DetailLimited ? AnalysisMsg.BasisLabelDetailLimitedText : null, AnalysisMsg.NoExclusiveBasisPerRowText
            ];
    }
    private static LocalizedText Summary(AnalysisReportHeader header) => AnalysisMsg.ReportSummaryText(
        header.Totals.CompatibleBasis ? Amount(header.Totals.Known) : AnalysisMsg.IncomparableBasesText,
        header.Totals.CompatibleBasis ? Amount(header.Totals.IdentityUnverified) : AnalysisMsg.IncomparableBasesText,
        Evidence(header.Totals.Missing, header.HasUnmeasuredEvidence), Grouped(header.Logical.KnownBytes), checked((long)header.Logical.Files),
        Evidence(header.Logical.Missing, header.HasUnmeasuredLogicalEvidence));

    private static TextSegments[] Cells(AnalysisReportHeader header, AnalysisReportRow row, ulong number, bool redact)
    {
        bool boundary = IsBoundary(row), files = header.Metric == AnalysisMetric.Files;
        return
        [
            redact ? AnalysisMsg.ReportItemNumberText(checked((long)number)).ToSegments() : row.GroupLabel is { } group ? group.ToSegments() : AnalysisNames.Value(AnalysisNames.DisplayName(row.Path)).ToSegments(),
            redact ? default : row.LocationTooLong ? AnalysisReportLineage.TooLong.ToSegments() : row.DisplayLocation is { } location ? Location(Safe(location)).ToSegments() : default,
            boundary ? (files ? AnalysisMsg.ValueNotCountedText : AnalysisMsg.ValueNotMeasuredText).ToSegments() : row.Totals.CompatibleBasis ? Digits(row.Totals.Known) : AnalysisMsg.IncomparableBasesText.ToSegments(),
            boundary ? AnalysisMsg.ValueNotMeasuredText.ToSegments() : row.Totals.CompatibleBasis ? Digits(row.Totals.IdentityUnverified) : AnalysisMsg.IncomparableBasesText.ToSegments(),
            Evidence(row.Totals.Missing, row.HasUnmeasuredEvidence).ToSegments(),
            row.LogicalNotApplicable ? AnalysisMsg.ValueNotApplicableText.ToSegments() : boundary ? AnalysisMsg.ValueNotMeasuredText.ToSegments() : Digits(row.Logical.KnownBytes),
            row.LogicalNotApplicable ? AnalysisMsg.ValueNotApplicableText.ToSegments() : boundary ? AnalysisMsg.ValueNotCountedText.ToSegments() : Digits(row.Logical.Files),
            Fmt.Clauses(row.NamespaceIncomplete ? AnalysisMsg.NamespaceIncompleteText : null, row.HasChargesElsewhere ? AnalysisMsg.ChargesElsewhereText : null,
                row.IsFilterContext ? AnalysisMsg.FilterContextText : null, row.IsAccountingReference ? AnalysisMsg.ReferencePathStatisticsText : null,
                row.LogicalNotApplicable ? AnalysisMsg.FileStatisticsNotApplicableText : Evidence(row.Logical.Missing, row.HasUnmeasuredLogicalEvidence)).ToSegments()
        ];
    }
    /// <summary>A link or a special entry, which the scan does not measure.</summary>
    internal static bool IsBoundary(AnalysisReportRow row) => !row.IsAccountingGroup && row.Path.Kind is AnalysisKind.Link or AnalysisKind.Special;

    internal static string Safe(string value) => AnalysisNames.Display(value, 4096, escapeTrailing: true);
    internal static string Markdown(string value)
    {
        var output = new StringBuilder();
        foreach (char c in value) { if ("\\`*_{}[]()<>#+-.!|~".Contains(c, StringComparison.Ordinal)) output.Append('\\'); output.Append(c); }
        return output.ToString();
    }
    internal static string CsvCell(string value)
    {
        var first = value.AsSpan().TrimStart();
        if (!first.IsEmpty && first[0] is '=' or '+' or '-' or '@') value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
    internal static ImmutableDictionary<MeasurementState, ulong> Supported(ImmutableDictionary<MeasurementState, ulong> states) =>
        states.Any(pair => !Enum.IsDefined(pair.Key)) ? throw Fault.New<InvalidDataException>(AnalysisMsg.ReportMeasurementStateUnsupportedText) : states;
    private static LocalizedText Evidence(ImmutableDictionary<MeasurementState, ulong> states, bool unknown) =>
        Fmt.Sentences(unknown ? AnalysisMsg.UnmeasuredEvidenceRemainsText : null, Fmt.Clauses([.. States(Supported(states))]));
    /// <summary>How many measurements are missing, one text for each state.</summary>
    internal static IEnumerable<LocalizedText> States(ImmutableDictionary<MeasurementState, ulong> states) => states.OrderBy(pair => pair.Key).Select(pair =>
        Fmt.LabelValue(AnalysisMsg.MissingStateText(pair.Key), LocalizedText.Of(MessageArg.Count(checked((long)pair.Value), invariant: true))));

    /// <summary>A name or an identifier that is safe to show already, whole.</summary>
    internal static LocalizedText Whole(string value) => LocalizedText.Of(MessageArg.Text(Safe(value), ushort.MaxValue));
    // The amounts of an analysis can be larger than any typed value of a text.
    internal static LocalizedText Amount(UInt128 value) => LocalizedText.Of(MessageArg.Code(Grouped(value)));
    internal static string Grouped(UInt128 value) => value.ToString("N0", CultureInfo.InvariantCulture);
    internal static string Stamp(DateTimeOffset time) => time.ToUniversalTime().ToString("u");

    /// <summary>A location that is safe to show already, whole.</summary>
    internal static LocalizedText Location(string shown) =>
        LocalizedText.Of(MessageArg.Path(new PathValue(shown, shown.StartsWith('/') ? PathSyntax.Slash : PathSyntax.Windows), int.MaxValue));
    // A number stands alone in its cell and without separators, so that it can be copied.
    internal static TextSegments Digits(UInt128 value) => new([new(value.ToString(CultureInfo.InvariantCulture), SegmentKind.Literal, null, null)], leftToRightBase: false);
    internal static TextSegments Signed([Technical] string number) => new([new(number, SegmentKind.LeftToRight, null, null)], leftToRightBase: false);
}
