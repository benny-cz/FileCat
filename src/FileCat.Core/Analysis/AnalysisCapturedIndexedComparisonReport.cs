using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Threading;

namespace FileCat.Core.Analysis;

internal sealed partial class AnalysisIndexedComparison
{
    internal Task<AnalysisCapturedIndexedComparisonReport> CaptureReportAsync(AnalysisComparisonView view, AnalysisReportFormat format,
        Query? applied = null, bool entire = false, CancellationToken cancellation = default) =>
        AnalysisCapturedIndexedComparisonReport.CreateAsync(this, _io, _devices, view, format, applied, entire, cancellation);
}

/// <summary>Paged immutable accounting rows; neither aliases nor complete comparison inputs become arrays.</summary>
internal sealed class AnalysisCapturedIndexedComparisonReport : AnalysisCapturedOutput
{
    private readonly AnalysisIndexedComparison _summary;
    private AnalysisIndexedComparison.ReadLease? _reader;
    private AnalysisIndexedComparison.Query? _query;
    private readonly AnalysisDatasetDescriptor _previous, _current;
    private long _reservation;
    internal AnalysisComparisonView View { get; }
    internal AnalysisReportFormat Format { get; }
    internal AnalysisReportScope Scope { get; }
    internal ulong MatchingRows { get; }
    internal ulong Rows { get; }
    internal bool DetailLimited => Rows != MatchingRows;
    internal AnalysisTaint Taint { get; }

    private AnalysisCapturedIndexedComparisonReport(AnalysisIndexedComparison summary, DeviceIoScheduler io, AnalysisIoDevices devices,
        AnalysisIndexedComparison.ReadLease? reader, AnalysisIndexedComparison.Query? query, AnalysisComparisonView view,
        AnalysisReportFormat format, bool entire, long reservation) : base(io, devices)
    {
        _summary = summary; _reader = reader; _query = query; View = view; Format = format; Taint = summary.Taint;
        Scope = entire ? AnalysisReportScope.EntireResult : AnalysisReportScope.FilteredView;
        _previous = query?.Descriptor(true) ?? reader!.Descriptor(true); _current = query?.Descriptor(false) ?? reader!.Descriptor(false);
        MatchingRows = query?.Count ?? summary.Count; Rows = format == AnalysisReportFormat.Csv ? MatchingRows : Math.Min(MatchingRows, (ulong)AnalysisLimits.ChartLeaves);
        _reservation = reservation;
    }
    internal static async Task<AnalysisCapturedIndexedComparisonReport> CreateAsync(AnalysisIndexedComparison comparison, DeviceIoScheduler io,
        AnalysisIoDevices devices, AnalysisComparisonView view, AnalysisReportFormat format, AnalysisIndexedComparison.Query? applied,
        bool entire, CancellationToken cancellation)
    {
        AnalysisComparisonView.Validate(view);
        if (!Enum.IsDefined(format) || comparison.Metric != view.Metric) throw Fault.New<ArgumentException>(AnalysisMsg.ChooseAppliedComparisonMetricSupportedReportText);
        if (applied is not null && (!applied.BelongsTo(comparison) || !SameSelection(applied.View, view)))
            throw Fault.New<InvalidOperationException>(AnalysisMsg.ReportMustRetainExactAppliedComparisonText);
        if (entire) view = view with { Cohort = AnalysisComparisonCohort.All, Query = "", ShowUnknown = false, QuerySide = AnalysisComparisonSide.CurrentOrPrevious };
        AnalysisIndexedComparison.ReadLease? reader = null; AnalysisIndexedComparison.Query? query = null; long reservation = 0;
        try
        {
            cancellation.ThrowIfCancellationRequested(); AnalysisInventoryFormat.Reserve(8L * 1024 * 1024, ref reservation);
            if (!entire && applied is not null) query = await applied.RetainAsync(cancellation).ConfigureAwait(false);
            else if (!string.IsNullOrWhiteSpace(view.Query) || view.Cohort != AnalysisComparisonCohort.All || view.Order != AnalysisComparisonOrder.AbsoluteDifference || view.QuerySide != AnalysisComparisonSide.CurrentOrPrevious || view.ShowUnknown)
                query = await comparison.QueryAsync(view, cancellation: cancellation).ConfigureAwait(false);
            else reader = comparison.Retain();
            cancellation.ThrowIfCancellationRequested();
            var result = new AnalysisCapturedIndexedComparisonReport(comparison, io, devices, reader, query, view, format, entire, reservation);
            reader = null; query = null; reservation = 0; return result;
        }
        finally
        {
            try { await AnalysisIndexedComparison.CloseAsync(query, reader).ConfigureAwait(false); }
            finally { AnalysisInventoryFormat.Release(reservation); }
        }
    }
    private static bool SameSelection(AnalysisComparisonView a, AnalysisComparisonView b) =>
        (a.Metric, a.Cohort, a.Order, a.Query, a.QuerySide, a.CaseSensitive, a.ShowUnknown) ==
        (b.Metric, b.Cohort, b.Order, b.Query, b.QuerySide, b.CaseSensitive, b.ShowUnknown);
    protected override Task<AnalysisExportReceipt> ExportCoreAsync(string name, AnalysisIoDevices devices,
        Func<AnalysisExportDestination> createDestination, bool redactPaths, CancellationToken cancellation)
    {
        // l10n: technical (extensions of file names)
        string extension = Format switch { AnalysisReportFormat.Markdown => ".md", AnalysisReportFormat.Html => ".html", _ => ".csv" };
        AnalysisExportDestination.ValidateName(name);
        if (!name.EndsWith(extension, StringComparison.Ordinal)) throw Fault.New<ArgumentException>(AnalysisMsg.ComparisonReportFormatFilenameExtensionDifferText);
        return AnalysisInventoryFormat.ExportNewAsync(Io, devices, name, createDestination,
            (sink, token) => AnalysisInventoryFormat.WritePreparedPipeAsync(sink, Io, devices,
                (stream, stop) => WriteAsync(stream, redactPaths, stop), token), cancellation);
    }
    private Task<AnalysisDatasetPage<AnalysisIndexedComparisonRow>> PageAsync(ulong offset, CancellationToken cancellation) =>
        _query is not null ? _query.ReadAsync(offset, cancellation: cancellation) : _reader!.ReadAsync(offset, cancellation: cancellation);
    private Task<AnalysisDatasetPage<AnalysisPathMetadata>> MembersAsync(bool previous, ulong entity, ulong offset, CancellationToken cancellation) =>
        _query is not null ? _query.ReadMembersAsync(previous, entity, offset, 1, cancellation) : _reader!.ReadMembersAsync(previous, entity, offset, 1, cancellation);
    private Task<AnalysisPathMetadata> PathAsync(bool previous, ulong path, CancellationToken cancellation) =>
        _query is not null ? _query.ReadPathAsync(previous, path, cancellation) : _reader!.ReadPathAsync(previous, path, cancellation);

