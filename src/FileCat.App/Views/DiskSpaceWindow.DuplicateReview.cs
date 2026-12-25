using System.Collections.Immutable;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private static Button DuplicateReviewButton()
    {
        string description = DiskUsageWindowMsg.EstimatePrimaryContentReadCostMarked;
        var button = new Button { Content = DiskUsageWindowMsg.ReviewDuplicateCandidates };
        AutomationProperties.SetHelpText(button, description);
        ToolTip.SetTip(button, new RichTip(DiskUsageWindowMsg.ReviewDuplicateCandidatesTooltip, detail: description));
        return button;
    }

    private static AnalysisSelection CaptureDuplicateMarks(SessionIdentity identity, ImmutableHashSet<ulong> marks)
    {
        if (marks.Count > AnalysisDuplicateEstimates.MaximumMarks)
            throw Fault.New<InvalidOperationException>(DiskUsageWindowMsg.NarrowMarksForDuplicatesText(AnalysisDuplicateEstimates.MaximumMarks));
        return new(identity.SessionId, identity.Epoch, identity.Revision, [.. marks]);
    }

    private async Task ShowDuplicateReviewAsync(AnalysisDuplicateEstimate estimate, ImmutableArray<RootBinding> roots,
        Func<ulong, CancellationToken, Task<AnalysisPathMetadata>> readPath, AnalysisIndexedAcquisition? runtime, AnalysisSelection marks,
        CancellationToken lifetime)
    {
        const int pageSize = 128;
        var locations = roots.ToDictionary(root => root.Id, root => DiskUsageMsg.LocationWithIdText(root.Label, root.Id), StringComparer.Ordinal);
        var captured = estimate.Rows.OrderBy(row => row.State != AnalysisDuplicateCandidateState.Candidate).ToArray();
        var header = Text(DiskUsageWindowMsg.MarkedEntriesAcross(captured.Length, captured.Where(row => row.RootId is not null).Select(row => row.RootId).Distinct().Count()));
        var observation = Text(DiskUsageWindowMsg.ObservationAndRevision(estimate.Identity.ObservedUtc.LocalDateTime, estimate.Identity.Revision));
        var reads = Text(DiskUsageWindowMsg.EstimatedReads((long)System.Numerics.BigInteger.Min(estimate.KnownBytes, long.MaxValue), (long)estimate.CandidateObjects));
        var unknown = Text(DiskUsageWindowMsg.UnknownSizeMarks((long)estimate.UnknownBytePaths));
        var rule = Text(DiskUsageWindowMsg.OnlySeparateRecordedObjectsWithSame);
        var capability = new AnalysisCapabilities().For(AnalysisVerb.StableHash);
        bool canReview = runtime?.CanReviewContentReads == true && estimate.Origin == AnalysisOrigin.LiveSession;
        var availability = Text(estimate.Origin != AnalysisOrigin.LiveSession ? DiskUsageWindowMsg.SavedImportedObservationsCarryRecordedMetadata :
            canReview ? DiskUsageWindowMsg.ReviewExactEligibleLocationsFilePaths :
            OperatingSystem.IsWindows() ? DiskUsageWindowMsg.ContentReadsRequireCurrentFinishedLive : capability.Reason);
        var page = Text("");
        AutomationProperties.SetLiveSetting(page, AutomationLiveSetting.Polite);
        var list = new ListBox { MinHeight = 120, MaxHeight = 280, ItemTemplate = DialogLayout.WrappingListText };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, DiskUsageWindowMsg.CapturedDuplicateCandidatesExclusions);
        var previous = new Button { Content = DiskUsageWindowMsg.PreviousEntries };
        var next = new Button { Content = DiskUsageWindowMsg.NextEntries };
        var navigation = new WrapPanel { IsVisible = captured.Length > pageSize, ItemSpacing = 8, Children = { previous, next } };
        var inspect = new Button { Content = DiskUsageWindowMsg.InspectRecordedPath, IsEnabled = false };
        var detail = Text("");
        AutomationProperties.SetAutomationId(detail, "Duplicate candidate recorded path");
        AutomationProperties.SetLiveSetting(detail, AutomationLiveSetting.Polite);
        var body = new StackPanel { Spacing = 8, Children = { header, observation, reads, unknown, rule, availability, page, list, navigation, inspect, detail } };
        if (estimate.Coverage != NamespaceCoverage.CompleteUnderPolicy)
            body.Children.Insert(2, Text(DiskUsageWindowMsg.PartialObservationsThisEstimateCoversCaptured));

        int offset = 0;
        Task? inspection = null;
        bool openReadReview = false;
        using var dialogLifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        var closer = new DialogCloser();
        previous.Click += (_, _) => Load(Math.Max(0, offset - pageSize));
        next.Click += (_, _) => { if (offset + pageSize < captured.Length) Load(offset + pageSize); };
        list.SelectionChanged += (_, _) => { detail.Text = ""; UpdateInspect(); };
        inspect.Click += (_, _) =>
        {
            if (inspect.IsEnabled && list.SelectedIndex >= 0)
            {
                inspect.IsEnabled = false;
                inspection = InspectAsync(offset + list.SelectedIndex);
            }
        };
        if (canReview && estimate.CandidateObjects >= 2)
        {
            var readReview = new Button { Content = DiskUsageWindowMsg.ReviewContentReads };
            readReview.Click += (_, _) => { openReadReview = true; closer.Close(null); };
            body.Children.Add(readReview);
        }
        Load(0);

        using var close = lifetime.Register(() => Dispatcher.UIThread.Post(() => closer.Close(null)));
        lifetime.ThrowIfCancellationRequested();
        try
        {
            await _dialogs.ShowCustomAsync(DiskUsageWindowMsg.DuplicateReview, body,
                [new DialogButton(DiskUsageWindowMsg.CloseReview, false, IsDefault: true, IsCancel: true)], closer: closer, resizable: true,
                behavior: new DialogBehavior { SizeKey = "analysis.duplicate-review" });
        }
        finally
        {
            dialogLifetime.Cancel();
            if (inspection is not null) await inspection;
        }
        if (openReadReview)
        {
            var plan = await IndexedComparisonProgressAsync(DiskUsageWindowMsg.PreparingContentReadReview,
                token => runtime!.PrepareDuplicateReadPlanAsync(marks, token), lifetime);
            await ShowDuplicateReadConsentAsync(plan, estimate.UnknownBytePaths, lifetime);
        }

        void UpdateInspect() => inspect.IsEnabled = list.SelectedIndex >= 0 && offset + list.SelectedIndex < captured.Length &&
            captured[offset + list.SelectedIndex].RootId is not null &&
            (inspection is null || inspection.IsCompleted);

        async Task InspectAsync(int index)
        {
            var row = captured[index];
            var token = dialogLifetime.Token;
            try
            {
                var path = await AnalysisRecipeDialog.RecordedPathAsync(row.PathId, row.RootId!, readPath, token);
                if (!token.IsCancellationRequested && list.SelectedIndex >= 0 && index == offset + list.SelectedIndex)
                {
                    var root = roots.Single(location => location.Id == row.RootId);
                    detail.Text = Fmt.Lines(AnalysisRecipeDialog.LocationLabel(root), DialogText.ShownPath(path));
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (IndexedExpectedError(error) && !AnalysisCloseUnconfirmedException.IsPresent(error))
            {
                if (!token.IsCancellationRequested && list.SelectedIndex >= 0 && index == offset + list.SelectedIndex)
                    detail.Text = DiskUsageWindowMsg.RecordedPathUnavailable(ErrorText.ForPeople(error));
            }
            finally
            {
                if (!token.IsCancellationRequested)
                    inspect.IsEnabled = list.SelectedIndex >= 0 && offset + list.SelectedIndex < captured.Length &&
                        captured[offset + list.SelectedIndex].RootId is not null;
            }
        }

        void Load(int start)
        {
            offset = start;
            list.ItemsSource = captured.Skip(offset).Take(pageSize).Select(row => Fmt.Lines(
                    Fmt.Parts(row.Name, Describe(row.State)),
                    Fmt.Parts(row.RootId is { } id ? locations.GetValueOrDefault(id, DiskUsageWindowMsg.LocationUnavailableText) : null,
                        DiskUsageWindowMsg.CapturedEntryPartText((long)row.PathId), row.Bytes is { } size ? DiskSpaceViewModel.Bytes(size) : null)).ToString()).ToArray();
            previous.IsEnabled = offset > 0;
            next.IsEnabled = offset + pageSize < captured.Length;
            page.Text = DiskUsageWindowMsg.EntriesRange(offset + 1, offset + list.ItemCount, captured.Length);
        }

        static TextBlock Text(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap };
        static LocalizedText Describe(AnalysisDuplicateCandidateState state) => Enum.IsDefined(state)
            ? DiskUsageWindowMsg.DuplicateCandidateText(state) : throw new ArgumentOutOfRangeException(nameof(state));
    }

    private sealed partial class SessionView
    {
        private readonly Button _reviewDuplicates = DuplicateReviewButton();

        private async Task ReviewDuplicatesAsync()
        {
            if (_disposed || _window._dialogs.IsOpen || Model.Tree is null || Model.Selection.Marks.Count == 0) return;
            using var actual = _actualWork.Enter();
            Model.Interaction(true);
            try
            {
                using var source = Model.CaptureDisplayedRevision();
                var snapshot = source.Snapshot;
                var marks = CaptureDuplicateMarks(snapshot.Identity, Model.Selection.Marks);
                var lifetime = Model.HistoryLifetime;
                var estimate = await _window.IndexedComparisonProgressAsync(DiskUsageWindowMsg.EstimatingDuplicateContentReads,
                    token => AnalysisDuplicateEstimates.FromSnapshotAsync(source, marks, token), lifetime);
                await _window.ShowDuplicateReviewAsync(estimate, snapshot.Roots, (id, token) => ReadRecipeMemoryPathAsync(snapshot, id, token),
                    snapshot.Phase == AnalysisPhase.Finished ? Model.BranchRuntime : null, marks, lifetime);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (IndexedExpectedError(error))
            {
                if (AnalysisCloseUnconfirmedException.IsPresent(error)) _window.RecordIndexedCloseFailure(error);
                if (!_disposed) Model.SetStatus(DiskUsageWindowMsg.DuplicateReviewUnavailable(ErrorText.ForPeople(error)));
            }
            finally { Model.Interaction(false); }
        }
    }

    private sealed partial class IndexedSessionView
    {
        private readonly Button _reviewDuplicates = DuplicateReviewButton();

        private async Task ReviewDuplicatesAsync()
        {
            if (_disposed || _window._dialogs.IsOpen || _selection.Marks.Count == 0) return;
            using var actual = _actualWork.Enter();
            Interaction(true);
            try
            {
                var descriptor = _source.Descriptor;
                var marks = CaptureDuplicateMarks(descriptor.Identity, _selection.Marks);
                var lifetime = _selectionLifetime.Token;
                var estimate = await _window.IndexedComparisonProgressAsync(DiskUsageWindowMsg.EstimatingDuplicateContentReads,
                    token => _source.EstimateDuplicatesAsync(marks, token), lifetime);
                await _window.ShowDuplicateReviewAsync(estimate, descriptor.Roots, _source.ReadPathAsync,
                    descriptor.Phase == AnalysisPhase.Finished && !_actualWork.HasUnconfirmedClose ? _runtimeAcquisition : null, marks, lifetime);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (Expected(error))
            {
                RememberViewCloseFailure(error);
                if (!_disposed) _status.Text = DiskUsageWindowMsg.DuplicateReviewUnavailable(ErrorText.ForPeople(error));
            }
            finally { Interaction(false); }
        }
    }
}
