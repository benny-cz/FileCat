using System.Runtime.CompilerServices;
using FileCat.Core.Archives.Cab;

namespace FileCat.Archives.Cab;

/// <summary>
/// The part of a logical CAB folder in one cabinet: a value in the layout's one run array (R-11), holding of the CAB
/// folder entry only what reading the records uses.
/// </summary>
internal readonly record struct CabPhysicalRun(ICabSource Source, uint CoffCabStart, ushort CCFData, ushort TypeCompress,
    int Reserve, long End, bool Damaged, bool CanSplit, bool UnsignedReserve)
{
    /// <summary>The run's CAB folder entry without its per-folder reserve, which reading the records does not use.</summary>
    internal CabFolderEntry Entry => new(CoffCabStart, CCFData, TypeCompress, default);
}

internal sealed class CabLogicalFolder(int number, bool missingStart)
{
    /// <summary>
    /// What one logical CAB folder object keeps on a 64-bit runtime: the object header and its fields (the number, the
    /// two flags, the segment of the run array and the bytes needed). The plan's memory statement uses it (§5.2.1).
    /// </summary>
    internal const int RetainedBytes = 48;

    internal int Number { get; } = number;
    internal bool MissingStart { get; } = missingStart;
    internal bool MissingEnd { get; set; }
    internal ushort Compression => Runs[0].TypeCompress;
    /// <summary>The CAB folder's physical runs in set order: a segment of the layout's one run array.</summary>
    internal ArraySegment<CabPhysicalRun> Runs { get; set; }
    internal long Needed { get; set; }
}

internal readonly record struct CabLogicalMember(CabFileEntry Entry, CabLogicalFolder? Folder,
    bool SetUnavailable, long PackedSize);

