using System.Collections.Immutable;
using System.Globalization;
using FileCat.Core.Localization;

namespace FileCat.Core.Analysis;

/// <summary>
/// The names of the columns and the worded values of the reports that a program reads. They belong to the format, so they do
/// not follow the texts of the interface.
/// </summary>
[Tokens]
internal static class AnalysisReportTokens
{
    internal static readonly ImmutableArray<string> Columns = ["row_kind", "format_version", "export_scope", "metric", "item", "display_location", "entry_kind",
        "active_known", "identity_unverified", "active_missing", "basis_comparable", "file_size_known_bytes", "file_size_missing", "file_paths",
        "namespace_incomplete", "charges_elsewhere", "filter_context", "coverage", "observed_utc", "paths_redacted", "spreadsheet_safe", "declared_item_rows", "notes"];
    internal static readonly ImmutableArray<string> ComparisonColumns = ["row_kind", "format_version", "export_scope", "metric", "change", "previous_paths",
        "current_paths", "previous_value", "previous_state", "current_value", "current_state", "signed_delta", "relative_percent", "comparison_evidence",
        "previous_observed_utc", "current_observed_utc", "paths_redacted", "spreadsheet_safe", "declared_item_rows", "notes"];
    internal const string FormatVersion = "1", Metadata = "metadata", Item = "item", True = "true", False = "false";
    internal const string FilteredView = "Captured filtered view", SelectedRows = "Captured selected rows", EntireResult = "Entire unfiltered result";
    internal const string EntireComparison = "Entire unfiltered comparison", FilteredComparison = "Captured filtered comparison";
    internal const string FileSize = "File size", UniqueFileSize = "Unique file size", OnDisk = "On disk — reported", Files = "Files";
    internal const string TraversalComplete = "Traversal complete under captured policy", PartialObservations = "PARTIAL OBSERVATIONS — not a complete inventory";
    internal const string CapturedScope = "Captured scope", ItemNumber = "Item ", AccountingGroup = "Accounting group";
    internal const string LocationTooLong = "[Displayed location exceeds the report bound; use the full inventory for raw names.]";
    internal const string IncomparableBases = "Incomparable bases", NotMeasured = "Not measured", NotApplicable = "Not applicable";
    internal const string UnmeasuredEvidence = "Unmeasured evidence remains; known values are subtotals. ";
    internal const string NamespaceIncomplete = "Namespace incomplete", ChargesElsewhere = "Charges elsewhere", FilterContext = "Filter context",
        AccountingReference = "Reference path statistics; not additional allocation", FileStatisticsNotApplicable = "Logical file statistics not applicable";
    internal const string FormulaNote = "Formula-leading display text is prefixed with an apostrophe.";
    internal const string NotObserved = "Not observed", Unknown = "Unknown", NewBaseline = "New / zero baseline";
    internal const string NoObservedMetadataChange = "No observed metadata change", PreviouslyUnknown = "Previously unknown", Attribution = "Attribution movement";
    internal const string AliasesFirst = " [first ", AliasesOf = " of ",
        AliasesShown = " displayed aliases; use the machine inventory for all raw names]", AliasesFit = " displayed aliases; use machine inventories for complete raw names]";
    internal const string ExplanationsOmitted = "Recorded identities and detailed source explanations omitted.";
}

/// <summary>
/// The rows of the report that a program reads, in English and with plain digits. <see cref="AnalysisHumanReport.WriteAsync"/> calls it
/// where texts are in English.
/// </summary>
internal static class AnalysisReportCsv
{
    internal static string Head() => Line(AnalysisReportTokens.Columns);

    internal static string Metadata(AnalysisReportHeader header, bool redact, LocalizedText notes) => Line([
        AnalysisReportTokens.Metadata, AnalysisReportTokens.FormatVersion, Scope(header.Scope), Metric(header.Metric),
        redact ? AnalysisReportTokens.CapturedScope : AnalysisHumanReport.Safe(header.ScopeLabel.ToString()), "", "",
        .. Amounts(header.Totals, header.Logical, header.HasUnmeasuredEvidence, header.HasUnmeasuredLogicalEvidence, boundary: false, logicalNotApplicable: false),
        Is(header.Coverage != NamespaceCoverage.CompleteUnderPolicy), Is(false), Is(false), .. Source(header, redact),
        notes + " " + AnalysisReportTokens.FormulaNote]);

