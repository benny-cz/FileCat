using FileCat.Core.Archives.Cab;
using FileCat.Core.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Archives.Cab;

internal interface ICabFileAccess
{
    Stream OpenRead(string path, bool followFinalLink);
    IReadOnlyList<string> ListNames(string directory);
    CabLeafState ObserveLeaf(string leaf);
}

internal readonly record struct CabLeafState(string? ExactName, bool IsRegular, string? Identity, long Length, string? ChangeToken);

internal sealed class CabDiskFiles(Action<string, SafeFileHandle>? verifyOpened, bool allowCabSiblings = false,
    CancellationToken cancellation = default, bool volumeFallbacks = false) : ICabFileAccess, IDisposable
{
    /// <summary>Tests only: the fallbacks of volumes without 128-bit file IDs or a change time, on any volume.</summary>
    internal bool VolumeFallbacks => volumeFallbacks;

    private CabDirectory? parent;
    private string? selectedPath;
    private SafeFileHandle? selectedHandle;
    private Dictionary<string, CabLeafState>? names;
    private bool triedBinding;

    public Stream OpenRead(string path, bool followFinalLink)
    {
        if (followFinalLink)
        {
            selectedPath = Path.GetFullPath(path);
            var opened = ArchiveFormats.OpenShared(path, verifyOpened);
            selectedHandle = opened.SafeFileHandle;
            return opened;
        }
        string leaf = Path.GetFileName(path);
        var pinned = parent ?? throw new IOException(CabSetResolver.DirectoryUnavailable);
        if (!CabNames.IsNeighbourName(leaf) || !PathUtil.SafetyComparer.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), pinned.Path))
            throw new IOException(CabSetResolver.DirectoryUnavailable);
        CabLeafState expected = ObserveLeaf(leaf);
        if (!expected.IsRegular || expected.Identity is null || expected.ChangeToken is null)
            throw new IOException("The cabinet neighbour is unavailable.");
        return ArchiveFormats.OpenSharedNoFollow(pinned, leaf, (actual, handle) =>
        {
            // The file opened is the file listed: the same identity, still a regular file of the listed length. Times
            // are not compared: a directory listing and an open handle report them differently on exFAT and UDF, and
            // NTFS updates a listing's times lazily.
            var opened = CabDirectory.ObserveOpened(leaf, handle, volumeFallbacks);
            if (!opened.IsRegular || opened.Identity != expected.Identity || opened.Length != expected.Length)
                throw new IOException("The cabinet neighbour changed before it could be read.");
            verifyOpened?.Invoke(actual, handle);
        });
    }

    public IReadOnlyList<string> ListNames(string directory)
    {
        bool firstScan = !triedBinding;
        if (firstScan) BindSelected();
        var pinned = parent ?? throw new IOException(CabSetResolver.DirectoryUnavailable);
        if (!PathUtil.SafetyComparer.Equals(Path.GetFullPath(directory), pinned.Path))
            throw new IOException(CabSetResolver.DirectoryUnavailable);
        if (!firstScan)
        {
            using var current = new CabDirectory(pinned.Path, volumeFallbacks);
            if (current.Identity != pinned.Identity) throw new IOException(CabSetResolver.DirectoryUnavailable);
        }
        names = pinned.ReadNames(firstScan ? cancellation : default);
        return names.Keys.ToArray();
    }

    public CabLeafState ObserveLeaf(string leaf)
    {
        if (names is null || !names.TryGetValue(leaf, out var listed) || parent is null)
            return new(leaf, false, null, 0, null);
        return OperatingSystem.IsWindows() ? listed : parent.ObserveUnixLeaf(leaf);
    }

    internal void ReleaseNames() => names = null;

    private void BindSelected()
    {
        triedBinding = true;
        if (!allowCabSiblings || selectedHandle is null || selectedPath is null || Path.GetDirectoryName(selectedPath) is not { } directory)
            return;
        cancellation.ThrowIfCancellationRequested();
        CabDirectory? pin = null;
        try
        {
            string leaf = Path.GetFileName(selectedPath);
            if (!CabNames.IsNeighbourName(leaf)) return;
            pin = new CabDirectory(directory, volumeFallbacks);
            using var selected = pin.OpenRegular(leaf, followFinalLink: true);
            var relative = CabDirectory.ObserveOpened(leaf, selected, volumeFallbacks);
            if (relative is not { IsRegular: true, Identity: not null, ChangeToken: not null } ||
                relative != CabDirectory.ObserveOpened(leaf, selectedHandle, volumeFallbacks))
                return;
            parent = pin;
            pin = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        finally { pin?.Dispose(); }
    }

    public void Dispose()
    {
        ReleaseNames();
        parent?.Dispose();
        parent = null;
        selectedHandle = null;
    }
}

internal sealed class CabStreamSource(Stream stream) : ICabSource
{
    public long Length { get; } = stream.Length;

    public void ReadExactly(long offset, Span<byte> buffer)
    {
        if (offset < 0 || offset > Length || buffer.Length > Length - offset) throw new EndOfStreamException();
        stream.Position = offset;
        stream.ReadExactly(buffer);
    }
}
