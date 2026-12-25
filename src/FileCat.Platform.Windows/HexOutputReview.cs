using System.ComponentModel;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Archives;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
using FileCat.Platform.Windows.Shell;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

internal enum HexOutputKind { SaveAs, Patch }

/// <summary>Owns one frozen overlay and, for EFS-derived content, the exact destination folder through publication.</summary>
internal sealed class HexOutputReview : IDisposable
{
    private readonly HexContentContributor _origin;
    private readonly LocalIconFileLease? _folder;
    private readonly string _destinationLeaf, _temporaryLeaf;
    private readonly HexOutputKind _kind;
    private bool _approved, _attempted, _disposed;

    internal ProtectedHexFile Source { get; }
    internal HexPatchOverlay Overlay { get; }
    internal IReadOnlyList<HexPatchRange> Ranges { get; }
    internal string Destination { get; }
    internal string Temporary { get; }
    internal bool NeedsEfsConsent { get; }
    internal DestinationPathReview? ReviewedDestination { get; }

    internal static HexOutputReview Prepare(ProtectedHexFile source, HexPatchOverlay overlay, string destination, HexOutputKind kind)
    {
        string full = Path.GetFullPath(destination);
        if (File.Exists(full) || Directory.Exists(full)) throw DestinationExists(kind);
        var origin = source.CaptureHexOrigin();
        overlay.IncludeContributor(origin);
        var snapshot = overlay.FreezeForPersistence();
        try { return new(source, overlay, full, origin, snapshot, kind); }
        catch { overlay.FinishSave(false); throw; }
    }

    private HexOutputReview(ProtectedHexFile source, HexPatchOverlay overlay, string destination, HexContentContributor origin,
        HexSaveSnapshot snapshot, HexOutputKind kind)
    {
        Source = source;
        Overlay = overlay;
        _origin = origin;
        _kind = kind;
        Ranges = snapshot.Ranges;
        Destination = destination;
        _destinationLeaf = Path.GetFileName(destination);
        string directory = Path.GetDirectoryName(destination) ?? throw Fault.New<IOException>(WindowsMsg.ChooseDestinationInsideFolderText);
        // l10n: technical (the start of a temporary file's name)
        string prefix = kind == HexOutputKind.SaveAs ? ".filecat-hex-" : ".filecat-patch-";
        // l10n: technical (the name of a temporary file)
        _temporaryLeaf = prefix + Guid.NewGuid().ToString("N") + ".tmp";
        Temporary = Path.Join(directory, _temporaryLeaf);
        if (kind == HexOutputKind.Patch && Ranges.Count == 0) throw Fault.New<IOException>(WindowsMsg.ThereNoModifiedBytesToExportText);
        if (snapshot.Contributors.IsDefaultOrEmpty || snapshot.Contributors.Any(contributor =>
            contributor.Protection == HexEfsOriginState.Unknown || string.IsNullOrEmpty(contributor.Identity)))
            throw Fault.New<IOException>(WindowsMsg.HexOutputProtectionUnknownText(kind));
        NeedsEfsConsent = snapshot.Contributors.Any(contributor => contributor.Protection == HexEfsOriginState.Efs);
        if (!NeedsEfsConsent)
        {
            if (OperatingSystem.IsLinux())
            {
                ReviewedDestination = DestinationPathReview.Capture(directory, new UnixFileOperations(), () => { });
                if (ReviewedDestination.CreatesDirectory)
                    throw Fault.New<IOException>(WindowsMsg.SaveAsNeedsExistingDestinationFolderText);
            }
            return;
        }
        if (!StoragePaths.IsOrdinaryLocalPath(destination) || SafeNames.Validate(_destinationLeaf) is not null)
            throw Fault.New<IOException>(WindowsMsg.ChooseOrdinaryLocalDestinationEfsDerivedText);
        _folder = LocalIconFileLease.TryOpenPlainDirectory(directory) ??
            throw Fault.New<IOException>(WindowsMsg.EfsDerivedOutputFolderCouldNotText);
    }

