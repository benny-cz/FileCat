using CommunityToolkit.Mvvm.ComponentModel;
using FileCat.App.Services;
using FileCat.Core.Listing;
using FileCat.Core.Selection;

namespace FileCat.App.ViewModels;

public sealed partial class TabViewModel
{
    private const int BackgroundQuickSearchFrom = 4096;
    private enum QuickSearchKey { Text, Backspace, Next, Previous }
    private readonly Queue<(QuickSearchKey Key, string Text)> _quickSearchKeys = new();
    private CancellationTokenSource? _quickSearchCancel;
    private Task? _quickSearchWork;
    private string? _quickSearchCandidate;
    private string? _pendingQuickSearchText;
    private EntryStore? _quickSearchRestoreStore;
    private int _quickSearchRestoreIndex = -1;
    private bool _quickSearchRestorePending;
    [ObservableProperty] private bool _isQuickSearchPending;

    public string? ShownQuickSearch => _pendingQuickSearchText ?? QuickSearch;
    public bool ShownQuickSearchNoMatch => QuickSearchNoMatch && !IsQuickSearchPending;
    public string QuickSearchNoMatchText => Services.Settings.QuickSearchHidesNonmatchingItems
        ? "  · No matching items" : "  · no name matches";
    public string QuickSearchFilterSummary => Services.Settings.QuickSearchHidesNonmatchingItems && QuickSearch is { Length: > 0 }
        ? $" · {Listing.VisibleCount:N0} of {Listing.TotalCount:N0} shown" +
          (Listing.GetMarkStats().HiddenByFilter is > 0 and var hidden ? $" · {Formatters.Plural(hidden, "mark", "marks")} hidden" : string.Empty)
        : string.Empty;

    partial void OnQuickSearchNoMatchChanged(bool value) => OnPropertyChanged(nameof(ShownQuickSearchNoMatch));
    partial void OnIsQuickSearchPendingChanged(bool value) => OnPropertyChanged(nameof(ShownQuickSearchNoMatch));

    /// <summary>The current scan/queue lifetime, for diagnostics; cancellation acknowledges before this finishes.</summary>
    internal Task QuickSearchWork => _quickSearchWork ?? Task.CompletedTask;

    /// <summary>
    /// Extends quick search, rejecting text that matches nothing. Large listings accept input for background
    /// processing; its answer and any subsequent keys apply in order without holding the window's thread.
    /// </summary>
    public bool QuickSearchType(string text)
    {
        if (_disposed) return false;
        if (QuickSearch is null && Services.Settings.QuickSearchHidesNonmatchingItems) RememberQuickSearchFocus();
        if (_quickSearchCancel is null && Listing.VisibleCount <= BackgroundQuickSearchFrom)
        {
            string candidate = (QuickSearch ?? string.Empty) + text;
            return ApplyQuickSearch(QuickSearchKey.Text, candidate, FindQuickMatch(candidate, 0, true));
        }
        QueueQuickSearch(QuickSearchKey.Text, text);
        return true;
    }

    public void QuickSearchBackspace()
    {
        if (QuickSearch is null || _disposed) return;
        if (_quickSearchCancel is not null || Listing.VisibleCount > BackgroundQuickSearchFrom)
        {
            QueueQuickSearch(QuickSearchKey.Backspace);
            return;
        }
        if (QuickSearch.Length == 0) { EndQuickSearch(); return; }
        string candidate = QuickSearch[..^1];
        ApplyQuickSearch(QuickSearchKey.Backspace, candidate, FindQuickMatch(candidate, 0, true));
    }

    public void QuickSearchCycle(bool forward)
    {
        if (_disposed || string.IsNullOrEmpty(QuickSearch) && _quickSearchCancel is null) return;
        var key = forward ? QuickSearchKey.Next : QuickSearchKey.Previous;
        if (_quickSearchCancel is not null || Listing.VisibleCount > BackgroundQuickSearchFrom)
        {
            QueueQuickSearch(key);
            return;
        }
        ApplyQuickSearch(key, QuickSearch!, FindQuickMatch(QuickSearch!, Listing.FocusedIndex + (forward ? 1 : -1), forward));
    }

