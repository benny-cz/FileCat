using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using FileCat.App.Messages;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Operations;
using FileCat.Core.Resources;

namespace FileCat.App.Services;

/// <summary>The complete, captured scope for one drag. No file payload is published until all items convert.</summary>
internal static class DragExport
{
    internal const int MaxItems = 5000;
    // l10n: technical (the name of FileCat's own drag format)
    internal static readonly DataFormat<byte[]> OwnedDragFormat = OperatingSystem.IsWindows()
        ? DataFormat.CreateBytesPlatformFormat("filecat-owned-drag-v1")
        : DataFormat.CreateBytesApplicationFormat("filecat-owned-drag-v1");

    internal static Task<DragDropEffects> StartAsync(Window window, PointerPressedEventArgs press,
        IReadOnlyList<IStorageItem> items, byte[]? token = null)
    {
        const DragDropEffects allowed = DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link;
        if (OperatingSystem.IsWindows() && items.Count > 0 &&
            window.TryGetPlatformHandle() is { HandleDescriptor: "HWND", Handle: not 0 })
        {
            var paths = items.Select(item => item.TryGetLocalPath() ??
                throw Fault.New<InvalidOperationException>(ServicesMsg.DraggedItemHasNoPathText)).ToArray();
            return Task.FromResult(WindowsFileDrag.Start(press, paths, token, allowed));
        }

        var transfer = new DataTransfer();
        if (token is not null) transfer.Add(DataTransferItem.Create(OwnedDragFormat, token));
        foreach (var item in items) transfer.Add(DataTransferItem.CreateFile(item));
        return DragDrop.DoDragDropAsync(press, transfer, allowed);
    }

    internal sealed class Prepared(IReadOnlyList<string> paths, IReadOnlyList<IStorageItem> items,
        IReadOnlyList<string>? staged, string tempRoot, JobManager? jobs) : IDisposable
    {
        private bool _handedOff, _disposed;
        internal IReadOnlyList<string> Paths { get; } = paths;
        internal IReadOnlyList<IStorageItem> Items { get; } = items;
        internal bool IsStaged => staged is not null;
        internal bool CleanupDeferred { get; private set; }

        /// <summary>A receiving application may read staged files after the drag returns; startup sweep retires them.</summary>
        internal void Handoff() => _handedOff = true;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_handedOff) return;
            foreach (var item in Items) DisposeStorage(item);
            if (staged is not null) CleanupDeferred = !DiscardStaged(staged, tempRoot, jobs);
        }
    }

    internal static async Task<(Prepared? Transfer, LocalizedText? Refusal)> PrepareAsync(
        IReadOnlyList<ItemRef> selection, ProviderRegistry providers, IFileSystemOperations fileOperations,
        string tempRoot, Func<string, bool, Task<IStorageItem?>> convert, CancellationToken cancellationToken,
        JobManager? jobs = null)
    {
        int count = selection.Count;
        if (count == 0) return (null, null);
        if (count > MaxItems)
            return (null, Refuse(count, ServicesMsg.DragLimitText(MaxItems)));

        int local = selection.Count(item => item.FileSystemPath is not null);
        if (local is > 0 && local < count)
            return (null, Refuse(count, ServicesMsg.DragOfLocalAndOtherItemsText(local, count - local)));

        IReadOnlyList<string>? staged = null;
        IReadOnlyList<string> paths;
        bool stagingRetained = false;
        LocalizedText WithRetainedNotice(LocalizedText reason) => stagingRetained
            ? Fmt.Sentences(reason, ServicesMsg.PrivateStagingRemainsText) : reason;
        if (local == 0)
        {
            (IReadOnlyList<string>? Paths, LocalizedText? Refusal) outcome;
            try
            {
                outcome = await Task.Run(() =>
                {
                    using var owner = jobs?.BeginDirectMutation();
                    owner?.Verify();
                    var stagedCopy = DragStaging.Stage(selection, providers, fileOperations, tempRoot, cancellationToken);
                    owner?.Verify();
                    return (stagedCopy.Paths, stagedCopy.Refusal);
                }, cancellationToken);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return (null, Refuse(count, ServicesMsg.SelectedItemsNotStagedText(ErrorText.Describe(ex))));
            }
            if (cancellationToken.IsCancellationRequested)
            {
                if (outcome.Paths is not null) stagingRetained = !DiscardStaged(outcome.Paths, tempRoot, jobs);
                if (stagingRetained) throw Fault.New<IOException>(WithRetainedNotice(ServicesMsg.DragPreparationCanceledText));
                cancellationToken.ThrowIfCancellationRequested();
            }
            if (outcome.Paths is null)
                return (null, Refuse(count, outcome.Refusal ?? ServicesMsg.SelectedItemsCannotBeStagedText()));
            if (outcome.Paths.Count != count)
            {
                stagingRetained = !DiscardStaged(outcome.Paths, tempRoot, jobs);
                return (null, Refuse(count, WithRetainedNotice(ServicesMsg.StagingReturnedIncompleteSelectionText())));
            }
            staged = outcome.Paths;
            paths = staged;
        }
        else paths = selection.Select(item => item.FileSystemPath!).ToArray();

        var items = new List<IStorageItem>(count);
        IStorageItem? currentStorage = null;
        void Discard()
        {
            if (currentStorage is not null) DisposeStorage(currentStorage);
            foreach (var item in items) DisposeStorage(item);
            if (staged is not null) stagingRetained = !DiscardStaged(staged, tempRoot, jobs);
        }
        try
        {
            for (int i = 0; i < paths.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                bool folder = staged is null && selection[i].IsContainer;
                currentStorage = await convert(paths[i], folder);
                if (currentStorage is null || folder && currentStorage is not IStorageFolder || !folder && currentStorage is not IStorageFile ||
                    currentStorage.TryGetLocalPath() is not { } received ||
                    !string.Equals(PathUtil.NormalizeForCompare(received), PathUtil.NormalizeForCompare(paths[i]), PathUtil.SafetyComparison))
                {
                    Discard();
                    return (null, Refuse(count, WithRetainedNotice(ServicesMsg.StorageProviderCouldNotExposeItemText(PathValue.Local(paths[i])))));
                }
                items.Add(currentStorage);
                currentStorage = null;
            }
            return (new Prepared(paths, items, staged, tempRoot, jobs), null);
        }
        catch (OperationCanceledException)
        {
            Discard();
            if (stagingRetained) throw Fault.New<IOException>(WithRetainedNotice(ServicesMsg.DragPreparationCanceledText));
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Discard();
            return (null, Refuse(count, WithRetainedNotice(ServicesMsg.StorageProviderCouldNotPrepareItemsText(ErrorText.Describe(ex)))));
        }
    }

    private static LocalizedText Refuse(int count, LocalizedText reason) =>
        Fmt.Sentences(ServicesMsg.NoItemsDraggedText(count), reason);

    private static bool DiscardStaged(IReadOnlyList<string> paths, string tempRoot, JobManager? jobs)
    {
        try
        {
            using var owner = jobs?.BeginDirectMutation();
            owner?.Verify();
            DragStaging.Discard(paths, tempRoot);
            owner?.Verify();
            return paths.Count == 0 || !Directory.Exists(Path.GetDirectoryName(paths[0]));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        { return false; }
    }

    private static void DisposeStorage(IStorageItem item)
    {
        try { (item as IDisposable)?.Dispose(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }
}