    internal static string Item(AnalysisReportHeader header, AnalysisReportRow row, ulong number, bool redact)
    {
        bool boundary = AnalysisHumanReport.IsBoundary(row);
        string[] caveats = [row.NamespaceIncomplete ? AnalysisReportTokens.NamespaceIncomplete : "", row.HasChargesElsewhere ? AnalysisReportTokens.ChargesElsewhere : "",
            row.IsFilterContext ? AnalysisReportTokens.FilterContext : "", row.IsAccountingReference ? AnalysisReportTokens.AccountingReference : "",
            row.LogicalNotApplicable ? AnalysisReportTokens.FileStatisticsNotApplicable : Evidence(row.Logical.Missing, row.HasUnmeasuredLogicalEvidence)];
        return Line([
            AnalysisReportTokens.Item, AnalysisReportTokens.FormatVersion, Scope(header.Scope), Metric(header.Metric),
            redact ? AnalysisReportTokens.ItemNumber + number.ToString(CultureInfo.InvariantCulture)
                : row.GroupLabel is { } group ? AnalysisHumanReport.Safe(group.ToString()) : AnalysisNames.DisplayName(row.Path),
            redact ? "" : row.LocationTooLong ? AnalysisReportTokens.LocationTooLong : AnalysisHumanReport.Safe(row.DisplayLocation ?? ""),
            row.IsAccountingGroup ? AnalysisReportTokens.AccountingGroup : row.Path.Kind.ToString(),
            .. Amounts(row.Totals, row.Logical, row.HasUnmeasuredEvidence, row.HasUnmeasuredLogicalEvidence, boundary, row.LogicalNotApplicable),
            Is(row.NamespaceIncomplete), Is(row.HasChargesElsewhere), Is(row.IsFilterContext), .. Source(header, redact),
            string.Join("; ", caveats.Where(caveat => caveat.Length != 0))]);
    }

    internal static string ComparisonHead() => Line(AnalysisReportTokens.ComparisonColumns);

    internal static string ComparisonMetadata(AnalysisComparisonReportFacts facts, bool redact, LocalizedText notes) => Comparison(facts, redact, AnalysisReportTokens.Metadata, "", "", "",
        null, null, facts.NetChange, "", "", notes.ToString());

    internal static string ComparisonItem(AnalysisComparisonReportFacts facts, AnalysisComparisonReportRow row, bool redact) => Comparison(facts, redact, AnalysisReportTokens.Item, row.Change switch
        {
            AnalysisChange.NoObservedMetadataChange => AnalysisReportTokens.NoObservedMetadataChange, AnalysisChange.PreviouslyUnknown => AnalysisReportTokens.PreviouslyUnknown,
            AnalysisChange.Attribution => AnalysisReportTokens.Attribution, _ => row.Change.ToString()
        }, Paths(row.PreviousPaths, facts.Indexed), Paths(row.CurrentPaths, facts.Indexed), row.Previous, row.Current, row.Delta,
        row.Delta is null ? AnalysisReportTokens.Unknown : row.RelativePercent is { } percent ? AnalysisComparisonReportForm.Percent(percent) : AnalysisReportTokens.NewBaseline,
        row.Evidence.ToString(), redact ? AnalysisReportTokens.ExplanationsOmitted : AnalysisHumanReport.Safe(row.Explanation.ToString()));

