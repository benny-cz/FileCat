using FileCat.Core.Analysis;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Analysis;

namespace FileCat.App.Services;

internal sealed partial class AnalysisIndexedAcquisition
{
    internal async Task<ItemRef> ReadPanelTargetAsync(SessionIdentity expected, ulong path, CancellationToken cancellation)
    {
        if (AnalysisAdmission.Refusal() is { } refusal) throw new InvalidOperationException(refusal);
        var runtime = await CaptureRuntimeBranchAsync(expected, path, cancellation, includeFile: true).ConfigureAwait(false);
        var branch = await OpenRuntimeBranchAsync(runtime, cancellation).ConfigureAwait(false);
        ItemRef target;
        try
        {
            target = await AnalysisIo.Run(_services.Io, branch.IoDeviceKey,
                token => ReadTarget(branch, runtime, token), cancellation).ConfigureAwait(false);
        }
        finally { await AnalysisIo.ReleaseAsync(_services.Io, branch).ConfigureAwait(false); }

        cancellation.ThrowIfCancellationRequested();
        lock (_gate) ObjectDisposedException.ThrowIf(_close is not null, this);
        return target;
    }

    internal async Task<ItemRef?> TryReadPanelTargetAsync(SessionIdentity expected, ulong path, CancellationToken cancellation)
    {
        try { return await ReadPanelTargetAsync(expected, path, cancellation).ConfigureAwait(false); }
        catch (Exception error) when (!AnalysisCloseUnconfirmedException.IsPresent(error) &&
            error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Stale or unsupported rows still belong to the result selection as recorded observations.
            return null;
        }
    }

    private static ItemRef ReadTarget(IAnalysisBackend branch, RuntimeBranch runtime, CancellationToken cancellation)
    {
        branch.ValidateReadScope(branch.RootEntry);
        string folderPath = RuntimeReopenLocator(branch);
        PathUtil.RefuseAmbiguousUnixName(folderPath);
        if (OperatingSystem.IsWindows())
        {
            string root = Path.GetPathRoot(folderPath)!;
            if (folderPath[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)
                .Any(name => PathUtil.ValidateNewName(name) is not null))
                throw new NotSupportedException("The containing folder has no ordinary Windows path.");
        }
        if (runtime.Selection.SelectedFile is not { } selected)
            return ItemRef.ForFileSystemPath(folderPath, EntryKind.Directory);

        PathUtil.RefuseAmbiguousUnixName(selected.Name);
        if (PathUtil.ValidateNewName(selected.Name) is not null ||
            !selected.RawName.AsSpan().SequenceEqual(AnalysisRawNames.Encode(selected.NameEncoding, selected.Name)))
            throw new NotSupportedException("The selected file has no lossless filesystem name.");

        cancellation.ThrowIfCancellationRequested();
        var current = branch switch
        {
            WindowsAnalysisBackend windows => windows.ReadPanelChild(selected.Name),
            UnixAnalysisBackend unix => unix.ReadPanelChild(selected.Name),
            _ => throw new NotSupportedException("This source has no qualified live file binding.")
        };
        var times = selected.Times!;
        if (current is not { Kind: AnalysisKind.File, MetadataState: MeasurementState.Known, Cloud: not true } ||
            current.Identity != selected.ObservedIdentity || current.CreatedUtc != times.CreatedUtc ||
            current.CreatedPrecisionTicks != times.CreatedPrecisionTicks || runtime.Session.IsPrivateAnalysisEntry(current))
            throw new AnalysisSourceChangedException();

        branch.ValidateReadScope(branch.RootEntry);
        long length = current.LogicalLength.Value is { } size && size <= (UInt128)long.MaxValue ? (long)size : -1;
        return new ItemRef(Location.FileSystem(folderPath), selected.Name, EntryKind.File, length, current.ModifiedUtc?.UtcTicks ?? 0);
    }
}
