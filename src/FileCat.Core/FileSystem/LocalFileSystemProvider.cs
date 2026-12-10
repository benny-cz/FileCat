using System.IO.Enumeration;
using FileCat.Core.Resources;

namespace FileCat.Core.FileSystem;

/// <summary>Detects files FileCat can enter as containers (ZIP in v1).</summary>
public interface IContainerDetector
{
    bool IsContainer(string fileName);
    Location? GetContainerLocation(string filePath);
}

/// <summary>Several archive providers as one detector: the first that recognizes a name opens it.</summary>
public sealed class ContainerDetectors(params IContainerDetector[] detectors) : IContainerDetector
{
    public bool IsContainer(string fileName) => detectors.Any(d => d.IsContainer(fileName));

    public Location? GetContainerLocation(string filePath)
    {
        string name = Path.GetFileName(filePath);
        return detectors.FirstOrDefault(d => d.IsContainer(name))?.GetContainerLocation(filePath);
    }
}

/// <summary>
/// Portable local file-system provider built on the .NET enumeration APIs (which use FindFirstFileEx
/// on Windows). Enumeration never follows links and never reads file content.
/// </summary>
public class LocalFileSystemProvider : ResourceProvider
{
    private const int BatchSize = 512;

    private static readonly EnumerationOptions ListOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        ReturnSpecialDirectories = false,
        AttributesToSkip = 0,
        MatchType = MatchType.Simple,
        BufferSize = 64 * 1024,
    };

    public override string Scheme => Schemes.FileSystem;

    public IContainerDetector? ContainerDetector { get; set; }

    /// <summary>The path, with a drive letter upper case however it was typed or stored.</summary>
    public override string GetDisplayPath(Location location) => PathUtil.WithUpperDrive(location.Path);

    public override string GetDisplayName(Location location)
    {
        var t = Path.TrimEndingDirectorySeparator(location.Path);
        var name = Path.GetFileName(t);
        return string.IsNullOrEmpty(name) ? PathUtil.WithUpperDrive(location.Path) : name;
    }

    public override Location? GetParent(Location location)
    {
        var path = location.Path;
        if (PathUtil.IsUncPath(path))
        {
            if (PathUtil.IsUncServerRoot(path)) return null;
            if (PathUtil.IsUncShareRoot(path)) return new Location(Schemes.Network, PathUtil.GetUncServer(path)!);
        }
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var parent = Path.GetDirectoryName(trimmed);
        if (string.IsNullOrEmpty(parent)) return new Location(Schemes.Computer, string.Empty);
        return Location.FileSystem(parent);
    }

    public override string? GetNameInParent(Location location)
    {
        var path = location.Path;
        if (PathUtil.IsUncShareRoot(path))
        {
            var t = path.TrimEnd('\\', '/');
            return t[(t.LastIndexOfAny(['\\', '/']) + 1)..];
        }
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var name = Path.GetFileName(trimmed);
        if (!string.IsNullOrEmpty(name)) return name;
        // A drive root is listed as "C:" in the computer location.
        return PathUtil.IsWindows ? trimmed.TrimEnd('\\', '/') : trimmed;
    }

    public override string GetDeviceKey(Location location) => PathUtil.GetDeviceKey(location.Path);

    /// <summary>The local file systems' facts and exact-name lookups for name equivalence (C-02).</summary>
    public override Compare.IFolderNameFacts? NameFacts => LocalFolderNameFacts.Instance;

    public override LocationCapabilities GetCapabilities(Location location) =>
        LocationCapabilities.Enumerate | LocationCapabilities.CreateDirectory | LocationCapabilities.CreateFile |
        LocationCapabilities.Delete | LocationCapabilities.Rename | LocationCapabilities.TransferTarget |
        LocationCapabilities.ReadContent | LocationCapabilities.Watch | LocationCapabilities.ExternalEdit |
        LocationCapabilities.MoveSource | (CanRecycle(location) ? LocationCapabilities.Recycle : 0);

    /// <summary>Whether the platform offers a trash/recycle service for this location.</summary>
    protected virtual bool CanRecycle(Location location) => false;

    public override string ExplainUnavailable(Location location, LocationCapabilities capability) =>
        capability == LocationCapabilities.Recycle
            ? OperatingSystem.IsWindows()
                ? "The Recycle Bin is not available here (network shares and most removable drives have none). Items can only be deleted permanently."
                : "Trash is not available here (some network and removable locations have none). Items can only be deleted permanently."
            : base.ExplainUnavailable(location, capability);

    public override Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct)
    {
        // Runs synchronously on the calling (per-device I/O) thread.
        PathUtil.RefuseAmbiguousUnixName(location.Path);
        var detector = ContainerDetector;
        var batch = new EntryData[BatchSize];
        int n = 0;
        FileSystemEnumerable<EntryData> enumerable;
        // Linux: each item's birth time, asked by name in the folder opened once (ToEntry leaves Created unknown there).
        using var births = OperatingSystem.IsLinux() && sink.IncludeBirthTimes ? LinuxBirthTime.OpenFolder(location.Path) : null;
        // macOS can ask the person whether FileCat may read this folder, inside the open or the first read (I685).
        using var prompt = SystemPrompts.ReadingFolder(location.Path);
        bool asking = prompt.Kind is not null;
        // A name that is not valid UTF-8 reads as U+FFFD and cannot be addressed exactly (two such names can alias a third,
        // genuine U+FFFD name). It is left out before any of its metadata is read, and the listing says how many were:
        // one such name no longer hides the whole folder.
        int ambiguous = 0;
        try
        {
            // The folder is opened here, so a refusal to list it comes before any entry.
            enumerable = births is { } folder
                ? new FileSystemEnumerable<EntryData>(location.Path, (ref FileSystemEntry fe) =>
                {
                    var entry = ToEntry(ref fe);
                    entry.Created = LinuxBirthTime.Ticks(folder, fe.FileName);
                    return entry;
                }, ListOptions)
                : new FileSystemEnumerable<EntryData>(location.Path, ToEntry, ListOptions);
            if (!PathUtil.IsWindows)
                enumerable.ShouldIncludePredicate = (ref FileSystemEntry fe) =>
                {
                    if (!fe.FileName.Contains('\uFFFD')) return true;
                    ambiguous++;
                    return false;
                };
        }
        catch (UnauthorizedAccessException ex)
        {
            prompt.Answered();
            if (ListableTargetOfRefusedLink(location.Path) is not { } target) throw;
            throw new LinkListingRefusedException(location.Path, target, ex);
        }
        using var e = enumerable.GetEnumerator();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            bool moved;
            try
            {
                moved = e.MoveNext();
            }
            catch (UnauthorizedAccessException) when (asking)
            {
                prompt.Answered();
                throw;
            }
            catch (IOException ex) when (n > 0 && ex is not AmbiguousUnixNameException)
            {
                sink.AddBatch(batch.AsSpan(0, n));
                throw;
            }
            if (asking)
            {
                // The first read returned, so any question has been answered: the rest of the listing is measured.
                asking = false;
                prompt.Answered();
            }
            if (!moved) break;
            var entry = e.Current;
            if (detector is not null && entry.Kind == EntryKind.File && detector.IsContainer(entry.Name))
                entry.Flags |= EntryFlags.Container;
            batch[n++] = entry;
            if (n == BatchSize)
            {
                sink.AddBatch(batch);
                n = 0;
            }
        }
        if (n > 0) sink.AddBatch(batch.AsSpan(0, n));
        if (ambiguous > 0) sink.ReportNamesLeftOut(ambiguous, AmbiguousNamesLeftOut(ambiguous));
        return Task.CompletedTask;
    }

    /// <summary>The listing issue for names left out because they are not valid UTF-8 or contain U+FFFD.</summary>
    public static string AmbiguousNamesLeftOut(int count) => count == 1
        ? "1 name not listed: not valid UTF-8 (or U+FFFD), so FileCat cannot address it exactly; " +
            "rename it with a byte-preserving tool such as convmv to see it."
        : $"{count:N0} names not listed: not valid UTF-8 (or U+FFFD), so FileCat cannot address them exactly; " +
            "rename them with a byte-preserving tool such as convmv to see them.";

    /// <summary>
    /// The folder <paramref name="path"/> leads to when it is a link that denies listing itself while that folder lists;
    /// else null. Windows' compatibility junctions ("Local Settings", "Application Data", "My Documents", "Documents and
    /// Settings"…) deny everyone "List folder" so that programs walking a profile do not loop through them, yet paths
    /// through them work. Only Windows gives a link permissions of its own.
    /// </summary>
    protected internal static string? ListableTargetOfRefusedLink(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            if (new DirectoryInfo(path).LinkTarget is not { } stored) return null;
            // The folder the link names (a relative target counts from the link's folder); failing that, the folder a
            // chain of such links ends at.
            string named = Path.GetFullPath(stored, Path.GetDirectoryName(path) ?? path);
            if (Lists(named)) return named;
            return Directory.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName is { } final && Lists(final) ? final : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }

        // Proved the way the panel will list it.
        static bool Lists(string folder)
        {
            try
            {
                new FileSystemEnumerable<byte>(folder, static (ref FileSystemEntry _) => 0, ListOptions).GetEnumerator().Dispose();
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    private static readonly long UnknownTimeTicks = DateTime.FromFileTimeUtc(0).Ticks;

    internal static EntryData ToEntry(ref FileSystemEntry fe)
    {
        string name = fe.FileName.ToString();
        // FileSystemEntry's metadata access also reopens a managed path. Refuse before even
        // reading that metadata: two invalid byte names can alias a third, valid U+FFFD file.
        PathUtil.RefuseAmbiguousUnixName(name);
        var attrs = fe.Attributes;
        // An entry whose status cannot be read (its folder lists names but denies search) reports the FILETIME epoch and a
        // zero length: both are unknown, not 1601 and empty.
        long modified = fe.LastWriteTimeUtc.UtcTicks;
        bool unknown = modified == UnknownTimeTicks;
        var e = new EntryData
        {
            Name = name,
            Kind = fe.IsDirectory ? EntryKind.Directory : EntryKind.File,
            Size = fe.IsDirectory || unknown ? -1 : fe.Length,
            Modified = unknown ? 0 : modified,
            // Not .NET's on Linux, which is the earlier of the modification and status change times: the birth time,
            // when the list asks for it (IEnumerationSink.IncludeBirthTimes), else unknown.
            Created = OperatingSystem.IsLinux() ? 0 : fe.CreationTimeUtc.UtcTicks,
            Attributes = (uint)attrs,
            Flags = MapFlags(attrs) | (!OperatingSystem.IsWindows() && name.StartsWith('.') ? EntryFlags.Hidden : EntryFlags.None),
        };
        return e;
    }

    public static EntryFlags MapFlags(FileAttributes attrs)
    {
        var f = EntryFlags.None;
        if ((attrs & FileAttributes.Hidden) != 0) f |= EntryFlags.Hidden;
        if ((attrs & FileAttributes.System) != 0) f |= EntryFlags.System;
        if ((attrs & FileAttributes.ReadOnly) != 0) f |= EntryFlags.ReadOnly;
        if ((attrs & FileAttributes.ReparsePoint) != 0) f |= EntryFlags.Link;
        // FILE_ATTRIBUTE_RECALL_ON_OPEN (0x40000) and RECALL_ON_DATA_ACCESS (0x400000) mark cloud placeholders.
        if ((attrs & FileAttributes.Offline) != 0 || ((uint)attrs & 0x440000u) != 0) f |= EntryFlags.Offline;
        if ((attrs & FileAttributes.Encrypted) != 0) f |= EntryFlags.Encrypted;
        if ((attrs & FileAttributes.Compressed) != 0) f |= EntryFlags.Compressed;
        if ((attrs & FileAttributes.SparseFile) != 0) f |= EntryFlags.Sparse;
        if ((attrs & FileAttributes.Temporary) != 0) f |= EntryFlags.Temporary;
        return f;
    }

    public override Location? GetChildLocation(Location parent, in EntryData entry)
    {
        switch (entry.Kind)
        {
            case EntryKind.Parent:
                return GetParent(parent);
            case EntryKind.Directory:
                return Location.FileSystem(Path.Join(parent.Path, entry.Name));
            case EntryKind.File when entry.Has(EntryFlags.Container) && ContainerDetector is not null:
                return ContainerDetector.GetContainerLocation(Path.Join(parent.Path, entry.Name));
            default:
                return null;
        }
    }

    public override IContentSource? OpenContent(ItemRef item) =>
        item.FileSystemPath is { } p && !item.IsContainer ? new FileContentSource(p) : null;

    public override bool TryParse(string text, Location? current, out Location? location)
    {
        location = null;
        var t = PathUtil.ExpandUserInput(text);
        if (t.Length == 0) return false;
        if (PathUtil.IsWindows && PathUtil.IsUncServerRoot(t))
        {
            location = new Location(Schemes.Network, t.TrimEnd('\\', '/'));
            return true;
        }
        // "C:" alone means the drive root, not the drive's current directory.
        if (PathUtil.IsWindows && t.Length == 2 && t[1] == ':' && char.IsAsciiLetter(t[0])) t += "\\";
        // A colon past the drive's is in no Windows file name: "C:\x\file.exe:" names the file's streams (D-55), another provider's.
        if (PathUtil.IsWindows && !t.StartsWith(@"\\?\", StringComparison.Ordinal) && t.IndexOf(':', 2) >= 0) return false;
        try
        {
            if (Path.IsPathFullyQualified(t))
            {
                location = Location.FileSystem(NormalizeUserPath(Path.GetFullPath(t)));
                return true;
            }
            if (current is { IsFileSystem: true } && !Path.IsPathRooted(t))
            {
                location = Location.FileSystem(NormalizeUserPath(Path.GetFullPath(Path.Combine(current.Path, t))));
                return true;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }
        return false;
    }

    /// <summary>Keeps roots with their separator ("C:\", "/") and trims it elsewhere; a typed drive letter becomes upper case.</summary>
    public static string NormalizeUserPath(string full)
    {
        full = PathUtil.WithUpperDrive(full);
        var trimmed = Path.TrimEndingDirectorySeparator(full);
        return string.IsNullOrEmpty(Path.GetFileName(trimmed)) && !PathUtil.IsUncShareRoot(trimmed) ? full : trimmed;
    }

    public override bool IsSameLocation(Location a, Location b) =>
        a.Scheme == b.Scheme && a.Scheme == Schemes.FileSystem
            ? PathUtil.NormalizeForCompare(a.Path).Equals(PathUtil.NormalizeForCompare(b.Path), PathUtil.SafetyComparison)
            : a.Equals(b);
}

/// <summary>
/// A folder link denied listing itself while the folder it leads to lists (see
/// <see cref="LocalFileSystemProvider.ListableTargetOfRefusedLink"/>): a panel shows <see cref="Target"/> instead, as
/// Salamander does; anything else meets it as access denied.
/// </summary>
public sealed class LinkListingRefusedException(string link, string target, Exception inner)
    : UnauthorizedAccessException($"{inner.Message} It is a link to {target}, which can be listed instead.", inner)
{
    /// <summary>The link that was to be listed.</summary>
    public string Link { get; } = link;

    /// <summary>The folder it leads to, which lists.</summary>
    public Location Target { get; } = Location.FileSystem(LocalFileSystemProvider.NormalizeUserPath(target));
}