    public void EndQuickSearch()
    {
        _quickSearchCancel?.Cancel();
        _quickSearchCancel = null;
        _quickSearchKeys.Clear();
        _quickSearchCandidate = null;
        IsQuickSearchPending = false;
        SetPendingQuickSearch(null);
        _quickSearchRestorePending = Listing.QuickNameFilter is not null &&
            ReferenceEquals(_quickSearchRestoreStore, Listing.Store) && _quickSearchRestoreIndex >= 0;
        QuickSearch = null;
        QuickSearchNoMatch = false;
        Listing.QuickNameFilter = null;
        OnPropertyChanged(nameof(QuickSearchFilterSummary));
        OnPropertyChanged(nameof(QuickSearchNoMatchText));
        if (!_quickSearchRestorePending) ForgetQuickSearchFocus();
    }

    private void QueueQuickSearch(QuickSearchKey key, string text = "")
    {
        QuickSearch ??= string.Empty;
        _quickSearchKeys.Enqueue((key, text));
        UpdatePendingQuickSearch();
        if (_quickSearchCancel is not null) return;
        var cancel = new CancellationTokenSource();
        _quickSearchCancel = cancel;
        _quickSearchWork = ProcessQuickSearchAsync(cancel);
    }

    private async Task ProcessQuickSearchAsync(CancellationTokenSource cancel)
    {
        IsQuickSearchPending = true;
        try
        {
            while (_quickSearchKeys.TryDequeue(out var input))
            {
                if (_disposed || !ReferenceEquals(_quickSearchCancel, cancel)) return;
                string accepted = QuickSearch ?? string.Empty;
                if (input.Key == QuickSearchKey.Backspace && accepted.Length == 0) { EndQuickSearch(); return; }
                string candidate = input.Key switch
                {
                    QuickSearchKey.Text => accepted + input.Text,
                    QuickSearchKey.Backspace => accepted[..^1],
                    _ => accepted,
                };
                _quickSearchCandidate = candidate;
                UpdatePendingQuickSearch();
                bool forward = input.Key != QuickSearchKey.Previous;
                int start = input.Key is QuickSearchKey.Next or QuickSearchKey.Previous
                    ? Listing.FocusedIndex + (forward ? 1 : -1) : 0;
                if (candidate.Length == 0)
                {
                    ApplyQuickSearch(input.Key, candidate, -1);
                }
                else
                {
                    ListingModel.VisibleSearchResult result;
                    do
                    {
                        // A refresh or view change may retire the captured rows. Keep the user's key, but search
                        // the current display order before applying it. Navigation/Esc/closure cancel the queue.
                        start = input.Key is QuickSearchKey.Next or QuickSearchKey.Previous
                            ? Listing.FocusedIndex + (forward ? 1 : -1) : 0;
                        result = await Listing.FindVisibleAsync(start, forward, QuickMatcher(candidate), cancel.Token);
                        if (_disposed || cancel.IsCancellationRequested || !ReferenceEquals(_quickSearchCancel, cancel)) return;
                    } while (!result.IsCurrent);
                    ApplyQuickSearch(input.Key, candidate, result.Row);
                }
                _quickSearchCandidate = null;
                UpdatePendingQuickSearch();
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!_disposed && ReferenceEquals(_quickSearchCancel, cancel))
            {
                EndQuickSearch();
                Banner = "Quick search could not finish: " + ex.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_quickSearchCancel, cancel))
            {
                _quickSearchCancel = null;
                _quickSearchCandidate = null;
                IsQuickSearchPending = false;
                SetPendingQuickSearch(null);
            }
            cancel.Dispose();
        }
    }

    private bool ApplyQuickSearch(QuickSearchKey key, string candidate, int row)
    {
        bool filterRows = Services.Settings.QuickSearchHidesNonmatchingItems;
        if (key == QuickSearchKey.Text && row < 0 && !filterRows)
        {
            QuickSearchNoMatch = true;
            QuickSearch ??= string.Empty;
            return false;
        }
        if (key is QuickSearchKey.Text or QuickSearchKey.Backspace)
        {
            if (filterRows && key == QuickSearchKey.Backspace && candidate.Length == 0)
            {
                EndQuickSearch();
                return true;
            }
            QuickSearch = candidate;
            QuickSearchNoMatch = filterRows && candidate.Length > 0 && row < 0;
            if (filterRows) Listing.QuickNameFilter = candidate.Length == 0 ? null : QuickMatcher(candidate);
            OnPropertyChanged(nameof(QuickSearchFilterSummary));
        }
        if (row >= 0) Listing.SetFocus(row);
        return true;
    }

    private int FindQuickMatch(string text, int start, bool forward) =>
        text.Length == 0 ? -1 : Listing.FindVisible(start, forward, QuickMatcher(text));

    private ListingModel.NameMatch QuickMatcher(string text)
    {
        bool wildcard = text.Contains('*') || text.Contains('?');
        bool anywhere = Services.Settings.QuickSearchMatchAnywhere;
        string pattern = wildcard ? text.TrimEnd('*') + "*" : text;
        var comparison = System.Text.Ascii.IsValid(text) ? StringComparison.OrdinalIgnoreCase : StringComparison.CurrentCultureIgnoreCase;
        return name => wildcard ? Wildcard.IsMatch(name, pattern)
            : anywhere ? name.Contains(text, comparison) : name.StartsWith(text, comparison);
    }

    private void RememberQuickSearchFocus()
    {
        _quickSearchRestoreStore = Listing.Store;
        _quickSearchRestoreIndex = Listing.FocusedStoreIndex;
        _quickSearchRestorePending = false;
    }

    private void ForgetQuickSearchFocus()
    {
        _quickSearchRestoreStore = null;
        _quickSearchRestoreIndex = -1;
        _quickSearchRestorePending = false;
    }

    /// <summary>Apply a Settings change to an already active transient query.</summary>
    internal void RefreshQuickSearchFilter()
    {
        if (_disposed) return;
        if (Services.Settings.QuickSearchHidesNonmatchingItems && QuickSearch is { Length: > 0 } query)
        {
            if (Listing.QuickNameFilter is null) RememberQuickSearchFocus();
            Listing.QuickNameFilter = QuickMatcher(query);
        }
        else
        {
            Listing.QuickNameFilter = null;
            if (!Services.Settings.QuickSearchHidesNonmatchingItems) ForgetQuickSearchFocus();
        }
        OnPropertyChanged(nameof(QuickSearchFilterSummary));
        OnPropertyChanged(nameof(QuickSearchNoMatchText));
    }

    private void OnQuickSearchListingChanged(ListingChange change)
    {
        if ((change & (ListingChange.Rows | ListingChange.State | ListingChange.Reset | ListingChange.Marks)) == 0) return;
        if (_quickSearchRestorePending && Listing.AppliedViewSpecVersion == Listing.ViewSpecVersion)
        {
            int index = ReferenceEquals(_quickSearchRestoreStore, Listing.Store)
                ? Listing.GetVisibleIndex(_quickSearchRestoreIndex) : -1;
            ForgetQuickSearchFocus();
            if (index >= 0) Listing.SetFocus(index);
        }
        if (Listing.QuickNameFilter is not null && Listing.AppliedViewSpecVersion == Listing.ViewSpecVersion &&
            QuickSearch is { Length: > 0 })
            QuickSearchNoMatch = Listing.VisibleCount == 0;
        OnPropertyChanged(nameof(QuickSearchFilterSummary));
    }

    private void UpdatePendingQuickSearch()
    {
        string shown = _quickSearchCandidate ?? QuickSearch ?? string.Empty;
        foreach (var input in _quickSearchKeys)
        {
            if (input.Key == QuickSearchKey.Text) shown += input.Text;
            else if (input.Key == QuickSearchKey.Backspace && shown.Length > 0) shown = shown[..^1];
        }
        SetPendingQuickSearch(shown);
    }

    private void SetPendingQuickSearch(string? text)
    {
        if (_pendingQuickSearchText == text) return;
        _pendingQuickSearchText = text;
        OnPropertyChanged(nameof(ShownQuickSearch));
    }
}