    private Task WriteAsync(Stream output, bool redact, CancellationToken cancellation) => AnalysisComparisonReportForm.WriteAsync(output, new(Scope, View, _summary.Compatibility,
        new(_previous.Identity, _previous.Coverage, _previous.Freshness, _summary.PreviousTotals), new(_current.Identity, _current.Coverage, _current.Freshness, _summary.CurrentTotals),
        _summary.NetChange, Rows, MatchingRows, Taint, Indexed: true), ReportRowsAsync(redact, cancellation), Format, redact, cancellation);
    private async IAsyncEnumerable<AnalysisComparisonReportRow> ReportRowsAsync(bool redact, [EnumeratorCancellation] CancellationToken cancellation)
    {
        var before = redact ? null : new AnalysisReportLineage(_previous, (path, token) => PathAsync(true, path, token));
        var now = redact ? null : new AnalysisReportLineage(_current, (path, token) => PathAsync(false, path, token));
        ulong written = 0;
        while (written < Rows)
        {
            cancellation.ThrowIfCancellationRequested(); var page = await PageAsync(written, cancellation).ConfigureAwait(false);
            if (page.Rows.Length == 0 || page.Total != MatchingRows) throw Fault.New<InvalidDataException>(AnalysisMsg.CapturedComparisonReportPageDidNotText);
            foreach (var row in page.Rows)
            {
                if (written == Rows) break; cancellation.ThrowIfCancellationRequested();
                yield return new(row.Change, await PathsAsync(row.Previous, true, before, cancellation).ConfigureAwait(false), await PathsAsync(row.Current, false, now, cancellation).ConfigureAwait(false),
                    row.Previous?.Value, row.Current?.Value, row.Delta, row.RelativePercent, row.Evidence, row.Explanation);
                written++;
            }
        }
    }
    private async Task<AnalysisComparisonReportPaths> PathsAsync(AnalysisComparisonAccountingEntity? entity, bool previous, AnalysisReportLineage? lineage, CancellationToken cancellation)
    {
        if (entity is null || lineage is null) return AnalysisComparisonReportPaths.None;
        const int limit = 16 * 1024; var shown = ImmutableArray.CreateBuilder<string?>(); int length = 0;
        while ((ulong)shown.Count < entity.ObservedPaths && shown.Count < 32)
        {
            var page = await MembersAsync(previous, entity.Id, (ulong)shown.Count, cancellation).ConfigureAwait(false);
            if (page.Total != entity.ObservedPaths || page.Rows.Length != 1) throw Fault.New<InvalidDataException>(AnalysisMsg.CapturedComparisonAliasesChangedText);
            string? path = await lineage.ResolveAsync(page.Rows[0], cancellation).ConfigureAwait(false) is { } location ? AnalysisHumanReport.Safe(location) : null;
            int added = (path ?? AnalysisReportTokens.LocationTooLong).Length;
            if (added + 2 > limit - length) break;
            length += added + (shown.Count == 0 ? 0 : 2); shown.Add(path);
        }
        return new(shown.ToImmutable(), entity.ObservedPaths);
    }
    protected override async ValueTask ReleaseAsync()
    {
        var query = _query; var reader = _reader; _query = null; _reader = null;
        try { await AnalysisIndexedComparison.CloseAsync(query, reader).ConfigureAwait(false); }
        finally { AnalysisInventoryFormat.Release(Interlocked.Exchange(ref _reservation, 0)); }
    }
}
