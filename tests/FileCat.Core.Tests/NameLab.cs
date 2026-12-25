using System.Collections.Concurrent;
using System.Diagnostics;
using FileCat.Core.Compare;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

/// <summary>
/// Folders in memory for name-equivalence tests (C-02). Each folder lists its items and answers exact-name lookups by its
/// own rule: exact names, or a fold of the name (how NTFS, APFS or ext4 casefold compare), unlisted aliases (8.3 short
/// names, a ZFS formKC normalization), file IDs per file or per looked-up name (FUSE), failures, and latency. It states
/// the facts a platform would give, so a test stands for xfs, 9p, FUSE, NFS, SMB, ZFS or SFTP.
/// </summary>
internal sealed class NameLab : ResourceProvider, IFolderNameFacts
{
    public static readonly long T0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).Ticks;

    private readonly Dictionary<string, LabFolder> _folders = new(StringComparer.Ordinal);
    private int _inFlight, _maxInFlight;
    private long _slowest;

    /// <summary>Every lookup asked: the folder and the name.</summary>
    public ConcurrentQueue<(string Folder, string Name)> Asked { get; } = new();

    public int MaxInFlight => Volatile.Read(ref _maxInFlight);

    /// <summary>
    /// The longest any lookup took by the lab's own clock, from its call to its answer: a timing test tells by it whether a
    /// lookup itself was held (a stalled host) when a device's hang clock reports it.
    /// </summary>
    public TimeSpan SlowestLookup => TimeSpan.FromSeconds((double)Volatile.Read(ref _slowest) / Stopwatch.Frequency);

    /// <summary>Why a target folder cannot hold a name; by default none.</summary>
    public Func<string, string?> Refuse { get; set; } = _ => null;

    public LabFolder Folder(string path, FolderFacts facts)
    {
        var folder = new LabFolder(path, facts);
        _folders[path] = folder;
        return folder;
    }

    public Location At(string path) => new(Scheme, path);

    public int LookupsIn(string path) => Asked.Count(a => a.Folder == path);

    public ProviderRegistry Providers()
    {
        var providers = new ProviderRegistry();
        providers.Register(this);
        return providers;
    }

    /// <summary>The two folders compared with subfolders; sizes and times decide.</summary>
    public TreeCompareResult Compare(string left = "L", string right = "R", NameEquivalence? names = null) =>
        TreeCompare.Compare(Providers(), At(left), At(right), CompareCriteria.Size | CompareCriteria.Time, TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken, names: names ?? new NameEquivalence(_ => this));

    public override string Scheme => "lab";
    public override string GetDisplayPath(Location location) => "lab:" + location.Path;
    public override Location? GetParent(Location location) => null;
    public override LocationCapabilities GetCapabilities(Location location) => LocationCapabilities.Enumerate;
    public override Location? GetChildLocation(Location parent, in EntryData entry) =>
        entry.Kind == EntryKind.Directory && _folders.ContainsKey(parent.Path + "/" + entry.Name) ? At(parent.Path + "/" + entry.Name) : null;
    public override IFolderNameFacts? NameFacts => this;

    public override Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct)
    {
        sink.AddBatch(_folders[location.Path].Items.Select(i => i.Entry).ToArray());
        return Task.CompletedTask;
    }

    public FolderFacts Describe(Location folder, CancellationToken ct) => _folders[folder.Path].Facts;

    public INameLookupSession OpenLookups(Location folder, CancellationToken ct) => _folders[folder.Path].OpenFails is { } why
        ? throw new IOException(why) : new Session(this, _folders[folder.Path]);

    public LocalizedText? RefuseName(string name) => Refuse(name) is { } problem ? LocalizedText.Rendered(problem) : null;

    private sealed class Session(NameLab lab, LabFolder folder) : INameLookupSession
    {
        public NameLookup Lookup(string name, CancellationToken ct)
        {
            long began = Stopwatch.GetTimestamp();
            lab.Asked.Enqueue((folder.Path, name));
            int now = Interlocked.Increment(ref lab._inFlight);
            for (int max; now > (max = Volatile.Read(ref lab._maxInFlight)) && Interlocked.CompareExchange(ref lab._maxInFlight, now, max) != max;) { }
            try
            {
                if (folder.Latency > TimeSpan.Zero) Wait(folder.Latency);
                if ((folder.CancellableAnswer is { } withToken ? withToken(name, ct) : folder.Answer?.Invoke(name)) is { } answer) return answer;
                var item = folder.Resolve(name);
                return item is null ? NameLookup.NotFound : new NameLookup(NameLookupOutcome.Found)
                {
                    FileId = folder.IdPerName ? folder.Path + "|" + name : item.Id,
                    IsDirectory = item.Kind == EntryKind.Directory,
                    IsLink = item.Link,
                    Size = item.Kind == EntryKind.Directory ? -1 : item.Size,
                    ModifiedTicks = item.Modified,
                };
            }
            finally
            {
                Interlocked.Decrement(ref lab._inFlight);
                long took = Stopwatch.GetTimestamp() - began;
                for (long max; took > (max = Volatile.Read(ref lab._slowest)) && Interlocked.CompareExchange(ref lab._slowest, took, max) != max;) { }
            }
        }

        public void Dispose() { }
    }

    /// <summary>A wait of about <paramref name="latency"/>: sleeps for the bulk, spins for the last two milliseconds.</summary>
    public static void Wait(TimeSpan latency)
    {
        long end = Stopwatch.GetTimestamp() + (long)(latency.TotalSeconds * Stopwatch.Frequency);
        if (latency > TimeSpan.FromMilliseconds(3)) Thread.Sleep(latency - TimeSpan.FromMilliseconds(2));
        while (Stopwatch.GetTimestamp() < end) Thread.SpinWait(64);
    }

    // ---- Facts of the file systems the tests stand for -----------------------------------------------------------

    public static FolderFacts Ext4(bool caseFold = false) => new(FolderClass.Ext) { TypeName = "ext4", CaseFold = caseFold, Device = "8:1", FileIdsCount = true, OneCaseRule = true };
    public static FolderFacts Tmpfs(bool caseFold = false) => new(FolderClass.Tmpfs) { TypeName = "tmpfs", CaseFold = caseFold, Device = "0:30", FileIdsCount = true, OneCaseRule = true };
    public static FolderFacts Btrfs() => new(FolderClass.Btrfs) { TypeName = "btrfs", Device = "0:40", FileIdsCount = true, OneCaseRule = true };
    public static FolderFacts Xfs(bool asciiCi) => new(FolderClass.Xfs) { TypeName = "xfs", CaseFold = asciiCi, Device = "8:2", FileIdsCount = true, OneCaseRule = true };
    public static FolderFacts Ntfs(bool caseSensitiveFlag = false) => new(FolderClass.Windows) { TypeName = "NTFS", CaseSensitive = caseSensitiveFlag, Device = "1234ABCD", FileIdsCount = true };
    public static FolderFacts Apfs(bool caseSensitive = false) => new(FolderClass.Apfs) { TypeName = "apfs", CaseSensitive = caseSensitive, Device = "16777220", FileIdsCount = true };
    public static FolderFacts Hfs(bool caseSensitive = false) => new(FolderClass.Hfs) { TypeName = "hfs", CaseSensitive = caseSensitive, Device = "16777221", FileIdsCount = true };
    public static FolderFacts Vfat() => new(FolderClass.Fat) { TypeName = "vfat", Device = "8:17", FileIdsCount = true, OneCaseRule = true };
    public static FolderFacts ExFat() => new(FolderClass.ExFat) { TypeName = "exfat", Device = "8:18", FileIdsCount = true, OneCaseRule = true };
    public static FolderFacts LinuxNtfs(string device = "8:33") => new(FolderClass.Unknown) { TypeName = "ntfs3", Device = device, FileIdsCount = true, OneCaseRule = true };
    public static FolderFacts Zfs(string device = "0:50") => new(FolderClass.Unknown) { TypeName = "zfs", Device = device, FileIdsCount = true, OneCaseRule = true };
    public static FolderFacts Nfs() => new(FolderClass.Unknown) { TypeName = "nfs", Device = "0:60", FileIdsCount = true, Network = true };
    public static FolderFacts Smb(bool serverIno = true) => new(FolderClass.Unknown) { TypeName = "cifs", Device = "0:61", FileIdsCount = serverIno, Network = true };
    public static FolderFacts NineP() => new(FolderClass.Unknown) { TypeName = "9p", Device = "0:62", Network = true };
    public static FolderFacts Fuse(string type = "fuse.sshfs") => new(FolderClass.Unknown) { TypeName = type, Device = "0:63", Network = true };
    public static FolderFacts Sftp() => new(FolderClass.Unknown) { TypeName = "SFTP", Network = true };

    // ---- How the file systems the tests stand for resolve names --------------------------------------------------

    /// <summary>NTFS's upcase table, as far as these tests need it: each UTF-16 unit upper-cased on its own, ı as I.</summary>
    public static string NtfsFold(string name) =>
        string.Create(name.Length, name, (span, source) =>
        {
            for (int i = 0; i < span.Length; i++) span[i] = source[i] == (char)0x131 ? 'I' : char.ToUpperInvariant(source[i]);
        });

    /// <summary>APFS on a default (case-insensitive) volume, ext4 casefold, HFS+: Unicode canonical caseless matching.</summary>
    public static string CaselessFold(string name) => NameKeys.Wide(name);

    /// <summary>A case-sensitive volume that ignores normalization (case-sensitive APFS, HFSX): canonical equivalence only.</summary>
    public static string CanonicalFold(string name) => NameKeys.Canonical(name);

    /// <summary>FAT and exFAT: letter case of each unit.</summary>
    public static string FatFold(string name) => name.ToUpperInvariant();
}

