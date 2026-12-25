using System.Globalization;
using FileCat.App.Messages;
using FileCat.Core.Analysis;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Threading;
using FileCat.Platform.Windows.Analysis;

namespace FileCat.App.Services;

internal sealed partial class AnalysisIndexedAcquisition
{
    internal bool HasRuntimeBranchContext
    {
        get
        {
            lock (_gate)
                return _close is null && _session is { Completion.IsCompletedSuccessfully: true, SourceCloseFailures: 0, HasFinishedObservations: true } &&
                    _runtimeLocations.Length != 0;
        }
    }

    /// <summary>
    /// Starts a separate scan containing only a directory from this runtime's own
    /// completed observations. Neither view text nor a saved locator can supply
    /// a new root. The branch acquires its own native handle and private store.
    /// </summary>
    internal async Task<AnalysisIndexedAcquisition> BeginBranchRefreshAsync(SessionIdentity expected, ulong directory,
        IProgress<AnalysisProgress>? progress = null, CancellationToken cancellation = default,
        Action<string>? preparationDeviceChanged = null)
    {
        var runtime = await CaptureRuntimeBranchAsync(expected, directory, cancellation).ConfigureAwait(false);
        var next = await PrepareRescanAsync(this, cancellation, preparationDeviceChanged).ConfigureAwait(false);
        // A branch has a different root set and separate totals. It can coexist
        // with the original analysis and leaves its full-scan successor available.
        next._rescanPredecessor = null;
        IAnalysisBackend? branch = null;
        try
        {
            branch = await OpenRuntimeBranchAsync(_services.Io, runtime.Location, runtime.Selection, cancellation,
                preparationDeviceChanged).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            lock (_gate) ObjectDisposedException.ThrowIf(_close is not null, this);
            next.Start([branch], progress, runtime.Components, runtime.Session.ExclusionsForBranch(runtime.RootIndex, runtime.Selection.Children));
            branch = null;
            return next;
        }
        catch (Exception failure)
        {
            var closing = new List<Task> { next.DisposeAsync().AsTask() };
            if (branch is not null) closing.Add(AnalysisIo.ReleaseAsync(_services.Io, branch));
            try { await Task.WhenAll(closing).ConfigureAwait(false); }
            catch (Exception close) when (AnalysisCloseUnconfirmedException.IsPresent(close))
            { throw new AnalysisCloseUnconfirmedException(new AggregateException(failure, close)); }
            throw;
        }
    }

    private sealed record RuntimeBranch(AnalysisSession Session, AnalysisComponentPreset Components, BranchSelection Selection,
        int RootIndex, string Location);

    private async Task<RuntimeBranch> CaptureRuntimeBranchAsync(SessionIdentity expected, ulong path, CancellationToken cancellation, bool includeFile = false,
        bool selectFolder = false)
    {
        AnalysisSession session;
        string[] locations;
        AnalysisComponentPreset components;
        lock (_gate)
        {
            if (!HasRuntimeBranchContext) throw Fault.New<InvalidOperationException>(DiskUsageServicesMsg.WaitLiveAnalysisItsSourceCleanupText);
            session = _session!;
            locations = (string[])_runtimeLocations.Clone();
            components = _runtimeComponents;
        }

        var selection = await CaptureBranchAsync(session, expected, path, includeFile, cancellation, selectFolder).ConfigureAwait(false);
        int index = RuntimeRootIndex(selection.Root, locations.Length);
        return new(session, components, selection, index, locations[index]);
    }

    private static int RuntimeRootIndex(RootBinding root, int count)
    {
        if (!int.TryParse(root.Id, NumberStyles.None, CultureInfo.InvariantCulture, out int ordinal) ||
            ordinal < 1 || ordinal > count || ordinal.ToString(CultureInfo.InvariantCulture) != root.Id)
            throw Fault.New<NotSupportedException>(DiskUsageServicesMsg.RecordedFolderHasNoVerifiedRuntimeText);
        return ordinal - 1;
    }

