using FileCat.Core.Archives.Cab;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;

namespace FileCat.Core.Content;

/// <summary>Carries cancellation and a shared allowance for a sequence of archive member reads.</summary>
internal sealed class ArchiveReadOperation(CancellationToken cancellationToken, int maxCabFolderKeys = ArchiveReadOperation.MaxCabFolderKeys)
{
    internal const long CabReplaySlackBytes = 64L * 1024 * 1024; // C-CAB-REPLAY-SLACK
    internal const int MaxCabFolderKeys = 1048576; // C-CAB-SET-FOLDERS

    private readonly object gate = new();
    private Dictionary<FolderKey, HighWater>? folders;
    private Account decoded;
    private Account physical;

    public CancellationToken CancellationToken { get; } = cancellationToken;

    /// <summary>
    /// This operation's own key, for a source without a file identity (FAT32, exFAT): the reads of one operation reuse
    /// the listing and reader the first of them built, with its decode cache, where a later operation builds its own.
    /// Without it every read of such a source opened a reader of its own and decoded from the CAB folder's start, so
    /// reading a cabinet's many small files out of order ran out of the replay slack (corpus R's R-19 cache-reverse).
    /// </summary>
    internal string ScopeKey { get; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// An operation that reads again after other listings of its archive: a copy job lists each folder between its
    /// reads, a tree comparison walks folders, drag staging reads while panels refresh. Without a file identity its
    /// listing is kept across those listings until it ends (V2-02 of the guard verification record). An operation of one
    /// read, such as a preview, is not lasting: its listing goes with the next listing of the archive, and a read still
    /// in progress keeps it through its lease (R-03 of the focused verification).
    /// </summary>
    internal bool Lasting { get; init; }

    private volatile bool ended;

    /// <summary>The operation read its last member: its listings are no longer kept for it.</summary>
    internal void End() => ended = true;

    /// <summary>Whether <see cref="End"/> was called.</summary>
    internal bool Ended => ended;

    internal void ChargeCabRecord(object revision, int folder, long decodedOffset, int decodedBytes, long physicalOffset, int physicalBytes)
    {
        lock (gate)
        {
            folders ??= [];
            var key = new FolderKey(revision, folder);
            if (!folders.TryGetValue(key, out HighWater water) && folders.Count >= Math.Min(maxCabFolderKeys, MaxCabFolderKeys))
                throw new IOException(CabTexts.ReplayError);
            try
            {
                Account nextDecoded = decoded.Add(water.Decoded, decodedOffset, decodedBytes);
                Account nextPhysical = physical.Add(water.Physical, physicalOffset, physicalBytes);
                folders[key] = new(Math.Max(water.Decoded, checked(decodedOffset + decodedBytes)),
                    Math.Max(water.Physical, checked(physicalOffset + physicalBytes)));
                decoded = nextDecoded;
                physical = nextPhysical;
            }
            catch (OverflowException error) { throw new IOException(CabTexts.ReplayError, error); }
        }
    }

    public static IContentSource? OpenContent(ResourceProvider provider, ItemRef item, ArchiveReadOperation operation,
        ContentOutputKind? output, out OutputEfsObservation? provenance)
    {
        if (provider is IArchiveOperationContent archive) return archive.OpenForOperation(item, operation, output, out provenance);
        if (output is { } purpose && provider is IUnprotectedContentOutput protectedOutput)
            return protectedOutput.OpenUnprotectedOutput(item, purpose, out provenance);
        provenance = null;
        return provider.OpenContent(item);
    }

    private readonly record struct FolderKey(object Revision, int Folder);
    private readonly record struct HighWater(long Decoded, long Physical);
    private readonly record struct Account(long First, long Repeated)
    {
        internal Account Add(long highWater, long start, int bytes)
        {
            long repeated = Math.Clamp(highWater - start, 0, bytes);
            long firstTotal = checked(First + bytes - repeated);
            long repeatedTotal = checked(Repeated + repeated);
            if (repeatedTotal > checked(CabReplaySlackBytes + firstTotal)) throw new IOException(CabTexts.ReplayError);
            return new(firstTotal, repeatedTotal);
        }
    }
}

internal interface IArchiveOperationContent
{
    IContentSource? OpenForOperation(ItemRef item, ArchiveReadOperation operation, ContentOutputKind? output,
        out OutputEfsObservation? provenance);
}
