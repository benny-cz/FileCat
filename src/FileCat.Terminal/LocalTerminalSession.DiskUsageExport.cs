using FileCat.Core.Analysis;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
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
        internal LocalizedText? Problem;
    }

    private UsageExportScreen? _usageExport;
    private Task? _usageExportTask;

    private void OpenDiskUsageExport(UsageRun run)
    {
        // A kept analysis released its scan to free memory for the next (I-05); the export needs the scan's own snapshot.
        if (run.Released)
        { _status = DiskUsageMsg.ThisKeptAnalysisNoLongerHoldsText(); return; }
        if (!run.Finished || run.Session is not { } session)
        { _status = DiskUsageMsg.WaitCapturedTableBeforeExportingCText(); return; }
        if (run.Tree is not { } tree)
        {
            run.ExportWhenReady = true;
            RebuildUsage(run);
            _status = DiskUsageMsg.PreparingCapturedTableText;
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
                _status = DiskUsageMsg.PreparingCapturedTableText;
                return;
            }
            string scope = run.Scope == AnalysisTree.RootKey ? UsageTop(tree) : run.Scope;
            string scopePath = tree.Items.TryGetValue(scope, out var item) && item.NodeId is { } id
                ? UsagePath(run, tree, id) ?? run.Root : run.Root;
            var screen = new UsageExportScreen(revision, tree, scope, scopePath);
            revision = null;
            _usageExport = screen;
            // L-27: the default name's time is the local clock's, as on the panels' timestamps.
            // l10n: technical (the name of a file)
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
        { revision?.Dispose(); _status = DiskUsageMsg.CapturedReportNotOpenedText(ErrorText.ForPeople(ex)); }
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
            if (key.Key == "PageDown") { _detailOffset += DetailStep(_height - 10); return; }
            if (key.Key == "PageUp") { _detailOffset = Math.Max(0, _detailOffset - DetailStep(_height - 10)); return; }
            // L-27: Enter writes the report, as Enter confirms the other terminal reviews.
            if (key.Key != "Enter") return;
            // Enter's submit already waits for its check: a second Enter starts nothing.
            if (screen.Checking) return;
            if (!CanAccept) { _sizeBlockedApproval = true; return; }
            if (_exitWhenIdle || _foregroundLost) { screen.Problem = DiskUsageMsg.SessionClosingNoReportSubmittedText; return; }
            screen.Problem = ValidateUsageExportPath(screen.OutputPath!, out var format);
            if (screen.Problem is not null || format != screen.Format) return;
            // Bound to the review as Enter saw it: R (redaction) meanwhile is another report (review round 4, the general rule).
            bool redact = screen.RedactPaths;
            string output = screen.OutputPath!;
            CheckUsageExportPath(screen, screen.OutputPath!, () => _page == Page.DiskUsageExportReview && !screen.Started &&
                screen.RedactPaths == redact && screen.OutputPath == output, () =>
            {
                if (_exitWhenIdle || _foregroundLost) { screen.Problem = DiskUsageMsg.SessionClosingNoReportSubmittedText; return; }
                screen.Started = true;
                _detailOffset = 0;
                _page = Page.DiskUsageExporting;
                _usageExportTask = Task.Run(() => ExportDiskUsageAsync(screen));
            });
            return;
        }
        if (_page == Page.DiskUsageExporting && key.Mods == KeyMods.None && key.Key is "C" or "Escape")
        { CancelDiskUsageExport(screen); screen.Problem = DiskUsageMsg.CancelingReportText; }
    }

    private LocalizedText? ValidateUsageExportPath(string path, out AnalysisReportFormat format)
    {
        format = AnalysisReportFormat.Markdown;
        try
        {
            if (!Path.IsPathFullyQualified(path)) return DiskUsageMsg.EnterAbsoluteLocalOutputPathText;
            string? folder = Path.GetDirectoryName(path);
            string name = Path.GetFileName(path);
            if (folder is null || name.Length == 0) return DiskUsageMsg.EnterCompleteFilenameUnderExistingFolderText;
            AnalysisExportDestination.ValidateFolder(folder);
            AnalysisExportDestination.ValidateName(name);
            // L-27: the extension in any letter case, and .htm as well as .html.
            format = AnalysisExportDestination.ReportFormatOf(name) ?? throw Fault.New<ArgumentException>(DiskUsageMsg.UseMdHtmlHtmCsvThisText);
            if (new[] { _paths.Journals, _paths.Scratch, _paths.HexRecoveryDirectory }
                .Any(protectedPath => PathUtil.IsSameOrUnder(path, protectedPath)) ||
                _paths.WorkingSetsFile is { } sets && PathUtil.SafetyComparer.Equals(path, sets))
                return DiskUsageMsg.ChooseOrdinaryOutputFolderOutsideFileCatsText;
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or PathTooLongException)
        { return ErrorText.ForPeople(ex); }
    }

    /// <summary>
    /// The output path's checks that stat it (its refusal, its folder), read off the loop (review round 2, #3); the step
    /// <paramref name="then"/> goes on when they pass and <paramref name="current"/> still holds.
    /// </summary>
    private void CheckUsageExportPath(UsageExportScreen screen, string path, Func<bool> current, Action then)
    {
        var paths = _paths;
        var checking = DiskUsageMsg.CheckingOutputFolderText;
        screen.Problem = checking;
        screen.Checking = true;
        CheckOffLoop(path, () =>
            {
                if (paths.Refusal(path) is { } refusal)
                    return OperatingSystem.IsMacOS() && path.StartsWith("/tmp/", StringComparison.Ordinal)
                        ? DiskUsageMsg.TmpLinkHereUsePrivateTmpText
                        : refusal;
                return Directory.Exists(Path.GetDirectoryName(path)) ? null : DiskUsageMsg.OutputFolderDoesNotExistCannotText;
            },
            () => ReferenceEquals(_usageExport, screen) && current(),
            problem =>
            {
                screen.Checking = false;
                screen.Problem = problem;
                if (problem is null) then();
            },
            late: _ => { screen.Checking = false; screen.Problem = DiskUsageMsg.OutputFolderDidNotAnswerNothingText; },
            dropped: () =>
            {
                screen.Checking = false;
                if (screen.Problem == checking) screen.Problem = DiskUsageMsg.NothingWrittenReviewChangedWhileOutputText;
            });
    }

    private async Task ExportDiskUsageAsync(UsageExportScreen screen)
    {
        string path = screen.OutputPath!;
        string folder = Path.GetDirectoryName(path)!;
        string name = Path.GetFileName(path);
        LocalizedText message;
        bool success = false;
        try
        {
            await using var report = await AnalysisCapturedMemoryReport.CaptureAsync(screen.Revision, screen.Tree, _io,
                screen.Format, AnalysisReportScope.FilteredView, screen.Scope, cancellation: screen.Stop.Token).ConfigureAwait(false);
            var devices = new AnalysisIoDevices(PathUtil.GetDeviceKey(folder), PathUtil.GetDeviceKey(_paths.Scratch));
            var receipt = await report.ExportNewAsync(name, devices, () =>
            {
                screen.Stop.Token.ThrowIfCancellationRequested();
                var refusal = ValidateUsageExportPath(path, out var actualFormat);
                if (refusal is not null || actualFormat != screen.Format)
                    throw Fault.New<IOException>(refusal ?? DiskUsageMsg.ReviewedReportFormatChangedText);
                return OperatingSystem.IsWindows()
                    ? WindowsAnalysisPrivateDirectory.OpenExportDestination(folder)
                    : UnixAnalysisPrivateDirectory.OpenExportDestination(folder,
                        OperatingSystem.IsMacOS() ? () => new UnixAnalysisPrivateDirectory(Path.GetDirectoryName(_paths.Scratch)!, Path.GetFileName(_paths.Scratch)) : null);
            }, screen.RedactPaths, screen.Stop.Token).ConfigureAwait(false);
            success = true;
            message = DiskUsageMsg.WroteReportText(receipt.Bytes, TerminalEvidence.Name(name), TerminalEvidence.Path(folder));
        }
        catch (OperationCanceledException) { message = DiskUsageMsg.ReportCanceledNoSuccessfulOutputClaimedText; }
        catch (AnalysisExportUncertainException ex) { message = DiskUsageMsg.ReportPublicationUncertainText(ErrorText.ForPeople(ex)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or AggregateException or OverflowException or FormatException)
        { message = DiskUsageMsg.ReportNotConfirmedText(ErrorText.ForPeople(ex)); }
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
            _status = message;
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
        frame.PutTitle(DiskUsageMsg.ExportTitleText);
        frame.Put(1, 0, Fmt.Gap(DiskUsageMsg.CapturedHeadingText, TerminalEvidence.Path(screen.ScopePath)), limit: _width, tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        if (_page == Page.DiskUsageExportPath)
        {
            DrawDetails(frame, [(DiskUsageMsg.ChooseNewAbsoluteOutputPathExtensionText, FrameTone.Default),
                (DiskUsageMsg.SuggestedFolderTargetPanelWhenItText, FrameTone.Muted)], 4, 7);
            PutField(frame, 8, DiskUsageMsg.OutputFieldText);
            DrawDetails(frame, [(DiskUsageMsg.UsesThisCapturedViewMeasureIncludingText, FrameTone.Muted),
                (DiskUsageMsg.NoExistingNameReplacedNextScreenText, FrameTone.Muted)], 10, _height - 3);
            if (screen.Problem is { } pathProblem) frame.Put(_height - 3, 0, pathProblem, limit: _width, tone: FrameTone.Warning);
            frame.Put(_height - 1, 0, DiskUsageMsg.EnterReviewEscBackCtrlUClearText(), tone: FrameTone.Accent);
            return;
        }
        if (_page == Page.DiskUsageExporting)
        {
            DrawDetails(frame, [screen.Problem ?? DiskUsageMsg.CapturingRowsText,
                Fmt.Gap(DiskUsageMsg.DestinationLabelText, TerminalEvidence.Path(screen.OutputPath!))], 4, _height - 2);
            frame.Put(_height - 1, 0, DiskUsageMsg.CEscCancelWaitPrivateOutputText(), tone: FrameTone.Accent);
            return;
        }
        var snapshot = screen.Revision.Snapshot;
        int column = 1 + Widest(DiskUsageMsg.ScopeLabelText, DiskUsageMsg.MeasureLabelText, DiskUsageMsg.CapturedLabelText, DiskUsageMsg.IssuesLabelText,
            DiskUsageMsg.FormatLabelText, DiskUsageMsg.SourcePathsLabelText, DiskUsageMsg.DestinationLabelText, DiskUsageMsg.PublicationLabelText);
        TextSegments Fact(LocalizedText label, LocalizedText value) => HintRow.SideBySide(column - TerminalText.Width(label), [label, value]);
        var paragraphs = new (TextSegments Text, FrameTone Tone)[]
        {
            (Fact(DiskUsageMsg.ScopeLabelText, TerminalEvidence.Path(screen.ScopePath)), FrameTone.Target),
            (Fact(DiskUsageMsg.MeasureLabelText, DiskUsageMsg.MeasureExplainedText(screen.Tree.Metric)), FrameTone.Default),
            (Fact(DiskUsageMsg.CapturedLabelText, Fmt.Gap(Fmt.Gap(PropertyTime(snapshot.Identity.ObservedUtc), DiskUsageMsg.CoverageIsText(snapshot.Coverage)),
                DiskUsageMsg.FreshnessIsText(snapshot.Freshness))),
                snapshot.Coverage == NamespaceCoverage.CompleteUnderPolicy ? FrameTone.Muted : FrameTone.Warning),
            (Fact(DiskUsageMsg.IssuesLabelText, DiskUsageMsg.IssuesRecordedText(snapshot.Issues.Length)), FrameTone.Muted),
            (Fact(DiskUsageMsg.FormatLabelText, Fmt.Gap(TerminalText.Code(ReportFormatName(screen.Format)), DiskUsageMsg.CurrentFolderViewText)), FrameTone.Default),
            (Fact(DiskUsageMsg.SourcePathsLabelText, Fmt.Gap(screen.RedactPaths ? DiskUsageMsg.PathsRedactedText : DiskUsageMsg.PathsIncludedText,
                DiskUsageMsg.RChangesThisText())), FrameTone.Default),
            (Fact(DiskUsageMsg.DestinationLabelText, TerminalEvidence.Path(screen.OutputPath!)), FrameTone.Target),
            (Fact(DiskUsageMsg.PublicationLabelText, DiskUsageMsg.PublicationRuleText), FrameTone.Warning),
        };
        DrawDetails(frame, paragraphs, 4, _height - 3);
        if (screen.Problem is { } problem) frame.Put(_height - 3, 0, problem, limit: _width, tone: FrameTone.Warning);
        // L-27: the scroll keys are named only when the review is longer than its rows.
        if (paragraphs.Sum(paragraph => TerminalText.WordWrap(paragraph.Text, Math.Max(1, _width - 1)).Count()) > _height - 3 - 4)
            frame.Put(_height - 2, 0, DiskUsageMsg.UpDownPgUpPgDnScrollFullText(), tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, DiskUsageMsg.EnterExportRRedactPathsEscText(), tone: FrameTone.Accent);
    }

    [return: Technical]
    private static string ReportFormatName(AnalysisReportFormat format) => format switch
    {
        AnalysisReportFormat.Markdown => "Markdown",
        AnalysisReportFormat.Html => "HTML",
        _ => "CSV",
    };
}
