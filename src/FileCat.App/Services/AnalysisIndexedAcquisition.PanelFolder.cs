using FileCat.Core.Analysis;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Platform.Windows.Analysis;

namespace FileCat.App.Services;

internal sealed partial class AnalysisIndexedAcquisition
{
    /// <summary>
    /// Verifies the entry against the current filesystem and names it for the workspace: a file in its folder, a folder
    /// as itself, or with <paramref name="selectFolder"/> a folder in the folder that holds it (M-05), which works
    /// even when the folder itself cannot be listed.
    /// </summary>
    internal async Task<ItemRef> ReadPanelTargetAsync(SessionIdentity expected, ulong path, CancellationToken cancellation, bool selectFolder = false)
    {
        if (AnalysisAdmission.Refusal() is { } refusal) throw new InvalidOperationException(refusal);
        var runtime = await CaptureRuntimeBranchAsync(expected, path, cancellation, includeFile: true, selectFolder: selectFolder).ConfigureAwait(false);
        if (runtime.Session.IsPrivateAnalysisIdentity(runtime.Selection.SelectedFile?.ObservedIdentity))
            throw new AnalysisSourceChangedException();
        var target = await VerifyPanelTargetAsync(_services.Io, runtime.Location, runtime.Selection, cancellation).ConfigureAwait(false);
        lock (_gate) ObjectDisposedException.ThrowIf(_close is not null, this);
        return target;
    }

    internal async Task<PanelTarget?> CapturePanelTargetAsync(SessionIdentity revision, IReadOnlyList<RootBinding> roots,
        AnalysisPathMetadata path, Func<ulong, CancellationToken, Task<AnalysisPathMetadata>> read, CancellationToken cancellation)
    {
        string[] locations;
        lock (_gate)
        {
            if (_close is not null || _runtimeLocations.Length == 0 || _session is not { SourceCloseFailures: 0 } session ||
                !session.OwnsObservation(revision) || session.IsPrivateAnalysisIdentity(path.ObservedIdentity))
                return null;
            locations = _runtimeLocations;
        }

        try
        {
            // Read the same captured rows the user saw. The producer may move on to another revision while we verify.
            var selection = await ReadBranchSelectionAsync(roots, path, includeFile: true, read, cancellation).ConfigureAwait(false);
            return new(_services.Io, locations[RuntimeRootIndex(selection.Root, locations.Length)], selection);
        }
        catch (Exception error) when (UnavailablePanelTarget(error)) { return null; }
    }

    internal sealed class PanelTarget(DeviceIoScheduler io, string location, BranchSelection selection)
    {
        internal async Task<ItemRef?> TryVerifyAsync(CancellationToken cancellation)
        {
            if (AnalysisAdmission.Refusal() is not null) return null;
            try { return await VerifyPanelTargetAsync(io, location, selection, cancellation).ConfigureAwait(false); }
            catch (Exception error) when (UnavailablePanelTarget(error)) { return null; }
        }
    }

    private static bool UnavailablePanelTarget(Exception error) =>
        !AnalysisCloseUnconfirmedException.IsPresent(error) &&
        error is IOException or UnauthorizedAccessException or NotSupportedException;

    private static async Task<ItemRef> VerifyPanelTargetAsync(DeviceIoScheduler io, string location, BranchSelection selection,
        CancellationToken cancellation)
    {
        var branch = await OpenRuntimeBranchAsync(io, location, selection, cancellation).ConfigureAwait(false);
        ItemRef target;
        try
        {
            target = await AnalysisIo.Run(io, branch.IoDeviceKey,
                token => ReadTarget(branch, selection.SelectedFile, token), cancellation).ConfigureAwait(false);
        }
        finally { await AnalysisIo.ReleaseAsync(io, branch).ConfigureAwait(false); }

        cancellation.ThrowIfCancellationRequested();
        return target;
    }

    private static ItemRef ReadTarget(IAnalysisBackend branch, AnalysisPathMetadata? selected, CancellationToken cancellation)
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
        if (selected is null)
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
        if (current is not { MetadataState: MeasurementState.Known, Cloud: not true } || current.Kind != selected.Kind ||
            current.Kind is not (AnalysisKind.File or AnalysisKind.Directory) ||
            current.Identity != selected.ObservedIdentity || current.CreatedUtc != times.CreatedUtc ||
            current.CreatedPrecisionTicks != times.CreatedPrecisionTicks)
            throw new AnalysisSourceChangedException();

        branch.ValidateReadScope(branch.RootEntry);
        if (current.Kind == AnalysisKind.Directory)
            return new ItemRef(Location.FileSystem(folderPath), selected.Name, EntryKind.Directory, -1, current.ModifiedUtc?.UtcTicks ?? 0);
        long length = current.LogicalLength.Value is { } size && size <= (UInt128)long.MaxValue ? (long)size : -1;
        return new ItemRef(Location.FileSystem(folderPath), selected.Name, EntryKind.File, length, current.ModifiedUtc?.UtcTicks ?? 0);
    }
}
