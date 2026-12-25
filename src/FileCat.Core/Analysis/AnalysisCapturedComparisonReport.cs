using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Threading;

namespace FileCat.Core.Analysis;

/// <summary>Independent captured accounting rows and both immutable inputs, with no source or operation authority.</summary>
public sealed class AnalysisCapturedComparisonReport : AnalysisCapturedOutput
{
    private AnalysisSnapshotLease? _previous, _current;
    private AnalysisComparisonResult.ReadLease? _owner;
    private ImmutableArray<AnalysisComparisonRow> _rows;
    private long _reservation;
    private readonly AnalysisComparisonResult _summary;
    public AnalysisComparisonView View { get; }
    public AnalysisReportFormat Format { get; }
    public AnalysisReportScope Scope { get; }
    public int Rows => _rows.Length;
    public int MatchingRows { get; }
    public bool DetailLimited => Rows != MatchingRows;

    private AnalysisCapturedComparisonReport(DeviceIoScheduler io, AnalysisSnapshotLease previous, AnalysisSnapshotLease current,
        AnalysisComparisonResult.ReadLease owner, AnalysisComparisonResult summary, ImmutableArray<AnalysisComparisonRow> rows,
        AnalysisComparisonView view, AnalysisReportFormat format, bool entire, int matching, long reservation) : base(io, null)
    {
        _previous = previous; _current = current; _owner = owner; _summary = summary; _rows = rows; View = view; Format = format;
        Scope = entire ? AnalysisReportScope.EntireResult : AnalysisReportScope.FilteredView; MatchingRows = matching; _reservation = reservation;
    }

    public static async Task<AnalysisCapturedComparisonReport> CaptureAsync(DeviceIoScheduler io, AnalysisSnapshotLease previous,
        AnalysisSnapshotLease current, AnalysisComparisonResult comparison, AnalysisComparisonView view, AnalysisReportFormat format,
        bool entire = false, CancellationToken cancellation = default,
        IReadOnlyDictionary<string, string>? previousRootDisplayIds = null, IReadOnlyDictionary<string, string>? currentRootDisplayIds = null)
    {
        ArgumentNullException.ThrowIfNull(io); ArgumentNullException.ThrowIfNull(previous); ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(comparison); AnalysisComparisonView.Validate(view);
        if (!Enum.IsDefined(format) || comparison.Metric != view.Metric) throw Fault.New<ArgumentException>(AnalysisMsg.ChooseAppliedComparisonMetricSupportedReportText);
        AnalysisSnapshotLease? before = null, now = null; AnalysisComparisonResult.ReadLease? rows = null; long reservation = 0;
        try
        {
            before = previous.Retain(); now = current.Retain(); rows = comparison.Retain();
            if (rows.Identity(true) != before.Snapshot.Identity || rows.Identity(false) != now.Snapshot.Identity)
                throw Fault.New<InvalidOperationException>(AnalysisMsg.ComparisonReportInputsMustMatchCapturedText);
            AnalysisInventoryFormat.Reserve(checked(256 * 1024L + rows.Rows.Length * 32L), ref reservation);
            if (entire) view = view with { Cohort = AnalysisComparisonCohort.All, Query = "", ShowUnknown = false };
            var oldSnapshot = before.Snapshot; var currentSnapshot = now.Snapshot; var held = rows;
            var captured = await Task.Run(() =>
            {
                using var queryLease = string.IsNullOrWhiteSpace(view.Query) ? null : held.Retain();
                using var query = queryLease is null ? null : AnalysisComparisonQuery.Apply(oldSnapshot, currentSnapshot,
                    view.Metric, queryLease, view.Query, view.CaseSensitive, view.QuerySide, cancellation, previousRootDisplayIds, currentRootDisplayIds);
                IEnumerable<AnalysisComparisonRow> selected = query is null ? held.Rows : view.ShowUnknown ? query.Unknown : query.Matches;
                var matching = AnalysisComparisonProjection.Apply(selected, view.Cohort, view.Order).Select(row =>
                { cancellation.ThrowIfCancellationRequested(); return row; }).ToImmutableArray();
                return (Rows: format == AnalysisReportFormat.Csv ? matching : matching.Take(AnalysisLimits.ChartLeaves).ToImmutableArray(), Count: matching.Length);
            }, CancellationToken.None).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            var result = new AnalysisCapturedComparisonReport(io, before, now, rows, comparison, captured.Rows, view, format, entire, captured.Count, reservation);
            before = now = null; rows = null; reservation = 0; return result;
        }
        finally { try { rows?.Dispose(); } finally { try { before?.Dispose(); } finally { now?.Dispose(); AnalysisInventoryFormat.Release(reservation); } } }
    }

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

    private Task WriteAsync(Stream output, bool redact, CancellationToken cancellation)
    {
        var previous = _previous!.Snapshot; var current = _current!.Snapshot;
        return AnalysisComparisonReportForm.WriteAsync(output, new(Scope, View, _summary.Compatibility,
            new(previous.Identity, previous.Coverage, previous.Freshness, _summary.PreviousTotals), new(current.Identity, current.Coverage, current.Freshness, _summary.CurrentTotals),
            _summary.NetChange, (ulong)Rows, (ulong)MatchingRows, _owner!.Taint, Indexed: false), ReportRowsAsync(redact, cancellation), Format, redact, cancellation);
    }
    private async IAsyncEnumerable<AnalysisComparisonReportRow> ReportRowsAsync(bool redact, [EnumeratorCancellation] CancellationToken cancellation)
    {
        await Task.CompletedTask;
        foreach (var row in _rows)
        {
            cancellation.ThrowIfCancellationRequested();
            yield return new(row.Change, Paths(row.Previous, redact), Paths(row.Current, redact), row.Previous?.Value, row.Current?.Value, row.Delta, row.RelativePercent, row.Evidence, row.Explanation);
        }
    }
    private static AnalysisComparisonReportPaths Paths(AnalysisComparisonEntity? entity, bool redact) => redact || entity is null ? AnalysisComparisonReportPaths.None
        : new([.. entity.Paths.Take(32).Select(AnalysisHumanReport.Safe)], (ulong)entity.Paths.Length);
    protected override ValueTask ReleaseAsync()
    {
        var failures = new List<Exception>();
        try { _owner?.Dispose(); } catch (Exception error) { failures.Add(error); }
        try { _previous?.Dispose(); } catch (Exception error) { failures.Add(error); }
        try { _current?.Dispose(); } catch (Exception error) { failures.Add(error); }
        _rows = []; _previous = _current = null; _owner = null; AnalysisInventoryFormat.Release(Interlocked.Exchange(ref _reservation, 0));
        if (failures.Count != 0) throw AnalysisCloseUnconfirmedException.From(new AggregateException(failures));
        return ValueTask.CompletedTask;
    }
}