    private static async Task<IAnalysisBackend> OpenRuntimeBranchAsync(DeviceIoScheduler io, string location,
        BranchSelection selection, CancellationToken cancellation, Action<string>? preparationDeviceChanged = null)
    {
        IAnalysisBackend? parent = null;
        IAnalysisBackend? branch = null;
        try
        {
            var device = PathUtil.GetDeviceKey(location);
            preparationDeviceChanged?.Invoke(device);
            parent = await AnalysisIo.Run(io, device, _ => PrepareRoot(location), cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if (parent.Root.Assurance != IdentityAssurance.Verified || parent.Root.Scheme != selection.Root.Scheme ||
                parent.Root.NameRules != selection.Root.NameRules || parent.Root.TraversalBoundary != selection.Root.TraversalBoundary ||
                parent.Root.CanonicalLocator != selection.Root.CanonicalLocator || parent.Root.SourceIdentity != selection.Root.SourceIdentity)
                throw new AnalysisSourceChangedException();

            selection.RootComponent.RequireMatch(parent.RootEntry);
            if (selection.Children.Length == 0)
            {
                branch = parent;
                parent = null;
            }
            else
            {
                var opened = parent;
                branch = await AnalysisIo.Run(io, device, token => opened switch
                {
                    WindowsAnalysisBackend windows => (IAnalysisBackend)windows.OpenBranch(selection.Children, token),
                    UnixAnalysisBackend unix => unix.OpenBranch(selection.Children, token),
                    _ => throw Fault.New<NotSupportedException>(DiskUsageServicesMsg.ThisSourceHasNoQualifiedBranchText)
                }, cancellation).ConfigureAwait(false);
                var retainedParent = parent;
                parent = null;
                await AnalysisIo.ReleaseAsync(io, retainedParent).ConfigureAwait(false);
            }

            cancellation.ThrowIfCancellationRequested();
            var openedBranch = branch;
            branch = null;
            return openedBranch;
        }
        catch (Exception failure)
        {
            var closing = new List<Task>();
            if (parent is not null) closing.Add(AnalysisIo.ReleaseAsync(io, parent));
            if (branch is not null) closing.Add(AnalysisIo.ReleaseAsync(io, branch));
            try { await Task.WhenAll(closing).ConfigureAwait(false); }
            catch (Exception close) when (AnalysisCloseUnconfirmedException.IsPresent(close))
            { throw new AnalysisCloseUnconfirmedException(new AggregateException(failure, close)); }
            throw;
        }
    }

    internal sealed record BranchSelection(RootBinding Root, AnalysisBranchComponent RootComponent, AnalysisBranchComponent[] Children,
        AnalysisPathMetadata? SelectedFile);

    private static async Task<BranchSelection> CaptureBranchAsync(AnalysisSession session, SessionIdentity expected, ulong selected,
        bool includeFile, CancellationToken cancellation, bool selectFolder = false)
    {
        cancellation.ThrowIfCancellationRequested();
        if (selected == 0) throw Fault.New<InvalidOperationException>(DiskUsageServicesMsg.ChooseObservedEntryAnalysisText);

        if (session.DatasetDescriptor is not null)
        {
            await using var dataset = await session.AcquireDatasetAsync(cancellation).ConfigureAwait(false)
                ?? throw Fault.New<InvalidOperationException>(DiskUsageServicesMsg.CompletedRecordedAnalysisUnavailableText);
            var descriptor = dataset.Descriptor;
            return await ReadAsync(descriptor.Identity, descriptor.Phase, descriptor.Roots, dataset.ReadPathAsync).ConfigureAwait(false);
        }

        using var lease = session.AcquireSnapshot();
        var snapshot = lease.Snapshot;
        return await ReadAsync(snapshot.Identity, snapshot.Phase, snapshot.Roots, (id, _) =>
        {
            // Runtime snapshots are ordered by path ID. Lookup never loads or
            // reindexes the full namespace to recover a folder's ancestry.
            int low = 0, high = snapshot.Nodes.Length - 1;
            while (low <= high)
            {
                int middle = low + (high - low) / 2;
                var node = snapshot.Nodes[middle];
                if (node.Id == id) return Task.FromResult(AnalysisPathMetadata.From(node));
                if (node.Id < id) low = middle + 1;
                else high = middle - 1;
            }
            throw Fault.New<InvalidOperationException>(DiskUsageServicesMsg.CapturedEntryUnavailableCompletedAnalysisText);
        }).ConfigureAwait(false);

        async Task<BranchSelection> ReadAsync(SessionIdentity actual, AnalysisPhase phase, IReadOnlyList<RootBinding> roots,
            Func<ulong, CancellationToken, Task<AnalysisPathMetadata>> read)
        {
            if (phase != AnalysisPhase.Finished || actual.SessionId != expected.SessionId || actual.Epoch != expected.Epoch ||
                actual.Revision != expected.Revision)
                throw Fault.New<InvalidOperationException>(DiskUsageServicesMsg.ChooseEntryFinishedObservationRevisionText);

            return await ReadBranchSelectionAsync(roots, await read(selected, cancellation).ConfigureAwait(false), includeFile,
                read, cancellation, selectFolder).ConfigureAwait(false);
        }
    }

    private static async Task<BranchSelection> ReadBranchSelectionAsync(IReadOnlyList<RootBinding> roots,
        AnalysisPathMetadata path, bool includeFile, Func<ulong, CancellationToken, Task<AnalysisPathMetadata>> read,
        CancellationToken cancellation, bool selectFolder = false)
    {
        // The selected file, or with selectFolder a folder (M-05), is verified as a child of the branch's folder.
        AnalysisPathMetadata? selectedFile = null;
        if (includeFile && (path.Kind == AnalysisKind.File || selectFolder && path.Kind == AnalysisKind.Directory))
        {
            bool file = path.Kind == AnalysisKind.File;
            if (path.ParentId == 0)
                throw Fault.New<NotSupportedException>(file ? DiskUsageServicesMsg.RevealThisFileFromAnalysisItsText
                    : DiskUsageServicesMsg.ThisScannedFolderItselfAnalyzeFolderText);
            if (path.ParentId >= path.Id || !path.IncludedByPolicy || path.MetadataState != MeasurementState.Known ||
                path.Cloud == true || path.ObservedIdentity is null ||
                path.Times is not { CreatedUtc: not null, CreatedPrecisionTicks: not null })
                throw Fault.New<NotSupportedException>(file ? DiskUsageServicesMsg.FileLacksVerifiedIdentityCreationTimeText
                    : DiskUsageServicesMsg.FolderLacksVerifiedIdentityCreationTimeText);
            selectedFile = path.RawName.IsDefaultOrEmpty
                ? path with { RawName = [.. AnalysisRawNames.Encode(path.NameEncoding, path.Name)] }
                : path;
            path = await read(path.ParentId, cancellation).ConfigureAwait(false);
            if (path.RootId != selectedFile.RootId) throw new AnalysisSourceChangedException();
        }
        var root = roots.SingleOrDefault(item => item.Id == path.RootId);
        if (root is not { Scheme: "file", Kind: AnalysisKind.Directory, Assurance: IdentityAssurance.Verified,
                Disposition: AnalysisRootDisposition.Active, ObservedObjectIdentity: not null, SourceIdentity: not null })
            throw Fault.New<NotSupportedException>(DiskUsageServicesMsg.ThisLocationHasNoQualifiedLiveText);

        var chain = new List<AnalysisBranchComponent>();
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            if (path.RootId != root.Id || path.Kind != AnalysisKind.Directory || !path.IncludedByPolicy ||
                path.MetadataState != MeasurementState.Known || path.Cloud == true || path.ObservedIdentity is null ||
                path.Times is not { CreatedUtc: { } created, CreatedPrecisionTicks: { } precision })
                throw Fault.New<NotSupportedException>(DiskUsageServicesMsg.ThisBranchLacksVerifiedIdentityCreationText);

            var component = new AnalysisBranchComponent(path.Name, path.ObservedIdentity, created, precision);
            if (path.ParentId == 0)
            {
                if (path.ObservedIdentity != root.ObservedObjectIdentity) throw new AnalysisSourceChangedException();
                chain.Reverse();
                if (chain.Count != 0) AnalysisBranchComponent.Validate(chain, OperatingSystem.IsWindows());
                return new(root, component, chain.ToArray(), selectedFile);
            }

            if (chain.Count >= AnalysisBranchComponent.MaximumDepth || path.ParentId >= path.Id)
                throw Fault.New<NotSupportedException>(DiskUsageServicesMsg.ThisBranchExceedsQualifiedAncestryLimitText);
            byte[] textBytes = AnalysisRawNames.Encode(path.NameEncoding, path.Name);
            if (!path.RawName.IsDefaultOrEmpty && !path.RawName.AsSpan().SequenceEqual(textBytes))
                throw Fault.New<NotSupportedException>(DiskUsageServicesMsg.BranchHasRawNameThatCannotText);
            chain.Add(component);
            path = await read(path.ParentId, cancellation).ConfigureAwait(false);
        }
    }
}
