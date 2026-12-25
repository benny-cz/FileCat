using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Resources;

/// <summary>
/// What a location supports. Advisory only: permissions and media state can change before execution,
/// so every operation revalidates (plan §7.1).
/// </summary>
[Flags]
public enum LocationCapabilities : uint
{
    None = 0,
    Enumerate = 1 << 0,
    CreateDirectory = 1 << 1,
    CreateFile = 1 << 2,
    Delete = 1 << 3,
    Recycle = 1 << 4,
    Rename = 1 << 5,
    /// <summary>Can be the destination of copy/move/extract.</summary>
    TransferTarget = 1 << 6,
    /// <summary>Items expose byte content (F3, copy source).</summary>
    ReadContent = 1 << 7,
    Watch = 1 << 8,
    /// <summary>A result/working set: membership only; F7 unavailable; removal never deletes.</summary>
    ReferenceContainer = 1 << 9,
    /// <summary>Items are local files an external editor can open in place.</summary>
    ExternalEdit = 1 << 10,
    /// <summary>Items can be moved out of this location (transfer source with deletion).</summary>
    MoveSource = 1 << 11,
}

/// <summary>Receives enumeration batches. Implementations are single-writer and non-blocking.</summary>
public interface IEnumerationSink
{
    /// <summary>Explicit admission for the Windows EA query that co-returns value bytes; never implied by listing.</summary>
    bool IncludeSupplementaryEaValues => false;
    void ReportSupplementaryInventory(HiddenData.HiddenInventory inventory) { }
    void AddBatch(ReadOnlySpan<EntryData> entries);

    /// <summary>A non-fatal problem (an entry or subtree that could not be read).</summary>
    void ReportIssue(LocalizedText message);

    /// <summary>
    /// Names the listing left out on purpose (on Unix, names that are not valid UTF-8, which FileCat cannot address exactly):
    /// the rest of the folder is complete. By default an issue, as a panel shows it.
    /// </summary>
    void ReportNamesLeftOut(int count, LocalizedText message) => ReportIssue(message);
    /// <summary>Context for a completed listing, independent of damage or omissions.</summary>
    void ReportNote(LocalizedText message) { }

    /// <summary>What a long listing is doing, for the panel to show while it waits ("Searching free space: 40%").</summary>
    void ReportProgress(string text)
    {
    }

    /// <summary>
    /// Whether the consumer must see every entry (a job copying or moving the folder, a comparison), not a view of it: a
    /// provider that bounds what it lists for a folder shown may allow far more (review finding R-M9).
    /// </summary>
    bool Whole => false;

    /// <summary>
    /// Whether this is a panel's listing, shown to the user, rather than a search, a comparison, an export or a transfer
    /// walking the folder: a provider starts work only a shown listing needs (an archive's revision read) for these.
    /// </summary>
    bool Shown => false;

    /// <summary>
    /// Linux: read each item's birth time for <see cref="EntryData.Created"/>, one more call per item, which only a list
    /// that shows or sorts by Created asks for. Without it a Linux folder's items have no creation time; Windows and macOS
    /// list theirs anyway.
    /// </summary>
    bool IncludeBirthTimes => false;

    /// <summary>
    /// Keeps <paramref name="work"/> while this listing stays shown (a panel's listing, until the panel moves on, refreshes
    /// into a new listing or closes) and disposes it then; any other enumeration disposes it at once.
    /// </summary>
    void WhileShown(IDisposable work) => work.Dispose();
}

/// <summary>
/// Common navigation surface for one scheme (plan §7.1). Typed operations live in separate services;
/// a provider never has to fake a stream, directory, or path syntax it does not have.
/// </summary>
public abstract class ResourceProvider
{
    public abstract string Scheme { get; }

    /// <summary>
    /// Human-readable location for address bars and dialogs. It is a name: it holds no marks of direction, and the text that
    /// takes it sets them.
    /// </summary>
    public abstract string GetDisplayPath(Location location);

