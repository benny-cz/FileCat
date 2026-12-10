using FileCat.Core.Content;
using FileCat.Core.Diagnostics;
using FileCat.Core.Edit;
using FileCat.Core.Resources;

namespace FileCat.Edits;

public sealed record EditPreparationResult(EditSessionRecord Session, bool Created);

/// <summary>
/// Creates one private edit under a host's device worker. The existing-session check is repeated after the mutation
/// owner is held, and every source read observes the host's cancellation/lifetime check. The caller retains its provider
/// read lease until this call returns and owns the returned session record.
/// </summary>
public static class EditSessionPreparation
{
    public static EditPreparationResult Prepare(ResourceProvider provider, Func<EditSessionRecord?> find,
        Func<ResourceProvider, CancellationToken, EditSessionRecord> create, Func<IDisposable?> acquireMutationOwner,
        Action check, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        check();
        var existing = find();
        check();
        if (existing is not null) return new(existing, false);

        using var owner = acquireMutationOwner();
        stop.ThrowIfCancellationRequested();
        check();
        existing = find();
        check();
        if (existing is not null) return new(existing, false);
        return new(create(new CheckedEditProvider(provider, check), stop), true);
    }

    private sealed class CheckedEditProvider(ResourceProvider inner, Action check) : ResourceProvider
    {
        public override string Scheme => inner.Scheme;
        public override string GetDisplayPath(Location location) => inner.GetDisplayPath(location);
        public override Location? GetParent(Location location) => inner.GetParent(location);
        public override Location? GetChildLocation(Location location, in EntryData entry) => inner.GetChildLocation(location, entry);
        public override LocationCapabilities GetCapabilities(Location location) => inner.GetCapabilities(location);
        public override Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct) =>
            inner.EnumerateAsync(location, sink, ct);

        public override IContentSource? OpenContent(ItemRef item)
        {
            check();
            var source = inner.OpenContent(item);
            if (source is null) { check(); return null; }
            try
            {
                check();
                return new CheckedEditContent(ProgressiveContent.Sequential(source)!, check);
            }
            catch
            {
                try { source.Dispose(); }
                catch (Exception ex) { AppLog.Warn("Could not close edit content after preparation failed", ex); }
                throw;
            }
        }
    }

    private sealed class CheckedEditContent(IContentSource inner, Action check) : IContentSource, IPartialContent
    {
        public string DisplayName => inner.DisplayName;
        public bool CanSeek => inner.CanSeek;
        public string? LocalPath => inner.LocalPath;
        public long Length { get { check(); long value = inner.Length; check(); return value; } }
        public ContentRevision? GetRevision() { check(); var value = inner.GetRevision(); check(); return value; }
        public IReadOnlyList<(long Offset, long Length)> MissingRanges => inner is IPartialContent partial ? partial.MissingRanges : [];
        public string? Caveat => inner is IPartialContent partial ? partial.Caveat : null;
        public int Read(long offset, Span<byte> buffer) { check(); int count = inner.Read(offset, buffer); check(); return count; }
        public void Dispose() => inner.Dispose();
    }
}