internal sealed class LabFolder(string path, FolderFacts facts)
{
    private int _next;

    public string Path { get; } = path;
    public FolderFacts Facts { get; set; } = facts;
    public List<LabItem> Items { get; } = [];
    /// <summary>How the folder resolves a name to a stored one; null resolves exact names only.</summary>
    public Func<string, string>? Fold { get; set; }
    /// <summary>
    /// Whether an exact stored name is found before a folded one. False: the first stored item with the fold, as Win32
    /// lookups do in an NTFS folder holding case variants that ntfs-3g wrote.
    /// </summary>
    public bool ExactFirst { get; set; } = true;
    /// <summary>Unlisted names that resolve to a stored one (8.3 short names, ZFS formKC).</summary>
    public Dictionary<string, string> Aliases { get; } = new(StringComparer.Ordinal);
    /// <summary>FUSE: each looked-up name gets its own file ID.</summary>
    public bool IdPerName { get; set; }
    /// <summary>An answer for a name before the folder's rule (a failure, for example).</summary>
    public Func<string, NameLookup?>? Answer { get; set; }
    /// <summary>
    /// <see cref="Answer"/> that also sees the lookup's cancellation token: side-by-side lookups pass their batch's stop, so a
    /// test can count what began after it. Set in place of <see cref="Answer"/>.
    /// </summary>
    public Func<string, CancellationToken, NameLookup?>? CancellableAnswer { get; set; }
    public TimeSpan Latency { get; set; }
    /// <summary>Why the folder's lookups cannot be opened (a lost server connection); null opens them.</summary>
    public string? OpenFails { get; set; }

    public LabFolder File(string name, long size = 1, long? modified = null, bool link = false)
    {
        Items.Add(new LabItem(name, EntryKind.File, size, modified ?? NameLab.T0, link, Path + "#" + _next++));
        return this;
    }

    public LabFolder Dir(string name)
    {
        Items.Add(new LabItem(name, EntryKind.Directory, -1, NameLab.T0, false, Path + "#" + _next++));
        return this;
    }

    public LabItem? Resolve(string name)
    {
        LabItem? item = ExactFirst ? Items.FirstOrDefault(i => i.Name == name) : null;
        if (item is null && Aliases.TryGetValue(name, out var stored)) item = Items.First(i => i.Name == stored);
        if (item is null && Fold is { } fold)
        {
            string key = fold(name);
            item = Items.FirstOrDefault(i => fold(i.Name) == key);
        }
        return item ?? Items.FirstOrDefault(i => i.Name == name);
    }
}

internal sealed record LabItem(string Name, EntryKind Kind, long Size, long Modified, bool Link, string Id)
{
    public EntryData Entry => new(Name, Kind, Kind == EntryKind.Directory ? -1 : Size, Modified) { Flags = Link ? EntryFlags.Link : EntryFlags.None };
}
