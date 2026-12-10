using System.Runtime.ExceptionServices;
using FileCat.Core.Content;
using FileCat.Core.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;
using FileCat.Core.Threading;

namespace FileCat.Core.Compare;

/// <summary>Directory comparisons share the device workers with listings and viewers.</summary>
public sealed class ComparisonIo(DeviceIoScheduler io, ProviderRegistry providers)
{
    private void Check(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (io.IsStopped) throw new OperationCanceledException("Comparison admission stopped.");
    }

    private async Task<T> Run<T>(ResourceProvider provider, Location location, CancellationToken ct, Func<T> work)
    {
        Check(ct);
        // Do not cancel the wait for an active call: its content and buffers remain owned until it returns.
        // Cancellation is checked before queued calls start, and at the boundary after every completed call.
        T value = await io.Run(provider.GetDeviceKey(location), IoPriority.Normal, _ => { Check(ct); return work(); }).ConfigureAwait(false);
        Check(ct);
        return value;
    }

    private async Task<IContentSource?> Open(ResourceProvider provider, ItemRef item, ArchiveReadOperation operation)
    {
        var ct = operation.CancellationToken;
        Check(ct);
        var source = await io.Run(provider.GetDeviceKey(item.Parent), IoPriority.Normal, workerToken =>
        {
            Check(ct);
            return ArchiveReadOperation.OpenContent(provider, item, operation, null, out _);
        }).ConfigureAwait(false);
        try { Check(ct); return source; }
        catch
        {
            try { source?.Dispose(); }
            catch (Exception ex) { AppLog.Warn("Could not close comparison content after admission stopped", ex); }
            throw;
        }
    }

    public Task<bool?> ContentEqualAsync(ItemRef left, ItemRef right, CancellationToken ct) =>
        ContentEqualAsync(left, right, new ArchiveReadOperation(ct));

    internal async Task<bool?> ContentEqualAsync(ItemRef left, ItemRef right, ArchiveReadOperation operation)
    {
        var ct = operation.CancellationToken;
        var lp = providers.For(left.Parent);
        var rp = providers.For(right.Parent);
        IContentSource? a = null, b = null;
        ExceptionDispatchInfo? originalFailure = null;
        bool? result = null;
        try
        {
            a = await Open(lp, left, operation).ConfigureAwait(false);
            if (a is not null)
            {
                b = await Open(rp, right, operation).ConfigureAwait(false);
                if (b is not null)
                    result = await DirectoryCompare.ContentEqualAsync(() => Run(lp, left.Parent, ct, () => DirectoryCompare.ReadState(a, ct)),
                        () => Run(rp, right.Parent, ct, () => DirectoryCompare.ReadState(b, ct)),
                        (offset, buffer, start) => Run(lp, left.Parent, ct, () => a.Read(offset, buffer.AsSpan(start))),
                        (offset, buffer, start) => Run(rp, right.Parent, ct, () => b.Read(offset, buffer.AsSpan(start))), ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) { originalFailure = ExceptionDispatchInfo.Capture(ex); }
        // Report the selected failure through the task's ordinary completion path, after both owners retire.
        // In particular, do not throw a standalone close failure from an async finally during continuation unwinding.
        Exception? closeFailure = null;
        void Close(IContentSource? source)
        {
            try { source?.Dispose(); }
            catch (Exception ex)
            {
                // Retire both owners, but keep the operation error (or the first standalone close error).
                if (originalFailure is null && closeFailure is null) closeFailure = ex;
                else AppLog.Warn("Could not close comparison content after an earlier failure", ex);
            }
        }
        Close(b);
        Close(a);
        originalFailure?.Throw();
        if (closeFailure is not null) ExceptionDispatchInfo.Capture(closeFailure).Throw();
        return result;
    }

    public Task<bool> EnumerateAsync(ResourceProvider provider, Location location, IEnumerationSink sink, CancellationToken ct)
        => Run(provider, location, ct, () => { provider.EnumerateAsync(location, sink, ct).GetAwaiter().GetResult(); return true; });

    public Task<FolderContents?> ReadFolderContentsAsync(Location inside, CancellationToken ct)
        => Run(providers.For(inside), inside, ct, () => FolderContents.Read(inside.Path, ct));

    /// <summary>The review of an item on one side only, for a removal to check (it reads the item's bytes), on that device's worker.</summary>
    public Task<T> ReviewAsync<T>(ResourceProvider provider, Location folder, Func<T> review, CancellationToken ct)
        => Run(provider, folder, ct, review);

    /// <summary>The same, on the worker of the folder's own provider.</summary>
    public Task<T> ReviewAsync<T>(Location folder, Func<T> review, CancellationToken ct)
        => Run(providers.For(folder), folder, ct, review);
}