internal sealed record CabLayout(CabLogicalMember[] Members, IReadOnlyList<CabLogicalFolder> Folders, string[] TableDamage,
    int RunCount = 0)
{
    internal int FolderCount => Folders.Count;

    /// <summary>
    /// The bytes the layout keeps besides the cabinets' tables: the member array, one object per logical CAB folder and
    /// its reference, and the run array (plan §5.2.1). Each array adds its own header.
    /// </summary>
    internal long RetainedBytes =>
        ArrayBytes(Members.Length, Unsafe.SizeOf<CabLogicalMember>()) +
        ArrayBytes(Folders.Count, IntPtr.Size) + (long)Folders.Count * CabLogicalFolder.RetainedBytes +
        ArrayBytes(RunCount, Unsafe.SizeOf<CabPhysicalRun>());

    private static long ArrayBytes(long length, int element) => length == 0 ? 0 : 24 + length * element;

    internal static CabLayout Build(IReadOnlyList<CabSetVolume> volumes, bool set, CancellationToken ct)
    {
        var members = new List<CabLogicalMember>();
        var warnings = new List<string>();
        var folders = new List<CabLogicalFolder>();
        // The runs of one logical CAB folder are added one after another (a CAB folder continues only from the last
        // CAB folder of the previous cabinet into the first of the next), so each folder owns a contiguous segment.
        var runs = new List<CabPhysicalRun>();
        var firstRun = new List<int>();
        var runCount = new List<int>();
        CabLogicalFolder? previousTail = null;
        // For following a continued file across cabinets (RF-01): the logical CAB folder that continues into each
        // cabinet across a matched boundary, the one of each cabinet's last CAB folder, how each cabinet's incoming
        // entries pair with its outgoing ones (the k-th outgoing entry of one cabinet is the k-th incoming entry of the
        // next, as MatchesBoundary checks; -1 for an entry that ends there), and each member's cabinet and outgoing place.
        var heads = new CabLogicalFolder?[volumes.Count];
        var tails = new CabLogicalFolder?[volumes.Count];
        var incomingToOutgoing = new int[volumes.Count][];
        var outgoingCounts = new int[volumes.Count];
        var memberPlaces = new List<(int Volume, int Outgoing)>();
        for (int i = 0; i < volumes.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var volume = volumes[i];
            var header = volume.Header;
            var source = new CabStreamSource(volume.Stream);
            bool hasPrevious = CabSetResolver.HasPrevious(header), hasNext = CabSetResolver.HasNext(header);
            bool signed = CabSignatureLocator.Find(header, source.Length, out bool broken) is not null;
            bool reserveHint = (header.Flags & CabFormat.HasReserve) != 0 && !signed && !broken;
            bool continues = i > 0 && (HasMarkers(volumes[i - 1].Header, false) || HasMarkers(header, true));
            bool boundaryBroken = continues && (previousTail is null || header.Folders.Count == 0 ||
                !MatchesBoundary(volumes[i - 1].Header, header));
            if (boundaryBroken && previousTail is not null) previousTail.MissingEnd = true;

            bool[] damaged = CabRules.DamagedRuns(header, source.Length, out long[] runEnds);
            var mapped = new CabLogicalFolder[header.Folders.Count];
            var unavailable = new bool[mapped.Length];
            for (int f = 0; f < mapped.Length; f++)
            {
                var entry = header.Folders[f];
                var physical = new CabPhysicalRun(source, entry.CoffCabStart, entry.CCFData, entry.TypeCompress, header.CbCFData,
                    runEnds[f], damaged[f], hasNext && f == mapped.Length - 1, reserveHint);
                bool fromPrevious = f == 0 && continues && previousTail is not null;
                // Rule 3 of FORMAT A.8: the first reachable cabinet continues a CAB folder only when one of its
                // entries says so (0xFFFD or 0xFFFF); the earlier cabinet's side cannot be seen.
                var logical = fromPrevious ? previousTail! : new(folders.Count, f == 0 &&
                    (i == 0 && hasPrevious && HasMarkers(header, true) || i != 0 && boundaryBroken));
                if (!fromPrevious)
                {
                    folders.Add(logical);
                    firstRun.Add(runs.Count);
                    runCount.Add(0);
                }
                mapped[f] = logical;
                // A CAB folder whose start is missing, or that continues past a broken boundary into this cabinet,
                // holds none of this cabinet's files.
                unavailable[f] = logical.MissingStart || logical.MissingEnd;
                if (!logical.MissingEnd || runCount[logical.Number] == 0)
                {
                    if (firstRun[logical.Number] + runCount[logical.Number] != runs.Count)
                        throw new InvalidOperationException("A CAB folder's runs are not contiguous.");
                    runs.Add(physical);
                    runCount[logical.Number]++;
                }
            }
            previousTail = mapped.Length == 0 ? null : mapped[^1];
            heads[i] = continues && !boundaryBroken && mapped.Length > 0 && ReferenceEquals(mapped[0], tails[i - 1]) ? mapped[0] : null;
            tails[i] = previousTail;
            if (i == volumes.Count - 1 && hasNext && previousTail is not null && HasMarkers(header, false))
                previousTail.MissingEnd = true;
            if (header.FileTableDamage is { } detail) warnings.Add(detail);

            var counts = set ? null : new int[mapped.Length];
            if (counts is not null)
                foreach (var entry in header.Files)
                    if (entry.IFolder < Math.Min(CabFormat.FromPrevious, mapped.Length)) counts[entry.IFolder]++;
            var incoming = new List<int>();
            int outgoing = 0;
            for (int j = 0; j < header.Files.Count; j++)
            {
                if (j % CabHeader.CancelEveryEntries == 0) ct.ThrowIfCancellationRequested();
                var entry = header.Files[j];
                bool from = FromPrevious(entry), to = ToNext(entry);
                bool marker = from || to;
                int place = to ? outgoing++ : -1;
                if (from) incoming.Add(place);
                if (from && hasPrevious && i != 0) continue;
                bool allowed = (!from || hasPrevious) && (!to || hasNext);
                int index = marker ? allowed ? from ? 0 : mapped.Length - 1 : -1 : entry.IFolder;
                var folder = (uint)index < (uint)mapped.Length ? mapped[index] : null;
                bool unavailableRange = allowed && (marker && (folder is null || header.FileTableDamage is not null ||
                    from && to && mapped.Length != 1) || folder is not null && unavailable[index]);
                long packed = counts is not null && folder is not null && counts[index] == 1 && entry.CbFile != 0
                    ? EstimatePacked(header, index, source.Length) : -1;
                members.Add(new(entry, folder, unavailableRange, packed));
                memberPlaces.Add((i, place));
            }
            incomingToOutgoing[i] = incoming.ToArray();
            outgoingCounts[i] = outgoing;
        }
        // Whether the k-th outgoing entry of a cabinet ends in a cabinet that was found: its CAB folder continues into
        // the next cabinet across a matched boundary, and its entry there either ends (0xFFFD) or continues (0xFFFF) to
        // an entry that does. Computed from the last cabinet back, so a hostile chain costs one step per entry.
        var reachesEnd = new bool[volumes.Count][];
        for (int v = volumes.Count - 1; v >= 0; v--)
        {
            ct.ThrowIfCancellationRequested();
            var reaches = reachesEnd[v] = new bool[outgoingCounts[v]];
            if (v + 1 >= volumes.Count || heads[v + 1] is null || !ReferenceEquals(heads[v + 1], tails[v])) continue;
            int[] next = incomingToOutgoing[v + 1];
            for (int k = 0; k < reaches.Length; k++)
                reaches[k] = k < next.Length && (next[k] < 0 || reachesEnd[v + 1][next[k]]);
        }
        // A continuation entry needs the part of its CAB folder in the next cabinet. That part is known to be missing
        // only once the next cabinet's boundary has been checked or, for the last cabinet found, after its CAB folders
        // were mapped (R-10): such an entry is set-unavailable from the start, and its end does not raise what the
        // reader needs of the folder. An entry whose file ends in a later cabinet that was found keeps its bytes
        // (RF-01; plan §3.2, FORMAT A.8 "Continuity"). The CAB folder's other files keep the part that is present.
        var result = members.ToArray();
        for (int m = 0; m < result.Length; m++)
        {
            if (m % CabHeader.CancelEveryEntries == 0) ct.ThrowIfCancellationRequested();
            var member = result[m];
            var (volume, place) = memberPlaces[m];
            bool setUnavailable = member.SetUnavailable || ToNext(member.Entry) && member.Folder is { MissingEnd: true } &&
                !(place >= 0 && reachesEnd[volume][place]);
            if (!setUnavailable && member.Folder is { } folder)
                folder.Needed = Math.Max(folder.Needed, (long)member.Entry.UoffFolderStart + member.Entry.CbFile);
            result[m] = member with { SetUnavailable = setUnavailable };
        }
        var runArray = runs.ToArray();
        foreach (var folder in folders) folder.Runs = new(runArray, firstRun[folder.Number], runCount[folder.Number]);
        return new(result, folders.ToArray(), warnings.ToArray(), runArray.Length);
    }

    private static long EstimatePacked(CabHeader header, int folder, long length)
    {
        CabFolderEntry data = header.Folders[folder];
        long end = folder + 1 < header.Folders.Count ? header.Folders[folder + 1].CoffCabStart :
            header.CbCabinet > data.CoffCabStart && header.CbCabinet <= length ? header.CbCabinet : length;
        long packed = end - data.CoffCabStart - (long)data.CCFData * (CabFormat.DataHeaderBytes + header.CbCFData);
        return packed > 0 && packed <= length ? packed : -1;
    }

    private static bool MatchesBoundary(CabHeader left, CabHeader right)
    {
        if (left.Folders.Count == 0 || right.Folders.Count == 0 ||
            left.Folders[^1].TypeCompress != right.Folders[0].TypeCompress ||
            !ValidMiddleMarkers(left) || !ValidMiddleMarkers(right)) return false;
        var outgoing = left.Files.Where(ToNext).ToArray();
        var incoming = right.Files.Where(FromPrevious).ToArray();
        if (outgoing.Length == 0 || outgoing.Length != incoming.Length) return false;
        for (int i = 0; i < outgoing.Length; i++)
        {
            var a = outgoing[i];
            var b = incoming[i];
            if (a.CbFile != b.CbFile || a.UoffFolderStart != b.UoffFolderStart || a.Date != b.Date ||
                a.Time != b.Time || a.Attribs != b.Attribs || !a.NameBytes.Span.SequenceEqual(b.NameBytes.Span)) return false;
        }
        return true;
    }

    private static bool ValidMiddleMarkers(CabHeader header) =>
        header.Folders.Count == 1 || !header.Files.Any(entry => entry.IFolder == CabFormat.Continued);

    private static bool HasMarkers(CabHeader header, bool incoming) => header.Files.Any(incoming ? FromPrevious : ToNext);
    private static bool FromPrevious(CabFileEntry entry) => entry.IFolder is CabFormat.FromPrevious or CabFormat.Continued;
    private static bool ToNext(CabFileEntry entry) => entry.IFolder is CabFormat.ToNext or CabFormat.Continued;
}
