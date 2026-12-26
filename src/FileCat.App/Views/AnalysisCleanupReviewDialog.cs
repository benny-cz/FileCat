using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

internal sealed record AnalysisCleanupReviewEvidence(AnalysisObjectMetadata? Object, ImmutableArray<StorageFact> Facts, bool HasMoreFacts)
{
    internal const int MaximumFacts = 64;
}

public sealed partial class DiskSpaceWindow
{
    private static class AnalysisCleanupReviewDialog
    {
        private const int PageSize = 32;

        private sealed record Entry(ulong Id, AnalysisPathMetadata? Path, string Label)
        {
            public override string ToString() => Label;
        }

        private sealed record ActionChoice(AnalysisVerb Verb, LocalizedText Label, string Confirmation, string SpaceEffect)
        {
            public override string ToString() => Label;
        }

        /// <summary>
        /// The review's outcome: keep the files, choose a copy destination, or (L-22) show the reviewed entries in a results tab,
        /// where the panels' own commands review what this analyzer cannot do itself.
        /// </summary>
        internal enum Outcome { Keep, ChooseCopy, ShowInResults }

        /// <param name="resultsRefusal">Why the entries cannot be shown in a results tab, or null when they can (L-22).</param>
        internal static async Task<Outcome> ShowAsync(IDialogService dialogs, ImmutableHashSet<ulong> paths, LocalizedText selection, AnalysisVerb verb, bool basket,
            SessionIdentity identity, ImmutableArray<RootBinding> roots, AnalysisOrigin origin, AnalysisTaint taint, AnalysisPhase phase,
            NamespaceCoverage coverage, AnalysisFreshness freshness, bool hasRuntimeContext,
            Func<ulong, CancellationToken, Task<AnalysisPathMetadata?>> findPath,
            Func<ulong, CancellationToken, Task<AnalysisPathMetadata>> readPath,
            Func<AnalysisPathMetadata, CancellationToken, Task<AnalysisCleanupReviewEvidence>> readEvidence,
            Func<CancellationToken, Task<AnalysisSelectionVisibility>> classify,
            Func<CancellationToken, Task<AnalysisCleanupTotals>> summarize, LocalizedText? copyRefusal, CancellationToken lifetime,
            LocalizedText? resultsRefusal = null)
        {
            var ids = paths.Order().ToArray();
            var locations = roots.ToDictionary(location => location.Id, StringComparer.Ordinal);
            var capabilities = new AnalysisCapabilities();
            ActionChoice[] choices =
            [
                new(AnalysisVerb.Recycle, DiskUsageDialogsMsg.RecycleChoiceText, DiskUsageDialogsMsg.RecycleIncluded, DiskUsageDialogsMsg.RecycleSpaceEffect),
                new(AnalysisVerb.PermanentDelete, DiskUsageDialogsMsg.PermanentDeletionChoiceText, DiskUsageDialogsMsg.DeleteIncluded, DiskUsageDialogsMsg.DeleteSpaceEffect),
                new(AnalysisVerb.Copy, DiskUsageDialogsMsg.CopyChoiceText, DiskUsageDialogsMsg.CopyIncluded, DiskUsageDialogsMsg.CopySpaceEffect),
                new(AnalysisVerb.Move, DiskUsageDialogsMsg.MoveChoiceText, DiskUsageDialogsMsg.MoveIncluded, DiskUsageDialogsMsg.MoveSpaceEffect)
            ];
            int initialChoice = Array.FindIndex(choices, choice => choice.Verb == verb);
            ActionChoice[] offered = basket ? choices : verb == AnalysisVerb.Recycle ? choices[..2] : [choices[initialChoice]];
            var action = new ComboBox { ItemsSource = offered, SelectedIndex = basket ? initialChoice : 0, IsVisible = offered.Length > 1 };
            AutomationProperties.SetName(action, DiskUsageDialogsMsg.CleanupAction);
            var availability = Text("", live: true);
            var spaceEffect = ReadingLabel();
            var spaceGain = ReadingLabel("Secondary");
            spaceGain.Text = DiskUsageDialogsMsg.FreeSpaceGainUnknown;
            var actionStatus = new ReadingStatus(availability);
            var confirm = new DialogButtonPresentation(new(choices[initialChoice].Confirmation));
            var binding = origin != AnalysisOrigin.LiveSession || taint != AnalysisTaint.OrdinarySensitive ? DiskUsageDialogsMsg.NeedsFreshLiveSourceText
                : phase != AnalysisPhase.Finished || freshness != AnalysisFreshness.Observed ? DiskUsageDialogsMsg.NeedsFinishedLiveAnalysisText
                : hasRuntimeContext ? null : DiskUsageDialogsMsg.NoCurrentSourceText;
            action.SelectionChanged += (_, _) => DescribeAction();
            DescribeAction();

            var pageLabel = Text("", live: true);
            var visibility = Text(DiskUsageDialogsMsg.CheckingSelection, live: true);
            var selectionTotals = MeasureLabel();
            selectionTotals.Text = DiskUsageDialogsMsg.MeasuringSelection;
            var measuredDetails = ReadingLabel("Secondary");
            measuredDetails.IsVisible = false;
            AutomationProperties.SetLiveSetting(selectionTotals, AutomationLiveSetting.Polite);
            AutomationProperties.SetAutomationId(selectionTotals, "Recorded cleanup selection totals");
            var allocationDetails = ReadingLabel("Secondary");
            var list = new ListBox { MaxHeight = 248, ItemTemplate = DialogLayout.WrappingListText };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            AutomationProperties.SetName(list, DiskUsageDialogsMsg.CleanupReviewEntries);
            var previous = new Button { Content = DiskUsageDialogsMsg.PreviousReviewEntries, IsEnabled = false };
            var next = new Button { Content = DiskUsageDialogsMsg.NextReviewEntries, IsEnabled = false };
            var inspect = new Button { Content = DiskUsageDialogsMsg.InspectRecordedEntry, IsEnabled = false };
            var navigation = new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { previous, next, inspect } };
            previous.IsVisible = next.IsVisible = ids.Length > PageSize;
            var details = Text("", live: true);
            AutomationProperties.SetAutomationId(details, "Recorded cleanup entry details");
            var technical = new Expander
            {
                Header = DiskUsageDialogsMsg.MeasurementAndEntryDetails,
                Content = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        Text(Fmt.Parts(DiskUsageDialogsMsg.ReviewOriginText(Enum.IsDefined(origin) ? origin : AnalysisOrigin.LiveSession),
                            DiskUsageDialogsMsg.RevisionObservedText(identity.Revision, identity.ObservedUtc.LocalDateTime))),
                        allocationDetails, details
                    }
                }
            };
            var selectionScope = ReadingLabel("Secondary");
            // L-22: the selection and its size; no "0 included · N kept" counter, as the review has no control that includes an entry.
            selectionScope.Text = Fmt.Parts(selection, DiskUsageMsg.PathsCountText(ids.Length));
            var selectionReading = new StackPanel { Spacing = 4, Children = { selectionScope, selectionTotals, measuredDetails, visibility } };
            if (coverage != NamespaceCoverage.CompleteUnderPolicy)
            {
                var coverageStatus = new ReadingStatus(Text(DiskUsageDialogsMsg.CoveragePartialReview));
                coverageStatus.SetWarning(true);
                selectionReading.Children.Add(coverageStatus);
            }
            var body = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    ReadingSurface(selectionReading, new Thickness(8, 5), new Thickness(2, 0, 0, 0), "Accent"),
                    action, ReadingSurface(new StackPanel { Spacing = 5, Children = { actionStatus, spaceEffect, spaceGain } },
                        new Thickness(8, 5), new Thickness(0, 1, 0, 0)),
                    pageLabel, list, navigation, technical
                }
            };

            var closer = new DialogCloser();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            using var closeOnExit = lifetime.Register(() => Dispatcher.UIThread.Post(() => closer.Close(null)));
            var token = cancel.Token;
            token.ThrowIfCancellationRequested();
            int offset = 0;
            bool readingPage = false, readingDetails = false;
            Task pageWork = Task.CompletedTask, detailWork = Task.CompletedTask;
            Exception? unconfirmed = null;

            previous.Click += (_, _) => { if (!readingPage && !readingDetails && offset > 0) pageWork = LoadPageAsync(offset - PageSize); };
            next.Click += (_, _) => { if (!readingPage && !readingDetails && offset + PageSize < ids.Length) pageWork = LoadPageAsync(offset + PageSize); };
            inspect.Click += (_, _) =>
            {
                if (!readingDetails && !readingPage && list.SelectedItem is Entry { Path: { } path } entry)
                {
                    technical.IsExpanded = true;
                    detailWork = InspectAsync(entry, path);
                }
            };
            list.SelectionChanged += (_, _) =>
            {
                details.Text = "";
                RefreshControls();
            };

            string title = verb == AnalysisVerb.Copy ? DiskUsageDialogsMsg.ReviewCopy : verb == AnalysisVerb.Move ? DiskUsageDialogsMsg.ReviewMove : DiskUsageDialogsMsg.ReviewCleanup;
            // L-22: where the analyzer cannot act itself, the entries open in a results tab, where the panels' commands (Delete,
            // Copy, Move) review the live files; that is the review's way on rather than a dead end.
            DialogButton[] buttons = resultsRefusal is null
                ? [new(DiskUsageWindow2Msg.CancelKeepFiles, false, IsDefault: true, IsCancel: true),
                   new(DiskUsageWindowMsg.ShowSelectionInResults, Outcome.ShowInResults),
                   new(choices[initialChoice].Confirmation, true) { Presentation = confirm, IsAvailable = CanChooseCopyFolder }]
                : [new(DiskUsageWindow2Msg.CancelKeepFiles, false, IsDefault: true, IsCancel: true),
                   new(choices[initialChoice].Confirmation, true) { Presentation = confirm, IsAvailable = CanChooseCopyFolder }];
            var completion = dialogs.ShowCustomAsync(title, body, buttons,
                closer: closer, resizable: true, behavior: new DialogBehavior { SizeKey = "analysis.cleanup-review" });
            pageWork = LoadPageAsync(0);
            var countsWork = ReadVisibilityAsync();
            var totalsWork = ReadTotalsAsync();
            object? selected;
            try { selected = await completion; }
            finally
            {
                cancel.Cancel();
                await Task.WhenAll(pageWork, detailWork, countsWork, totalsWork);
            }
            if (unconfirmed is not null) throw unconfirmed;
            if (lifetime.IsCancellationRequested) return Outcome.Keep;
            if (selected is Outcome.ShowInResults) return Outcome.ShowInResults;
            return selected is true && CanChooseCopyFolder() ? Outcome.ChooseCopy : Outcome.Keep;

            bool CanChooseCopyFolder() => action.SelectedItem is ActionChoice { Verb: AnalysisVerb.Copy } &&
                binding is null && copyRefusal is null && !lifetime.IsCancellationRequested;

            void DescribeAction()
            {
                var choice = (ActionChoice?)action.SelectedItem ?? choices[initialChoice];
                bool choose = CanChooseCopyFolder();
                var reason = choose ? DiskUsageDialogsMsg.ReviewEligibleFilesText
                    : choice.Verb == AnalysisVerb.Copy && copyRefusal is not null ? copyRefusal : capabilities.For(choice.Verb).Reason;
                actionStatus.SetWarning(!choose);
                availability.Text = Fmt.Sentences(offered.Length == 1 ? DiskUsageWindowMsg.AsSentenceText(choice.Label) : null, binding, reason,
                    choose || resultsRefusal is not null ? null : DiskUsageDialogsMsg.OpensEntriesInResultsText);
                spaceEffect.Text = choice.SpaceEffect;
                confirm.Update(new(choose ? DiskUsageDialogsMsg.ChooseCopyDestination : choice.Confirmation, HelpText: reason));
            }

            void RefreshControls()
            {
                bool idle = !readingPage && !readingDetails && !token.IsCancellationRequested;
                previous.IsEnabled = idle && offset > 0;
                next.IsEnabled = idle && offset + PageSize < ids.Length;
                inspect.IsEnabled = idle && list.SelectedItem is Entry { Path: not null };
            }

            async Task LoadPageAsync(int start)
            {
                offset = start;
                readingPage = true;
                int end = Math.Min(start + PageSize, ids.Length);
                pageLabel.Text = DiskUsageDialogsMsg.LoadingEntries(start + 1, end, ids.Length);
                list.ItemsSource = null;
                details.Text = "";
                RefreshControls();
                try
                {
                    var rows = new List<Entry>(end - start);
                    for (int index = start; index < end; index++)
                    {
                        ulong id = ids[index];
                        var path = await findPath(id, token);
                        token.ThrowIfCancellationRequested();
                        var label = path is null
                            ? Fmt.Parts(DiskUsageServicesMsg.CapturedEntryText((long)id), DiskUsageDialogsMsg.AbsentFromRevisionText)
                            : Fmt.Parts(LocalizedText.Of(MessageArg.Name(AnalysisNames.DisplayName(path, 160), 160)), DescribeKind(path.Kind),
                                LocalizedText.Of(MessageArg.Name(locations[path.RootId].Label, 120)), DiskUsageWindowMsg.EntryNumberText((long)id),
                                path.IncludedByPolicy ? null : DiskUsageWindowMsg.ExcludedByScanText);
                        rows.Add(new(id, path, label));
                    }
                    list.ItemsSource = rows;
                    pageLabel.Text = DiskUsageWindowMsg.EntriesRange(start + 1, end, ids.Length);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) when (IndexedExpectedError(error))
                {
                    if (CloseOnUnconfirmed(error) || token.IsCancellationRequested) return;
                    pageLabel.Text = DiskUsageDialogsMsg.EntriesNotLoaded(ErrorText.ForPeople(error));
                }
                finally
                {
                    readingPage = false;
                    if (!token.IsCancellationRequested) RefreshControls();
                }
            }

            async Task InspectAsync(Entry entry, AnalysisPathMetadata path)
            {
                readingDetails = true;
                details.Text = DiskUsageDialogsMsg.ReadingEntryDetails;
                RefreshControls();
                try
                {
                    string location = await AnalysisRecipeDialog.RecordedPathAsync(entry.Id, path.RootId, readPath, token);
                    var evidence = await readEvidence(path, token);
                    if (!token.IsCancellationRequested && ReferenceEquals(list.SelectedItem, entry))
                    {
                        details.Text = DescribeEntry(path, locations[path.RootId], location, evidence);
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (!token.IsCancellationRequested && ReferenceEquals(list.SelectedItem, entry))
                                details.BringIntoView();
                        }, DispatcherPriority.Loaded);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) when (IndexedExpectedError(error))
                {
                    if (CloseOnUnconfirmed(error) || token.IsCancellationRequested || !ReferenceEquals(list.SelectedItem, entry)) return;
                    details.Text = DiskUsageDialogsMsg.EntryDetailsUnavailable(ErrorText.ForPeople(error));
                }
                finally
                {
                    readingDetails = false;
                    if (!token.IsCancellationRequested) RefreshControls();
                }
            }

            async Task ReadVisibilityAsync()
            {
                try
                {
                    var counts = await classify(token);
                    token.ThrowIfCancellationRequested();
                    if (counts.Identity != identity || counts.Total != ids.Length)
                        throw Fault.New<InvalidDataException>(DiskUsageDialogsMsg.ScopeCountsMismatchText);
                    visibility.Text = DiskUsageDialogsMsg.SelectionPlaces(counts.InScope, counts.Elsewhere, counts.HiddenByFilter, counts.Missing);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) when (IndexedExpectedError(error))
                {
                    if (!CloseOnUnconfirmed(error) && !token.IsCancellationRequested)
                        visibility.Text = DiskUsageDialogsMsg.ScopeCountsUnavailable(ErrorText.ForPeople(error));
                }
            }

            async Task ReadTotalsAsync()
            {
                try
                {
                    var totals = await summarize(token);
                    token.ThrowIfCancellationRequested();
                    if (totals.Identity != identity || totals.Selected != ids.Length)
                        throw Fault.New<InvalidDataException>(DiskUsageDialogsMsg.TotalsMismatchText);
                    var (amount, supporting, exact) = DescribeTotals(totals);
                    selectionTotals.Text = amount;
                    ShowReadingLabel(measuredDetails, supporting);
                    allocationDetails.Text = exact;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) when (IndexedExpectedError(error))
                {
                    if (!CloseOnUnconfirmed(error) && !token.IsCancellationRequested)
                        selectionTotals.Text = DiskUsageDialogsMsg.SelectionTotalsUnavailable(ErrorText.ForPeople(error));
                }
            }

            bool CloseOnUnconfirmed(Exception error)
            {
                if (!AnalysisCloseUnconfirmedException.IsPresent(error)) return false;
                unconfirmed ??= error;
                closer.Close(null);
                return true;
            }
        }

        private static (LocalizedText Amount, LocalizedText Supporting, LocalizedText Details) DescribeTotals(AnalysisCleanupTotals totals)
        {
            var lines = new List<LocalizedText?>();
            var details = new List<LocalizedText?>();
            if (totals.MeasuredFiles > 0)
            {
                lines.Add(DiskUsageDialogsMsg.MeasuredFileSizeText(Rounded(totals.LogicalBytes), totals.MeasuredFiles));
                details.Add(DiskUsageDialogsMsg.RecordedFileSizeText(Exact(totals.LogicalBytes)));
            }
            if (totals.UnknownSizes > 0) lines.Add(DiskUsageDialogsMsg.FileSizeUnavailableText(totals.UnknownSizes));
            if (totals.Folders > 0) lines.Add(DiskUsageDialogsMsg.SelectedFoldersText(totals.Folders));
            if (totals.Excluded > 0) lines.Add(DiskUsageDialogsMsg.ExcludedEntriesText(totals.Excluded));

            if (totals.AllocationLabelsExceeded) lines.Add(DiskUsageDialogsMsg.TooManyAllocationBasesText);
            else if (!totals.Allocation.IsEmpty)
            {
                const int shown = 4;
                lines.Add(DiskUsageDialogsMsg.AllocationByBasisText(totals.MeasuredAllocationObjects));
                foreach (var component in totals.Allocation.Take(shown))
                {
                    var name = LocalizedText.Of(MessageArg.Text(component.Component, 64));
                    lines.Add(Fmt.Parts(Rounded(component.Bytes), name));
                    details.Add(Fmt.Parts(Exact(component.Bytes), name, LocalizedText.Of(MessageArg.Text(component.Basis, 100))));
                }
                if (totals.Allocation.Length > shown) lines.Add(DiskUsageDialogsMsg.ShowingCombinationsText(shown, totals.Allocation.Length));
            }
            if (totals.IncompleteAllocationPaths > 0) lines.Add(DiskUsageDialogsMsg.DistinctAllocationUnavailableText(totals.IncompleteAllocationPaths));
            return (lines.Count == 0 ? DiskUsageDialogsMsg.NoMeasuredSizesText : lines[0]!, Fmt.Lines([.. lines.Skip(1)]), Fmt.Lines([.. details]));

            static LocalizedText Exact(System.Numerics.BigInteger value) => DiskSpaceViewModel.ExactBytes(Whole(value));
            // L-10: the review reads in the charts' units; the exact bytes are in its measurement details.
            static LocalizedText Rounded(System.Numerics.BigInteger value) => DiskSpaceViewModel.Bytes(Whole(value));
            static UInt128 Whole(System.Numerics.BigInteger value) => (UInt128)System.Numerics.BigInteger.Clamp(value, 0, (System.Numerics.BigInteger)UInt128.MaxValue);
        }

        private static LocalizedText DescribeEntry(AnalysisPathMetadata path, RootBinding root, string location, AnalysisCleanupReviewEvidence evidence)
        {
            var lines = new List<LocalizedText?>
            {
                DiskUsageDialogsMsg.RecordedLocationLineText(AnalysisRecipeDialog.LocationLabel(root)),
                DiskUsageDialogsMsg.RecordedPathLineText(PathValue.Shown(location)),
                Fmt.Parts(DiskUsageDialogsMsg.EntryNumberCapitalText((long)path.Id), DescribeKind(path.Kind), DiskSpaceViewModel.MetadataLabel(path.MetadataState)),
                AnalysisNames.NameEvidence(path)
            };
            if (!path.IncludedByPolicy) lines.Add(DiskUsageDialogsMsg.ExcludedByScanPolicySentenceText);
            if (path.Kind == AnalysisKind.Directory) lines.Add(DiskUsageDialogsMsg.FolderNeedsOperationReviewText);
            if (path.Cloud == true) lines.Add(DiskUsageDialogsMsg.CloudDeletionCouldSyncText);
            if (path.Kind == AnalysisKind.File)
            {
                lines.Add(DiskUsageDialogsMsg.RecordedFileSizeText(DescribeAmount(evidence.Object?.LogicalLength)));
                if (evidence.Object?.VerifiedIdentity is null) lines.Add(DiskUsageDialogsMsg.IdentityUnverifiedSentenceText);
                if (evidence.Object?.LinkCount.Value is { } count && count > 1) lines.Add(DiskUsageDialogsMsg.LinksReportedText(Counted(count)));
            }
            if (path.Kind is AnalysisKind.File or AnalysisKind.Directory)
            {
                const int shown = 12;
                var facts = AnalysisAggregate.SelectComponents(evidence.Facts.ToArray());
                lines.Add(evidence.HasMoreFacts ? DiskUsageDialogsMsg.AllocationExceedsViewText
                    : DiskUsageDialogsMsg.ReportedAllocationText(DescribeAmount(AnalysisAggregate.CompatibleAllocation(facts))));
                foreach (var fact in facts.Take(shown))
                    lines.Add(Fmt.Parts(LocalizedText.Of(MessageArg.Text(fact.ComponentId, 88)), DescribeAmount(fact.Measurement), DiskUsageWindowMsg.ChargeBasisText(LocalizedText.Of(MessageArg.Text(fact.BasisId, 100)))));
                if (facts.Count > shown) lines.Add(DiskUsageDialogsMsg.ShowingComponentsText(shown, facts.Count));
                if (facts.Any(fact => fact.MayShareExtents)) lines.Add(DiskUsageDialogsMsg.MayShareExtentsText);
            }
            return Fmt.Lines([.. lines]);
        }

        private static LocalizedText DescribeAmount(AnalysisMeasurement? amount) => amount is { IsKnown: true, Value: { } bytes }
            ? DiskSpaceViewModel.ExactBytes(bytes)
            : amount is { State: not MeasurementState.Known } observed ? DiskSpaceViewModel.MeasurementLabel(observed.State) : DiskUsageMsg.UnavailableText;

        private static LocalizedText DescribeKind(AnalysisKind kind) => DiskSpaceViewModel.KindLabel(kind);

        private static TextBlock Text(string value, bool live = false)
        {
            var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
            if (live) AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
            return text;
        }
    }
}
