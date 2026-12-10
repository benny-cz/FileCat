using FileCat.Core.Edit;
using FileCat.Core.Resources;

namespace FileCat.Edits;

/// <summary>
/// A discard confirmation is bound to the exact working-copy review. Invoke Execute while holding the host's mutation
/// admission: it re-reads the bytes immediately before deletion. Null means the review became stale and nothing was
/// discarded. A partial result is reported to the person for recovery.
/// </summary>
public sealed record EditDiscardReview(EditSessionRecord Session, EditWorkingReview Working)
{
    public bool CanConfirm => Working.State != EditState.Unavailable;

    public EditDiscardResult? Execute(EditSessionStore store, ResourceProvider provider, Action? check = null,
        CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        check?.Invoke();
        if (!CanConfirm) return null;
        var current = store.ReviewWorking(Session, provider, check);
        if (current != Working) return null;
        stop.ThrowIfCancellationRequested();
        check?.Invoke();
        return store.DiscardReviewed(Session, current, stop, check);
    }
}
