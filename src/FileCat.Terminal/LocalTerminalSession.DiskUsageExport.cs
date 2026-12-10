using FileCat.Core.Analysis;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Platform.Windows;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private sealed class UsageExportScreen(AnalysisSnapshotLease revision, AnalysisTree tree, string scope, string scopePath)
    {
        internal readonly AnalysisSnapshotLease Revision = revision;
        internal readonly AnalysisTree Tree = tree;
        internal readonly string Scope = scope;
        internal readonly string ScopePath = scopePath;
        internal readonly CancellationTokenSource Stop = new();
        internal string? OutputPath;
        internal AnalysisReportFormat Format;
        internal bool RedactPaths;
        internal bool Started;
        /// <summary>An output path check runs: Y's submit waits for it, and no question opens over it (review round 5, #1).</summary>
        internal bool Checking;
        internal string? Problem;
    }

    private UsageExportScreen? _usageExport;
    private Task? _usageExportTask;

    private void OpenDiskUsageExport(UsageRun run)
    {
        // A kept analysis released its scan to free memory for the next (I-05); the export needs the scan's own snapshot.
        if (run.Released)
        { _status = "This kept analysis no longer holds its scan; R reads it again to export it."; return; }
        if (!run.Finished || run.Session is not { } session)
        { _status = "Wait for the captured table before exporting; C can stop a long scan."; return; }
        if (run.Tree is not { } tree)
        {
            run.ExportWhenReady = true;
            RebuildUsage(run);
            _status = "Preparing the final captured table for review" + TerminalGlyphs.Ellipsis;
            return;
        }
        AnalysisSnapshotLease? revision = null;
        try
        {
            revision = session.AcquireSnapshot();
            if (!ReferenceEquals(revision.Snapshot, tree.Snapshot))
            {
                revision.Dispose();
                run.ExportWhenReady = true;
                RebuildUsage(run);
                _status = "Preparing the final captured table for review" + TerminalGlyphs.Ellipsis;
                return;
            }
            string scope = run.Scope == AnalysisTree.RootKey ? UsageTop(tree) : run.Scope;
            string scopePath = tree.Items.TryGetValue(scope, out var item) && item.NodeId is { } id
                ? UsagePath(run, tree, id) ?? run.Root : run.Root;
            var screen = new UsageExportScreen(revision, tree, scope, scopePath);
            revision = null;
            _usageExport = screen;
            // L-27: the default name's time is the local clock's, as on the panels' timestamps.
            string name = "filecat-usage-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".md";
            // The report goes to TARGET when its path is allowed, else beside the analysis. The refusal stats every folder
            // on the path, so it is read off the loop (review round 2, #3): the analyzed folder is offered until it answers,
            // and TARGET then, unless the field was edited meanwhile.
            string initial = Path.Join(run.Root, name);
            _field.Set(initial);
            screen.Problem = null;
            _detailOffset = 0;
            _page = Page.DiskUsageExportPath;
            if (Target.Location is { IsFileSystem: true } target)
            {
                var paths = _paths;
                CheckOffLoop(target.Path, () => paths.Refusal(target.Path) is null,
                    () => ReferenceEquals(_usageExport, screen) && _page == Page.DiskUsageExportPath && FieldText == initial,
                    allowed => { if (allowed) _field.Set(Path.Join(target.Path, name)); }, late: _ => { });
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        { revision?.Dispose(); _status = "The captured report could not be opened: " + TerminalText.Reason(ex); }
    }

    private void DiskUsageExportKey(KeyChord key, string? text)
    {
        if (_usageExport is not { } screen) { _page = Page.DiskUsage; return; }
        if (_page == Page.DiskUsageExportPath)
        {
            if (key == new KeyChord("Escape", KeyMods.None)) { CloseDiskUsageExport(); return; }
            if (key == new KeyChord("Enter", KeyMods.None))
            {
                string typed = FieldText;
                screen.Problem = ValidateUsageExportPath(typed, out var format);
                if (screen.Problem is not null) return;
                CheckUsageExportPath(screen, typed, () => _page == Page.DiskUsageExportPath && FieldText == typed, () =>
                {
                    screen.OutputPath = typed;
                    screen.Format = format;
                    _detailOffset = 0;
                    _page = Page.DiskUsageExportReview;
                    // L-27: the review submits with Enter, the key that opened it, so its Enter asks first (C-01): a held
                    // Enter never writes the report unasked.
                    AskFirst(Page.DiskUsageExportReview);
                });
                return;
            }
            if (Edit(key, text)) screen.Problem = null;
            return;
        }
        if (_page == Page.DiskUsageExportReview)
        {
            if (key == new KeyChord("Escape", KeyMods.None))
            { _field.Set(screen.OutputPath!); screen.Problem = null; _page = Page.DiskUsageExportPath; return; }
            if (key.Mods != KeyMods.None) return;
            if (key.Key == "R") { screen.RedactPaths = !screen.RedactPaths; _detailOffset = 0; return; }
            if (key.Key == "Down") { _detailOffset++; return; }
            if (key.Key == "Up") { _detailOffset = Math.Max(0, _detailOffset - 1); return; }
            if (key.Key == "PageDown") { _detailOffset += Math.Max(1, _height - 10); return; }
            if (key.Key == "PageUp") { _detailOffset = Math.Max(0, _detailOffset - Math.Max(1, _height - 10)); return; }
            // L-27: Enter writes the report, as Enter confirms the other terminal reviews.
            if (key.Key != "Enter") return;
            // Enter's submit already waits for its check: a second Enter starts nothing.
            if (screen.Checking) return;
            if (!CanAccept) { _sizeBlockedApproval = true; return; }
            if (_exitWhenIdle || _foregroundLost) { screen.Problem = "The session is closing; no report was submitted."; return; }
            screen.Problem = ValidateUsageExportPath(screen.OutputPath!, out var format);
            if (screen.Problem is not null || format != screen.Format) return;
            // Bound to the review as Enter saw it: R (redaction) meanwhile is another report (review round 4, the general rule).
            bool redact = screen.RedactPaths;
            string output = screen.OutputPath!;
            CheckUsageExportPath(screen, screen.OutputPath!, () => _page == Page.DiskUsageExportReview && !screen.Started &&
                screen.RedactPaths == redact && screen.OutputPath == output, () =>
            {
                if (_exitWhenIdle || _foregroundLost) { screen.Problem = "The session is closing; no report was submitted."; return; }
                screen.Started = true;
                _detailOffset = 0;
                _page = Page.DiskUsageExporting;
                _usageExportTask = Task.Run(() => ExportDiskUsageAsync(screen));
            });
            return;
        }
        if (_page == Page.DiskUsageExporting && key.Mods == KeyMods.None && key.Key is "C" or "Escape")
        { CancelDiskUsageExport(screen); screen.Problem = "Canceling the report; waiting for its private output to close" + TerminalGlyphs.Ellipsis; }
    }

    private string? ValidateUsageExportPath(string path, out AnalysisReportFormat format)
    {
        format = AnalysisReportFormat.Markdown;
        try
        {
            if (!Path.IsPathFullyQualified(path)) return "Enter an absolute local output path.";
            string? folder = Path.GetDirectoryName(path);
            string name = Path.GetFileName(path);
            if (folder is null || name.Length == 0) return "Enter a complete filename under an existing folder.";
            AnalysisExportDestination.ValidateFolder(folder);
            AnalysisExportDestination.ValidateName(name);
            // L-27: the extension in any letter case, and .htm as well as .html.
            format = AnalysisExportDestination.ReportFormatOf(name) ?? throw new ArgumentException("Use .md, .html, .htm or .csv for this report.");
            if (new[] { _paths.Journals, _paths.Scratch, _paths.HexRecoveryDirectory }
                .Any(protectedPath => PathUtil.IsSameOrUnder(path, protectedPath)) ||
                _paths.WorkingSetsFile is { } sets && PathUtil.SafetyComparer.Equals(path, sets))
                return "Choose an ordinary output folder outside FileCat's private state.";
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or PathTooLongException)
        { return TerminalText.Reason(ex); }
    }

    /// <summary>
    /// The output path's checks that stat it (its refusal, its folder), read off the loop (review round 2, #3); the step
    /// <paramref name="then"/> goes on when they pass and <paramref name="current"/> still holds.
    /// </summary>
    private void CheckUsageExportPath(UsageExportScreen screen, string path, Func<bool> current, Action then)
    {
        var paths = _paths;
        string checking = "Checking the output folder" + TerminalGlyphs.Ellipsis;
        screen.Problem = checking;
        screen.Checking = true;
        CheckOffLoop(path, () =>
            {
                if (paths.Refusal(path) is { } refusal)
                    return OperatingSystem.IsMacOS() && path.StartsWith("/tmp/", StringComparison.Ordinal)
                        ? "/tmp is a link here. Use /private/tmp instead."
                        : refusal;
                return Directory.Exists(Path.GetDirectoryName(path)) ? null : "The output folder does not exist or cannot be read.";
            },
            () => ReferenceEquals(_usageExport, screen) && current(),
            problem =>
            {
                screen.Checking = false;
                screen.Problem = problem;
                if (problem is null) then();
            },
            late: _ => { screen.Checking = false; screen.Problem = "The output folder did not answer; nothing was written."; },
            dropped: () =>
            {
                screen.Checking = false;
                if (screen.Problem == checking) screen.Problem = "Nothing was written: the review changed while the output folder was checked.";
            });
    }

    private async Task ExportDiskUsageAsync(UsageExportScreen screen)
    {
        string path = screen.OutputPath!;
        string folder = Path.GetDirectoryName(path)!;
        string name = Path.GetFileName(path);
        string message;
        bool success = false;
        try
        {
            await using var report = await AnalysisCapturedMemoryReport.CaptureAsync(screen.Revision, screen.Tree, _io,
                screen.Format, AnalysisReportScope.FilteredView, screen.Scope, cancellation: screen.Stop.Token).ConfigureAwait(false);
            var devices = new AnalysisIoDevices(PathUtil.GetDeviceKey(folder), PathUtil.GetDeviceKey(_paths.Scratch));
            var receipt = await report.ExportNewAsync(name, devices, () =>
            {
                screen.Stop.Token.ThrowIfCancellationRequested();
                string? refusal = ValidateUsageExportPath(path, out var actualFormat);
                if (refusal is not null || actualFormat != screen.Format)
                    throw new IOException(refusal ?? "The reviewed report format changed.");
                return OperatingSystem.IsWindows()
                    ? WindowsAnalysisPrivateDirectory.OpenExportDestination(folder)
                    : UnixAnalysisPrivateDirectory.OpenExportDestination(folder,
                        OperatingSystem.IsMacOS() ? () => new UnixAnalysisPrivateDirectory(Path.GetDirectoryName(_paths.Scratch)!, Path.GetFileName(_paths.Scratch)) : null);
            }, screen.RedactPaths, screen.Stop.Token).ConfigureAwait(false);
            success = true;
            message = "Wrote " + TerminalText.Bytes(receipt.Bytes) + " report " + TerminalText.NameEvidence(name) +
                " in " + TerminalText.PathEvidence(folder) + ". Existing names were never replaced.";
        }
        catch (OperationCanceledException) { message = "Report canceled; no successful output is claimed. Inspect the chosen folder before retrying."; }
        catch (AnalysisExportUncertainException ex) { message = "Report publication is uncertain: " + TerminalText.Evidence(TerminalText.Reason(ex)) + " Inspect the chosen folder before retrying."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or AggregateException or OverflowException or FormatException)
        { message = "Report was not confirmed: " + TerminalText.Evidence(TerminalText.Reason(ex)); }
        finally
        {
            screen.Revision.Dispose();
            screen.Stop.Dispose();
        }
        _owner.TryPost(() =>
        {
            if (_disposed || !ReferenceEquals(_usageExport, screen)) return;
            _usageExport = null;
            Become(Page.DiskUsageExporting, Page.DiskUsage);
            // Every branch's message is evidence already: the name and folder, or the escaped reason (H-17).
            StatusEvidence(message);
            if (success)
                foreach (var tab in AllTabs)
                    if (tab.Listing.Location is { IsFileSystem: true } location && PathUtil.SafetyComparer.Equals(location.Path, folder))
                        RefreshWhenShown(tab.Listing);
            Changed?.Invoke();
        });
    }

    private void CloseDiskUsageExport()
    {
        DropDiskUsageExport();
        Become(page => page is Page.DiskUsageExportPath or Page.DiskUsageExportReview, Page.DiskUsage);
    }

    /// <summary>An export not started yet is dropped with what it holds; one being written goes on.</summary>
    private void DropDiskUsageExport()
    {
        if (_usageExport is { Started: false } screen)
        { _usageExport = null; screen.Revision.Dispose(); screen.Stop.Dispose(); }
    }

    private void DrainDiskUsageExport()
    {
        if (_usageExport is { } screen) CancelDiskUsageExport(screen);
        _usageExportTask?.GetAwaiter().GetResult();
        _usageExportTask = null;
        CloseDiskUsageExport();
    }

    private static void CancelDiskUsageExport(UsageExportScreen screen)
    {
        try { screen.Stop.Cancel(); }
        catch (ObjectDisposedException) { } // The export may have closed just before its owner-loop completion posts.
    }

    private void DrawDiskUsageExport(TerminalFrame frame)
    {
        if (_usageExport is not { } screen) return;
        frame.Put(0, 0, "=^.^=  DISK USAGE / EXPORT", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "CAPTURED  " + TerminalText.PathEvidence(screen.ScopePath), limit: _width, tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        if (_page == Page.DiskUsageExportPath)
        {
            DrawDetails(frame, [("Choose a new absolute output path. The extension selects Markdown, HTML or CSV.", FrameTone.Default),
                ("Suggested folder: the target panel when it is local.", FrameTone.Muted)], 4, 7);
            PutField(frame, 8, "Output > ");
            DrawDetails(frame, [("Uses this captured view and measure, including incomplete coverage.", FrameTone.Muted),
                ("No existing name is replaced. The next screen reviews the exact choice.", FrameTone.Muted)], 10, _height - 3);
            if (screen.Problem is { } pathProblem) frame.Put(_height - 3, 0, TerminalText.Evidence(pathProblem), limit: _width, tone: FrameTone.Warning);
            frame.Put(_height - 1, 0, "Enter Review   Esc Back   Ctrl+U Clear path", tone: FrameTone.Accent);
            return;
        }
        if (_page == Page.DiskUsageExporting)
        {
            DrawDetails(frame, [screen.Problem ?? "Capturing rows and writing private, unpublished output…",
                "Destination  " + TerminalText.PathEvidence(screen.OutputPath!)], 4, _height - 2);
            frame.Put(_height - 1, 0, "C or Esc Cancel and wait for private output to close", tone: FrameTone.Accent);
            return;
        }
        var snapshot = screen.Revision.Snapshot;
        var paragraphs = new (string, FrameTone)[]
        {
            ("Scope        " + TerminalText.PathEvidence(screen.ScopePath), FrameTone.Target),
            ("Measure      " + MetricName(screen.Tree.Metric), FrameTone.Default),
            ("Captured     " + snapshot.Identity.ObservedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture) +
                "  coverage: " + CoverageName(snapshot.Coverage) + "  freshness: " + FreshnessName(snapshot.Freshness), snapshot.Coverage == NamespaceCoverage.CompleteUnderPolicy ? FrameTone.Muted : FrameTone.Warning),
            ("Issues       " + snapshot.Issues.Length.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) +
                " recorded; the report retains captured unknown values", FrameTone.Muted),
            ("Format       " + ReportFormatName(screen.Format) + "  current folder view", FrameTone.Default),
            ("Source paths " + (screen.RedactPaths ? "redacted from output" : "included in output") + "  (R changes this)", FrameTone.Default),
            ("Destination  " + TerminalText.PathEvidence(screen.OutputPath!), FrameTone.Target),
            ("Publication  Private staging, then create-new. Existing files are kept; output may be refused if the folder or name changes.", FrameTone.Warning),
        };
        DrawDetails(frame, paragraphs, 4, _height - 3);
        if (screen.Problem is { } problem) frame.Put(_height - 3, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        // L-27: the scroll keys are named only when the review is longer than its rows.
        if (paragraphs.Sum(paragraph => TerminalText.WordWrap(paragraph.Item1, Math.Max(1, _width - 1)).Count()) > _height - 3 - 4)
            frame.Put(_height - 2, 0, "Up/Down, PgUp/PgDn scroll the full review.", tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Enter Export   R Redact paths   Esc Edit output", tone: FrameTone.Accent);
    }

    private static string ReportFormatName(AnalysisReportFormat format) => format switch
    {
        AnalysisReportFormat.Markdown => "Markdown",
        AnalysisReportFormat.Html => "HTML",
        _ => "CSV",
    };

    private static string CoverageName(NamespaceCoverage coverage) => coverage switch
    {
        NamespaceCoverage.CompleteUnderPolicy => "complete under scan policy",
        NamespaceCoverage.Partial => "partial",
        _ => "unknown",
    };

    private static string FreshnessName(AnalysisFreshness freshness) => freshness switch
    {
        AnalysisFreshness.Observed => "observed",
        AnalysisFreshness.PossiblyStale => "possibly stale",
        AnalysisFreshness.SourceUnavailable => "source unavailable",
        _ => "identity changed",
    };
}