    /// <summary>Short name for tab headers.</summary>
    public virtual string GetDisplayName(Location location)
    {
        var display = GetDisplayPath(location).TrimEnd('\\', '/');
        int i = display.LastIndexOfAny(['\\', '/']);
        return i >= 0 && i < display.Length - 1 ? display[(i + 1)..] : display;
    }

    public abstract Location? GetParent(Location location);

    /// <summary>The raw name of <paramref name="location"/> inside its parent, used to focus it after "go up".</summary>
    public virtual string? GetNameInParent(Location location)
    {
        var display = location.Path.TrimEnd('\\', '/');
        int i = display.LastIndexOfAny(['\\', '/']);
        return i >= 0 ? display[(i + 1)..] : display;
    }

    /// <summary>Key of the device/server that serves I/O for this location (queues, hang isolation).</summary>
    public virtual string GetDeviceKey(Location location) => Scheme;

    public abstract LocationCapabilities GetCapabilities(Location location);

    /// <summary>Why a capability is unavailable, in plain terms (PI-03).</summary>
    public virtual LocalizedText ExplainUnavailable(Location location, LocationCapabilities capability) => capability switch
    {
        LocationCapabilities.Recycle => ResourcesMsg.LocationDoesNotSupportRecycleBinText(RecycleText.Kind),
        LocationCapabilities.CreateDirectory or LocationCapabilities.CreateFile or LocationCapabilities.Delete or LocationCapabilities.Rename
            or LocationCapabilities.TransferTarget or LocationCapabilities.ReadContent or LocationCapabilities.ExternalEdit
            or LocationCapabilities.MoveSource => ResourcesMsg.LocationDoesNotSupportCreatingFoldersText(capability),
        _ => ResourcesMsg.LocationDoesNotSupportCapabilityText(capability.ToString()),
    };

    /// <summary>Streams entries in batches. Throws for fatal failures (not found, access denied).</summary>
    public abstract Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct);

    /// <summary>The location to navigate to when an entry is opened, or null when it is not navigable.</summary>
    public abstract Location? GetChildLocation(Location parent, in EntryData entry);

    /// <summary>Open a selected folder with its occurrence identity, when the provider has duplicate names.</summary>
    public virtual Location? GetChildLocation(ItemRef item) =>
        GetChildLocation(item.Parent, new EntryData(item.Name, item.Kind));

    /// <summary>
    /// A location reached only after work that may take moments or ask the user, such as a network share mounted first
    /// (D-54): that work, giving the location to show instead; null for an ordinary location.
    /// </summary>
    public virtual Task<Location>? PrepareAsync(Location location, CancellationToken ct) => null;

    /// <summary>Preparation with temporary resources retained by the tab until it leaves or closes.</summary>
    public virtual Task<PreparedLocation>? PrepareNavigationAsync(Location location, CancellationToken ct)
    {
        var pending = PrepareAsync(location, ct);
        return pending is null ? null : Wrap(pending);
        static async Task<PreparedLocation> Wrap(Task<Location> pending) => new(await pending);
    }

    /// <summary>Identity of an entry listed at <paramref name="listing"/>. Result sets override this.</summary>
    public virtual ItemRef GetItemRef(Location listing, in EntryData entry) => ItemRef.FromEntry(listing, entry);

    /// <summary>True when every item of a listing has the listing itself as its parent (false for result sets).</summary>
    public virtual bool ItemsShareListingParent => true;

    /// <summary>
    /// What kind of file system holds this provider's folders, and their exact-name lookup, for name equivalence in
    /// Compare and Sync (C-02); null where names pair by their exact spelling (archives, result sets).
    /// </summary>
    public virtual Compare.IFolderNameFacts? NameFacts => null;

    /// <summary>
    /// Why the picture grid shows this location's items as plain tiles and reads none of them for a thumbnail, or null when
    /// it may read the ones named like pictures (the default). A file's streams and attributes are read only when asked.
    /// </summary>
    public virtual LocalizedText? ExplainNoThumbnails(Location location) => null;

    /// <summary>Opens item content for random-access reading, or null when unsupported.</summary>
    public virtual IContentSource? OpenContent(ItemRef item) => null;

    /// <summary>Allows a directly selected file marked as a link to be copied to disk as content through OpenContent.</summary>
    public virtual bool CanCopySelectedFileLink(ItemRef item) => false;

    /// <summary>Retains existing runtime read credentials for a queued operation. Must perform no I/O or prompts.</summary>
    public virtual IDisposable? RetainRead(Location location) => null;

    /// <summary>
    /// Why copying out of <paramref name="source"/> into <paramref name="destinationDirectory"/> must not happen, or null.
    /// Recovery from a drive refuses destinations on the same physical disk, where the copy could overwrite what it
    /// recovers (plan §17.2).
    /// </summary>
    public virtual LocalizedText? CheckTransferDestination(Location source, string destinationDirectory) => null;

    /// <summary>Parses user-typed text into a location of this provider.</summary>
    public virtual bool TryParse(string text, Location? current, out Location? location)
    {
        location = null;
        return false;
    }

    /// <summary>True when both locations denote the same container for this provider's equality rules.</summary>
    public virtual bool IsSameLocation(Location a, Location b) => a.Equals(b);
}