    internal void ApproveEfsExport()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!NeedsEfsConsent || _attempted) throw Fault.New<InvalidOperationException>(WindowsMsg.OpenNewEfsExportReviewText);
        _approved = true;
    }

    internal void Begin(HexOutputKind kind, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_attempted || _kind != kind) throw Fault.New<InvalidOperationException>(WindowsMsg.OpenNewReviewThisOutputActionText);
        _attempted = true;
        if (NeedsEfsConsent && !_approved) throw Fault.New<IOException>(WindowsMsg.HexOutputNeedsApprovalText(_kind));
        ct.ThrowIfCancellationRequested();
        Source.ValidateForSave(Ranges);
        RequireSourceProtection();
    }

    internal TResult PublishBound<TResult>(Func<FileStream, TResult> write, CancellationToken ct)
    {
        if (_folder is null || !_attempted || !_approved) throw Fault.New<InvalidOperationException>(WindowsMsg.EfsOutputNotApprovedText);
        SafeFileHandle folder = _folder.LastHandle;
        WindowsArchiveNative.SourceDirectory(folder);
        int existing = NtFile.TryOpen(folder, _destinationLeaf, NtFile.ReadAttributes | NtFile.Synchronize, NtFile.ShareAll,
            NtFile.Open, NtFile.OpenReparsePoint, out var probe);
        using (probe)
        {
            if (existing >= 0) throw DestinationExists(_kind);
            if (existing != NtFile.NameNotFound) throw NtFile.Error(existing, WindowsMsg.InspectReviewedOutputNameText);
        }
        ct.ThrowIfCancellationRequested();
        using var handle = NtFile.OpenOrThrow(folder, _temporaryLeaf, NtFile.GenericRead | NtFile.GenericWrite | NtFile.Delete | NtFile.Synchronize,
            0, NtFile.Create, NtFile.NonDirectoryFile | NtFile.OpenReparsePoint, WindowsMsg.CreateReviewedTemporaryOutputText, (uint)FileAttributes.Normal);
        bool published = false;
        FileStream? stream = null;
        try
        {
            WindowsArchiveNative.Regular(handle, long.MaxValue, artifact: true, mayRename: true);
            stream = new(handle, FileAccess.ReadWrite, bufferSize: 1);
            TResult result = write(stream);
            stream.Flush(flushToDisk: true);
            RequireSourceProtection();
            WindowsArchiveNative.SourceDirectory(folder);
            WindowsArchiveNative.Regular(handle, long.MaxValue, artifact: true, mayRename: true);
            ct.ThrowIfCancellationRequested();
            NtFile.Rename(handle, folder, _destinationLeaf, replace: false);
            published = true;
            return result;
        }
        finally
        {
            try { if (!published) NtFile.DeleteOpen(handle); }
            catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException)
            { throw Fault.New<IOException>(Fmt.Sentences(WindowsMsg.UnfinishedOutputKeptText(PathValue.Local(Temporary)), ErrorText.ForPeople(error)), error); }
            finally { stream?.Dispose(); }
        }
    }

    internal void CopyDownloadMark(SafeFileHandle output, ReadOnlySpan<byte> bytes)
    {
        if (_folder is null || !_attempted || !_approved) throw Fault.New<InvalidOperationException>(WindowsMsg.EfsOutputNotApprovedText);
        using var mark = NtFile.OpenOrThrow(_folder.LastHandle, _temporaryLeaf + ":Zone.Identifier", NtFile.WriteData | NtFile.ReadAttributes | NtFile.Synchronize,
            NtFile.ShareAll, NtFile.Create, NtFile.NonDirectoryFile | NtFile.OpenReparsePoint, WindowsMsg.CreateDownloadMarkHeldTemporaryOutputText);
        if (ProtectedHexFile.Identity(mark) != ProtectedHexFile.Identity(output))
            throw Fault.New<IOException>(WindowsMsg.DownloadMarkDoesNotBelongToReviewedText);
        RandomAccess.Write(mark, bytes, 0);
        RandomAccess.FlushToDisk(mark);
    }

    internal void RequireSourceProtection()
    {
        if (Source.CaptureHexOrigin() != _origin)
            throw Fault.New<IOException>(WindowsMsg.HexOutputSourceChangedText(_kind));
    }

    private static IOException DestinationExists(HexOutputKind kind) => Fault.New<IOException>(WindowsMsg.HexOutputNeedsNewNameText(kind));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _folder?.Dispose(); }
        finally { Overlay.FinishSave(false); }
    }
}
