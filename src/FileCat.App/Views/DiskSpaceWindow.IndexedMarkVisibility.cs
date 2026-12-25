using System.Collections.Immutable;
using FileCat.App.Messages;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class IndexedSessionView
    {
        private ImmutableHashSet<ulong>? _visibilityMarks;
        private object? _visibilityOwner;
        private string? _visibilityScope;
        private AnalysisSelectionVisibility? _markVisibility;
        private LocalizedText? _visibilityError;
        private CancellationTokenSource? _markVisibilityCancel;
        private int _visibilityGeneration;
        private bool _visibilityRunning, _visibilityAgain;
        private void ScheduleMarkVisibility()
        {
            object owner = _grouping is { } groups ? groups : _explorer;
            string scope = _grouping is not null ? _grouping.OtherScopeKey ?? _groupKey ?? AnalysisTree.RootKey : _explorer.OtherScopeKey ?? (_scope == 0 ? AnalysisTree.RootKey : AnalysisTree.Key(_scope));
            if (!ReferenceEquals(_visibilityMarks, _selection.Marks) || !ReferenceEquals(_visibilityOwner, owner) || _visibilityScope != scope)
            {
                _visibilityMarks = _selection.Marks; _visibilityOwner = owner; _visibilityScope = scope;
                _markVisibility = null; _visibilityError = null; _visibilityGeneration++; _markVisibilityCancel?.Cancel();
                _visibilityAgain = _selection.Marks.Count != 0;
                if (_visibilityAgain && !_visibilityRunning && !_actualWork.HasUnconfirmedClose) _ = CountMarkVisibilityAsync();
            }
            RefreshMarkVisibilityText();
        }
        private void RefreshMarkVisibilityText()
        {
            if (_disposed) return;
            _recountMarks.IsVisible = _visibilityError is not null;
            _recountMarks.IsEnabled = !_actualWork.HasUnconfirmedClose;
            var selected = SelectionCounts(_selection.Marks.Count, _selection.Basket.Count);
            if (_selection.Marks.Count == 0) { _selectionSummary.Text = selected; return; }
            if (_markVisibility is not { } counts)
            {
                _selectionSummary.Text = Fmt.Sentences(selected, _visibilityError is { } error ? DiskUsageWindowMsg.MarkCountsUnavailableText(error) : DiskUsageWindowMsg.CountingMarksText);
                return;
            }
            int page = _list.Items.Cast<object>().Select(row => row is AnalysisHierarchyRow folder ? (ulong?)folder.Path.Id : row is AnalysisDatasetGroupRow member ? member.Member.Path.Id : null)
                .Where(id => id.HasValue && _selection.Marks.Contains(id.Value)).Distinct().Count();
            _selectionSummary.Text = Fmt.Sentences(selected, DiskUsageWindowMsg.MarksOnPageText(counts.InScope, page, counts.Elsewhere, counts.HiddenByFilter),
                counts.Missing == 0 ? null : DiskUsageWindowMsg.MarksAbsentText(counts.Missing));
        }
        private async Task CountMarkVisibilityAsync()
        {
            using var actualWork = _actualWork.Enter(); _visibilityRunning = true;
            try
            {
                while (_visibilityAgain && !_disposed && !_actualWork.HasUnconfirmedClose)
                {
                    _visibilityAgain = false; var marks = _visibilityMarks!; var owner = _visibilityOwner!;
                    int generation = _visibilityGeneration; ulong folder = _scope; string? groupKey = _groupKey;
                    using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_selectionLifetime.Token); _markVisibilityCancel = cancel;
                    try
                    {
                        var counts = owner is AnalysisDatasetGroupExplorer groups ? await groups.ClassifyMarksAsync(marks, groupKey, cancel.Token) :
                            await ((AnalysisDatasetExplorer)owner).ClassifyMarksAsync(marks, folder, cancel.Token);
                        cancel.Token.ThrowIfCancellationRequested(); if (_disposed || generation != _visibilityGeneration) continue;
                        if (counts.Identity != _source.Descriptor.Identity) throw Fault.New<InvalidOperationException>(DiskUsageWindowMsg.TheseMarkCountsBelongToAnotherText);
                        _markVisibility = counts; _visibilityError = null; RefreshMarkVisibilityText();
                    }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
                    catch (Exception error) when (Expected(error))
                    {
                        RememberViewCloseFailure(error);
                        if (!_disposed && generation == _visibilityGeneration) { _visibilityError = ErrorText.ForPeople(error); RefreshMarkVisibilityText(); }
                    }
                    finally { if (ReferenceEquals(_markVisibilityCancel, cancel)) _markVisibilityCancel = null; }
                }
            }
            finally { _visibilityRunning = false; }
        }
    }
}