/// <summary>Runtime-only navigation ownership. Never part of a saved location, history or workspace.</summary>
public sealed class PreparedLocation(Location location, IDisposable? lifetime = null) : IDisposable
{
    private IDisposable? _lifetime = lifetime;
    public Location Location { get; } = location;
    public void Dispose() => Interlocked.Exchange(ref _lifetime, null)?.Dispose();
}

/// <summary>Scheme → provider map plus shared parsing of user-typed locations.</summary>
public sealed class ProviderRegistry
{
    private readonly Dictionary<string, ResourceProvider> _providers = new(StringComparer.Ordinal);
    private readonly List<ResourceProvider> _parseOrder = [];

    public void Register(ResourceProvider provider)
    {
        _providers[provider.Scheme] = provider;
        _parseOrder.Remove(provider);
        _parseOrder.Add(provider);
    }

    public bool IsRegistered(string scheme) => _providers.ContainsKey(scheme);

    public ResourceProvider Get(string scheme) =>
        _providers.TryGetValue(scheme, out var p) ? p : throw Fault.New<InvalidOperationException>(ResourcesMsg.NoProviderSchemeSchemeText(scheme));

    public ResourceProvider For(Location location) => Get(location.Scheme);

    public bool TryGet(string scheme, out ResourceProvider? provider) => _providers.TryGetValue(scheme, out provider);

    public string Display(Location location) => For(location).GetDisplayPath(location);

    /// <summary>The location as its provider shows it, as the value of a message; its stored path where the provider is not known.</summary>
    internal PathValue Shown(Location location) =>
        PathValue.Shown(TryGet(location.Scheme, out var provider) && provider is not null ? provider.GetDisplayPath(location) : location.Path);

    public bool TryParse(string text, Location? current, out Location? location)
    {
        location = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        // Text another provider reads as a place of its own ("HKEY_CURRENT_USER\Software", "This PC", "sftp://…") is that
        // provider's, even typed in a folder that could read it as a subfolder; rooted paths keep the order below.
        if (current is not null && !IsRootedPath(text))
        {
            foreach (var p in _parseOrder)
                if (p.Scheme != current.Scheme && p.TryParse(text, null, out location)) return true;
        }
        // The current provider interprets relative input first (e.g. "sub" inside an archive).
        if (current is not null && _providers.TryGetValue(current.Scheme, out var cur) && cur.TryParse(text, current, out location))
            return true;
        foreach (var p in _parseOrder)
        {
            if (current is not null && p.Scheme == current.Scheme) continue;
            if (p.TryParse(text, current, out location)) return true;
        }
        return false;
    }

    private static bool IsRootedPath(string text)
    {
        try { return Path.IsPathRooted(FileSystem.PathUtil.ExpandUserInput(text)); }
        catch (ArgumentException) { return false; }
    }
}