    private static string Comparison(AnalysisComparisonReportFacts facts, bool redact, string kind, string change, string previousPaths, string currentPaths,
        AnalysisMeasurement? previous, AnalysisMeasurement? current, AnalysisDelta? delta, string relative, string evidence, string notes) => Line([
            kind, AnalysisReportTokens.FormatVersion, facts.Scope == AnalysisReportScope.EntireResult ? AnalysisReportTokens.EntireComparison : AnalysisReportTokens.FilteredComparison,
            Metric(facts.View.Metric), change, previousPaths, currentPaths, Value(previous), State(previous), Value(current), State(current),
            delta is { } difference ? AnalysisComparisonReportForm.Difference(difference) : AnalysisReportTokens.Unknown, relative, evidence,
            Interval(facts.Previous.Identity), Interval(facts.Current.Identity), Is(redact), Is(true), Digits(facts.Rows), notes]);
    /// <summary>The locations of one side in their cell; the notes of a location that is too long and of a list that is cut belong to the format.</summary>
    private static string Paths(AnalysisComparisonReportPaths paths, bool indexed) => string.Join("; ", paths.Shown.Select(path => path ?? AnalysisReportTokens.LocationTooLong)) + (!paths.IsCut ? "" :
        AnalysisReportTokens.AliasesFirst + Digits((ulong)paths.Shown.Length) + AnalysisReportTokens.AliasesOf + Digits(paths.Total) + (indexed ? AnalysisReportTokens.AliasesFit : AnalysisReportTokens.AliasesShown));
    private static string Value(AnalysisMeasurement? value) => value is { IsKnown: true } known ? Digits(known.Value!.Value) : "";
    private static string State(AnalysisMeasurement? value) => value is { } captured ? captured.State.ToString() : AnalysisReportTokens.NotObserved;
    private static string Interval(SessionIdentity identity) => AnalysisComparisonReportForm.Stamp(identity.StartedUtc) + " – " + AnalysisComparisonReportForm.Stamp(identity.ObservedUtc);

    private static string Line(IEnumerable<string> cells) => string.Join(',', cells.Select(AnalysisHumanReport.CsvCell));
    private static string Is(bool value) => value ? AnalysisReportTokens.True : AnalysisReportTokens.False;
    internal static string Digits(UInt128 value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Metric(AnalysisMetric metric) => metric switch
    {
        AnalysisMetric.FileSize => AnalysisReportTokens.FileSize, AnalysisMetric.UniqueFileSize => AnalysisReportTokens.UniqueFileSize,
        AnalysisMetric.OnDisk => AnalysisReportTokens.OnDisk, _ => AnalysisReportTokens.Files
    };
    /// <summary>How many measurements are missing, by the names of the states.</summary>
    internal static string States(ImmutableDictionary<MeasurementState, ulong> states, string separator) =>
        string.Join(separator, states.OrderBy(pair => pair.Key).Select(pair => pair.Key + ": " + Digits(pair.Value)));

    private static string Scope(AnalysisReportScope scope) => scope switch
    {
        AnalysisReportScope.FilteredView => AnalysisReportTokens.FilteredView, AnalysisReportScope.SelectedRows => AnalysisReportTokens.SelectedRows,
        _ => AnalysisReportTokens.EntireResult
    };
    private static string Evidence(ImmutableDictionary<MeasurementState, ulong> states, bool unknown) =>
        (unknown ? AnalysisReportTokens.UnmeasuredEvidence : "") + States(AnalysisHumanReport.Supported(states), "; ");
    private static IEnumerable<string> Amounts(AnalysisTotals totals, AnalysisLogicalTotals logical, bool activeUnknown, bool logicalUnknown,
        bool boundary, bool logicalNotApplicable) =>
    [
        boundary ? "" : totals.CompatibleBasis ? Digits(totals.Known) : AnalysisReportTokens.IncomparableBases,
        boundary ? "" : totals.CompatibleBasis ? Digits(totals.IdentityUnverified) : AnalysisReportTokens.IncomparableBases,
        boundary ? AnalysisReportTokens.NotMeasured : Evidence(totals.Missing, activeUnknown), Is(totals.CompatibleBasis),
        logicalNotApplicable || boundary ? "" : Digits(logical.KnownBytes),
        logicalNotApplicable ? AnalysisReportTokens.NotApplicable : boundary ? AnalysisReportTokens.NotMeasured : Evidence(logical.Missing, logicalUnknown),
        logicalNotApplicable || boundary ? "" : Digits(logical.Files)
    ];
    private static IEnumerable<string> Source(AnalysisReportHeader header, bool redact) =>
    [
        header.Coverage == NamespaceCoverage.CompleteUnderPolicy ? AnalysisReportTokens.TraversalComplete : AnalysisReportTokens.PartialObservations,
        AnalysisHumanReport.Stamp(header.StartedUtc) + " – " + AnalysisHumanReport.Stamp(header.ObservedUtc), Is(redact), Is(true), Digits(header.Rows)
    ];
}
