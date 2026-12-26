using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.HiddenData;

/// <summary>What kind of data a file carries beside its contents (D-55).</summary>
public enum HiddenKind
{
    /// <summary>An NTFS or ReFS alternate data stream.</summary>
    Stream,
    /// <summary>An extended attribute (Linux namespaces, macOS attributes).</summary>
    Attribute,
    /// <summary>An NTFS extended attribute (EA), kept in the file's $EA attribute.</summary>
    NtfsAttribute,
    /// <summary>A macOS resource fork.</summary>
    ResourceFork,
}

/// <summary>One stream, attribute, or fork of a file.</summary>
/// <param name="Name">Its name as the system names it (a stream without the ":$DATA" suffix).</param>
/// <param name="Size">Its size in bytes, or -1 when unknown.</param>
public sealed record HiddenItem(string Name, HiddenKind Kind, long Size)
{
    public byte NativeFlags { get; init; }
    public HiddenMetadataRole Role { get; init; }
    /// <summary>The Linux namespace ("user", "security", "trusted", "system"), or null.</summary>
    public string? Namespace => Kind == HiddenKind.Attribute && Name.IndexOf('.') is > 0 and var dot && !OperatingSystem.IsMacOS() ? Name[..dot] : null;

    public LocalizedText KindText => Kind switch
    {
        HiddenKind.Stream => HiddenDataMsg.StreamKindText,
        HiddenKind.ResourceFork => HiddenDataMsg.ResourceForkKindText,
        // An NTFS EA is an extended attribute, as the summary and the Linux and macOS views call theirs.
        _ => HiddenDataMsg.ExtendedAttributeKindText,
    };
}

/// <summary>
/// The data a file carries beside its contents, as this system keeps it (D-55): NTFS alternate data streams and
/// extended attributes on Windows, extended attributes on Linux and macOS (with macOS resource forks). Links are
/// never followed: a link's own attributes are its own.
/// </summary>
public interface IHiddenData
{
    /// <summary>Whether this system keeps such data at all.</summary>
    bool IsSupported { get; }
    bool SupportsEaValueQuery => false;

    /// <summary>Everything the file carries beside its contents (the unnamed main stream not included).</summary>
    IReadOnlyList<HiddenItem> List(string path);

    /// <summary>Bounded names/types/lengths. Windows EA values require explicit admission; legacy List is never a fallback.</summary>
    HiddenInventory ReadInventory(string path, HiddenInventoryRequest request, CancellationToken ct) =>
        HiddenInventory.Unavailable(path, HiddenInventoryState.Unsupported, HiddenDataMsg.NoInventoryAdapterText);

    /// <summary>At most <paramref name="max"/> bytes of an item, from its start.</summary>
    byte[] Read(string path, HiddenItem item, int max);

    /// <summary>The whole item for reading (a stream may be gigabytes).</summary>
    Stream Open(string path, HiddenItem item);

    void Delete(string path, HiddenItem item);
}

/// <summary>NTFS streams that FileCat opens by name: a file's path followed by the stream's name.</summary>
[Tokens]
public static class StreamNames
{
    /// <summary>The mark that Windows puts on a file from the internet.</summary>
    public const string Zone = ":Zone.Identifier";
}

public sealed class HiddenDataMutationUncertainException(string message) : IOException(message);

/// <summary>What the systems and browsers write on every download: common, so not what a search for hidden data wants.</summary>
public static class DownloadMarks
{
    [Technical]
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "Zone.Identifier", "SmartScreen", "com.apple.quarantine", "com.apple.metadata:kMDItemWhereFroms",
        "com.apple.metadata:kMDItemDownloadedDate", "user.xdg.origin.url", "user.xdg.referrer.url",
    };

    public static bool IsDownloadMark(string name) => Names.Contains(name);

    public static bool IsDownloadMark(HiddenItem item, bool windows, bool mac) => windows
        ? item.Kind == HiddenKind.Stream && (item.Name.Equals("Zone.Identifier", StringComparison.OrdinalIgnoreCase) || item.Name.Equals("SmartScreen", StringComparison.OrdinalIgnoreCase))
        : item.Kind == HiddenKind.Attribute && (mac
            ? item.Name is "com.apple.quarantine" or "com.apple.metadata:kMDItemWhereFroms" or "com.apple.metadata:kMDItemDownloadedDate"
            : item.Name is "user.xdg.origin.url" or "user.xdg.referrer.url");
}

/// <summary>A system without such data.</summary>
public sealed class NoHiddenData : IHiddenData
{
    public bool IsSupported => false;
    public IReadOnlyList<HiddenItem> List(string path) => [];
    public byte[] Read(string path, HiddenItem item, int max) => throw Missing(item);
    public Stream Open(string path, HiddenItem item) => throw Missing(item);
    public void Delete(string path, HiddenItem item) => throw Missing(item);

    private static FileNotFoundException Missing(HiddenItem item) => Fault.New<FileNotFoundException>(LocalizedText.Of(MessageArg.Name(item.Name)));
}
