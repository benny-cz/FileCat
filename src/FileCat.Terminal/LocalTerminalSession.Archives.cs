using FileCat.Archives;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Recovery;

namespace FileCat.Terminal;

/// <summary>
/// Archive browsing: Enter opens a supported container; Backspace or .. at its root returns to the outer folder. F3 reads
/// a member and F5 extracts reviewed members to TARGET. A qualified outer archive can open a private F4 edit. Other
/// member mutations remain unavailable. Members are spooled only to this session's private scratch.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private ArchiveProvider? _archives;
    private ZipProvider? _zip;

    /// <summary>Where the providers spool members (created on first use, inside this session's private scratch).</summary>
    private string ArchiveSpool => Path.Join(_paths.Scratch, "archives");

    private void RegisterArchives(LocalFileSystemProvider local, IFileSystemOperations files)
    {
        string spool = ArchiveSpool;
        string? Identity(string path) => files.GetFileIdentity(files.GetFinalPath(path) ?? path);
        var zip = new ZipProvider(spool)
        {
            GetSourceIdentity = Identity,
            GetOpenedSourceIdentity = files.GetOpenedFileIdentity,
        };
        _zip = zip;
        _providers.Register(zip);
        _archives = new ArchiveProvider(spool, _providers)
        {
            GetSourceIdentity = Identity,
            GetOpenedSourceIdentity = files.GetOpenedFileIdentity,
        };
        _providers.Register(_archives);
        local.ContainerDetector = new ContainerDetectors(zip, _archives);
    }

    /// <summary>The spooled members go with the session; its private scratch is removed when the paths owner closes.</summary>
    private void RemoveArchiveSpool()
    {
        try
        {
            if (TerminalLocalFacts.IsOrdinaryDirectory(ArchiveSpool)) Directory.Delete(ArchiveSpool, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The local path a location stands on: the folder itself, or the archive file its members are in.</summary>
    private static string? OuterPath(Location? location)
    {
        for (var current = location; current is not null; current = current.Container)
            if (current.IsFileSystem) return current.Path;
        return null;
    }

    /// <summary>Why a location may not be opened: a local folder by the usual path rules, an archive by its file's path.</summary>
    private string? LocationRefusal(Location location) => LocationRefusal(location, shown: false);

    /// <summary>
    /// <see cref="LocationRefusal"/> for a message shown once: evidence, naming the link or the folder that cannot be read
    /// (review round 3, L12 and pages #10). FileCat's own words in it have nothing to escape.
    /// </summary>
    private string? LocationRefusalShown(Location location) => LocationRefusal(location, shown: true);

    private string? LocationRefusal(Location location, bool shown)
    {
        string? ForPath(string path) => shown ? _paths.RefusalShown(path) : _paths.Refusal(path);
        return _remote?.Owns(location) == true ? null :
            location.Scheme == Schemes.Registry ? OperatingSystem.IsWindows() ? null : "Registry browsing requires Windows." :
            location.Scheme == Schemes.Mtp ? _providers.IsRegistered(Schemes.Mtp) ? null : "Phones and cameras require Windows." :
            location.Scheme == Schemes.Recovery ? RecoveryProvider.IsDevice(location)
                ? AdmittedDeviceLocation(location) ? null
                    : "A live disk is scanned only after R on its device in /dev and its review; open a disk image here."
                : location.Container is { IsFileSystem: true } image
                    ? ForPath(image.Path)
                    : "This deleted-item location has no image file." :
            (location.IsFileSystem || InArchiveLocation(location)) && OuterPath(location) is { } path
                ? ForPath(path) : "This location has no registered provider.";
    }

    private static bool InArchiveLocation(Location location) => location.Scheme is Schemes.Zip or Schemes.Archive;

    private static bool InArchive(ListingModel listing) => listing.Location is { } location && InArchiveLocation(location);

    private static string DisplayPath(ListingModel listing) =>
        listing.Location is not { } location ? "" : location.IsFileSystem ? location.Path :
        listing.Provider?.GetDisplayPath(location) ?? location.Path;

    /// <summary>
    /// A location's path as the terminal shows it (H-17): separators as themselves, every name as evidence. A '\' is
    /// escaped only inside a name that can hold it: an archive member, an MTP object, a server name (SFTP, FTP).
    /// </summary>
    private string ShownLocationPath(Location location, ResourceProvider? provider)
    {
        if (location.IsFileSystem) return TerminalText.BarePathEvidence(location.Path);
        char separator = Path.DirectorySeparatorChar;
        if (location.Scheme is Schemes.Zip or Schemes.Archive && location.Container is { } container)
        {
            string archive = ShownArchiveFile(container);
            return location.Path.Length == 0 ? archive : archive + separator + TerminalText.MemberPathEvidence(location.Path, separator);
        }
        string display = (provider ?? _providers.For(location)).GetDisplayPath(location);
        if (location.Scheme is Schemes.Sftp or Schemes.Ftp)
            return TerminalText.BarePathEvidence(display, TerminalText.PathStyle.Unix);
        // A device's name, then its objects' names, each of which may hold '\'.
        string objects = location.Path.Replace('/', '\\');
        if (location.Scheme == Schemes.Mtp && location.Path.Length > 0 && display.Length > objects.Length &&
            display.EndsWith("\\" + objects, StringComparison.Ordinal))
            return TerminalText.BareNameEvidence(display[..^(objects.Length + 1)], TerminalText.PathStyle.Windows) + "\\" +
                TerminalText.MemberPathEvidence(location.Path, '\\');
        return TerminalText.BarePathEvidence(display);
    }

    /// <summary>
    /// A device folder's path as the device pages show it (H-17), as the panel's location row does, then
    /// <paramref name="name"/> when given: joined by '\', the device's own separator, with a '\' inside a name shown as a
    /// code point.
    /// </summary>
    private string ShownDevicePath(Location folder, ResourceProvider? provider, string? name = null) =>
        ShownLocationPath(folder, provider) + (name is null ? "" : "\\" + TerminalText.BareNameEvidence(name, TerminalText.PathStyle.Windows));

    /// <summary>
    /// A search result's relative folder and name as one path (H-17, L-41): the folder in the platform's own separator,
    /// each separator as itself and each name as evidence, so a Windows path shows <c>docs\2024\report.txt</c>.
    /// <paramref name="twin"/>: the name has a twin in normalization (M-66).
    /// </summary>
    private static string ShownRelativeName(string relativeFolder, string name, bool twin = false)
    {
        var style = TerminalText.LocalPathStyle;
        string folder = relativeFolder.Replace('/', Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar);
        return (folder.Length == 0 ? "" : TerminalText.BarePathEvidence(folder, style, twin) + Path.DirectorySeparatorChar) +
            TerminalText.BareNameEvidence(name, style, twin);
    }

    /// <summary>The archive file a location sits in, as it shows: an outer archive's member path when nested.</summary>
    private string ShownArchiveFile(Location container) => container.IsFileSystem
        ? TerminalText.BarePathEvidence(PathUtil.WithUpperDrive(container.Path))
        : container.Scheme is Schemes.Zip or Schemes.Archive && container.Container is { } outer
            ? ShownArchiveFile(outer) + Path.DirectorySeparatorChar +
              TerminalText.MemberPathEvidence(container.Path, Path.DirectorySeparatorChar)
            : TerminalText.BarePathEvidence(_providers.For(container).GetDisplayPath(container));

    /// <summary>The name to focus after leaving <paramref name="location"/> for its parent: the folder, or the archive file.</summary>
    private string? NameInParent(Location location) =>
        _remote?.Owns(location) == true ? _remote.Provider.GetNameInParent(location) :
        location.Scheme == Schemes.Mtp ? _providers.For(location).GetNameInParent(location) :
        location.Scheme == Schemes.Registry ? _providers.For(location).GetNameInParent(location) :
        location.Scheme == Schemes.Recovery ? _recovery.GetNameInParent(location) :
        location is { IsFileSystem: false, Path.Length: 0 } && location.Container is { IsFileSystem: true } archive
            ? Path.GetFileName(archive.Path)
            : Path.GetFileName(Path.TrimEndingDirectorySeparator(location.Path)) is { Length: > 0 } leaf ? leaf : null;

    /// <summary>F3 in an archive: the focused member read from the archive revision the panel lists.</summary>
    private void OpenMemberViewer(bool hex)
    {
        if (Active.Location is not { } location || Active.Provider is not { } provider || !Active.TryGetFocused(out var entry) ||
            entry.Kind != EntryKind.File || entry.Has(EntryFlags.Link))
        { _status = "Choose a file member for the read-only viewer."; return; }
        var item = provider.GetItemRef(location, entry);
        // The archive file's refusal stats its path: read off the loop (review round 4, #7).
        WhenLocationAllowed(location, PanelAsNow(), () => OpenViewerWith(() => new ArchiveMemberContent(provider.OpenContent(item) ??
                throw new IOException("This member cannot be read from its archive.")),
            hex, Page.Panels, "Reading the member from its archive…", "Read-only archive member"));
    }

    /// <summary>True (with the reason in the status line) when the active panel lists an archive's members.</summary>
    private bool RefuseInArchive()
    {
        if (!InArchive(Active)) return false;
        _status = ArchiveReadOnly;
        return true;
    }

    private const string ArchiveReadOnly = "Archives are read-only for this command: F3 reads a member, F5 extracts it to TARGET.";

    /// <summary>A member opened from its archive revision: it stays the member it was, whatever later happens to the archive.</summary>
    private sealed class ArchiveMemberContent(IContentSource inner) : IHeldContentSource
    {
        public string DisplayName => inner.DisplayName;
        public long Length => inner.Length;
        public bool CanSeek => inner.CanSeek;
        public int Read(long offset, Span<byte> buffer) => inner.Read(offset, buffer);
        public ContentRevision? GetRevision() => inner.GetRevision();
        public string? LocalPath => null;
        public bool IsStillNamed() => true;
        public void Dispose() => inner.Dispose();
    }
}
