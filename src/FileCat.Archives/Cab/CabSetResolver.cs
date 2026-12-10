using FileCat.Core.Archives.Cab;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;

namespace FileCat.Archives.Cab;

internal sealed record CabSetVolume(string Path, Stream Stream, CabHeader Header, string? Identity, string? ChangeToken)
{
    internal string Name => System.IO.Path.GetFileName(Path);
}

internal sealed record CabSet(IReadOnlyList<CabSetVolume> Volumes, int OpenedIndex, bool Complete, string? IncompleteReason,
    IReadOnlyList<CabSetVolume> WalkedBack, IReadOnlyList<CabSetVolume> Held, Action VerifyLookups);

// The physical neighbourhood is confirmed separately from the logical contents that cross cabinet boundaries.
internal static class CabSetResolver
{
    internal const int MaxCabinets = 1024; // C-CAB-SET-MAX
    internal const int MaxFolderEntries = ArchiveReadOperation.MaxCabFolderKeys; // C-CAB-SET-FOLDERS
    internal const int MaxTableBytes = 128 * 1024 * 1024; // C-CAB-SET-TABLES
    internal const string DirectoryUnavailable = "the directory of the named cabinet could not be checked";
    private const string CabinetLimit = "the set has more than 1,024 cabinets";
    private const string EntryLimit = "the set has more entries than FileCat lists";
    private const string UnsafeName = "the set names a neighbouring cabinet in a way FileCat does not follow";
    private const string BackNotConfirmed = "the cabinets it names as earlier parts do not lead back to it";

    internal static CabSet Resolve(string path, Stream opened, CabHeader header, ICabFileAccess files, CancellationToken ct,
        string? selectedToken = null, string? selectedIdentity = null)
    {
        var selected = new CabSetVolume(path, opened, header, selectedIdentity, selectedToken);
        if (header.FileTableDamage is not null) return new([selected], 0, false, null, [], [selected], static () => { });
        if (!HasPrevious(header) && header.ICabinet != 0)
            return new([selected], 0, false, UnexpectedCabinet(CabTexts.ShortName(selected.Name)), [], [selected], static () => { });

        string directory = Path.GetDirectoryName(path) ?? ".";
        var lookups = new Dictionary<string, CabLookup>(StringComparer.Ordinal);
        var held = new Dictionary<string, CabSetVolume>(StringComparer.Ordinal) { [selected.Name] = selected };
        var invalid = new HashSet<string>(StringComparer.Ordinal);
        CabNameIndex? names = null;
        bool scanned = false;
        // Once a cabinet would pass an entry or table budget, the set is incomplete and no further
        // cabinet is opened (FORMAT A.8); cabinets already held can still be named again.
        bool budgetReached = false;
        int folderEntries = header.Folders.Count, fileEntries = header.Files.Count;
        long tableBytes = header.TableBytes;
        try
        {
            var backward = new List<CabSetVolume> { selected };
            string? backwardReason = null;
            while (HasPrevious(backward[^1].Header))
            {
                var previous = Neighbour(backward[^1], forward: false, out backwardReason);
                if (previous is null) break;
                backward.Add(previous);
            }

            var impossible = new HashSet<CabSetVolume>();
            var confirmed = new List<CabSetVolume>();
            int earliest = backward.Count - 1;
            for (; earliest > 0; earliest--)
            {
                confirmed.Clear();
                var part = backward[earliest];
                while (part != selected && impossible.Add(part))
                {
                    confirmed.Add(part);
                    if (!HasNext(part.Header) || Neighbour(part, forward: true, out _) is not { } next) break;
                    part = next;
                }
                if (part == selected) break;
            }

            string? incomplete = null;
            if (earliest == 0)
            {
                confirmed.Clear();
                confirmed.Add(selected);
                while (HasNext(confirmed[^1].Header))
                {
                    var next = Neighbour(confirmed[^1], forward: true, out incomplete);
                    if (next is null) break;
                    confirmed.Add(next);
                }
            }
            else confirmed.Add(selected);
            int openedIndex = earliest == 0 ? 0 : confirmed.Count - 1;
            var first = confirmed[0];
            if (earliest != backward.Count - 1) incomplete = BackNotConfirmed;
            else if (HasPrevious(first.Header)) incomplete = backwardReason ?? DirectoryUnavailable;
            bool complete = incomplete is null && !HasPrevious(first.Header) &&
                (openedIndex != 0 || !HasNext(confirmed[^1].Header));

            var walkedBack = backward.Skip(1).ToArray();
            var keep = openedIndex == 0 ? confirmed.ToArray() : new[] { selected }.Concat(walkedBack).ToArray();
            var retained = keep.ToHashSet();
            foreach (var volume in held.Values.Distinct())
                if (!retained.Contains(volume)) volume.Stream.Dispose();
            return new(confirmed.ToArray(), openedIndex, complete, incomplete, walkedBack, keep, VerifyLater(files, directory, lookups));
        }
        catch
        {
            foreach (var volume in held.Values.Distinct())
                if (volume != selected) volume.Stream.Dispose();
            throw;
        }
        finally { if (files is CabDiskFiles disk) disk.ReleaseNames(); }

        CabSetVolume? Neighbour(CabSetVolume current, bool forward, out string? reason)
        {
            ct.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> raw = (forward ? current.Header.CabinetNext : current.Header.CabinetPrev).GetValueOrDefault().Span;
            string requested = CabNames.Decode(raw, 0, out _, out _);
            string display = CabTexts.ShortName(requested);
            reason = null;
            if (held.Count >= MaxCabinets && (names?.Find(requested).ExactName is not string existing || !held.ContainsKey(existing)))
            {
                reason = CabinetLimit;
                return null;
            }
            if (!CabNames.IsNeighbourName(raw))
            {
                reason = UnsafeName;
                return null;
            }
            if (!scanned)
            {
                scanned = true;
                try { names = new CabNameIndex(files.ListNames(directory), ct); }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or NotSupportedException) { }
                if (names?.Find(selected.Name).ExactName is { } spelling && !held.ContainsKey(spelling))
                {
                    held.Remove(selected.Name);
                    held.Add(spelling, selected);
                }
            }
            if (names is null)
            {
                reason = DirectoryUnavailable;
                return null;
            }
            if (!lookups.TryGetValue(requested, out var lookup))
            {
                lookup = Observe(files, names, requested);
                lookups.Add(requested, lookup);
            }
            if (lookup.Ambiguous)
            {
                reason = $"more than one file matches “{display}”";
                return null;
            }
            if (lookup.ExactName is not { } leaf)
            {
                reason = $"“{display}” was not found";
                return null;
            }
            string incoherent = UnexpectedCabinet(display);
            if (!held.TryGetValue(leaf, out var nextVolume))
            {
                if (invalid.Contains(leaf)) { reason = incoherent; return null; }
                if (budgetReached) { reason = EntryLimit; return null; }
                string unavailable = $"“{display}” could not be opened as a regular file";
                if (lookup.State is not { IsRegular: true, Identity: not null, ChangeToken: not null })
                {
                    reason = unavailable;
                    return null;
                }
                Stream? stream = null;
                string nextPath = Path.Combine(directory, leaf);
                try
                {
                    stream = files.OpenRead(nextPath, followFinalLink: false);
                    string? token = GetToken(stream);
                    // A volume without change evidence (FAT32, exFAT) gives no cabinet of the set a token; its listing
                    // is then never reused. A neighbour without one beside a cabinet that has one is not trusted.
                    if (stream.Length != lookup.State.Length || stream is FileStream && token is null && selectedToken is not null)
                    { reason = unavailable; return null; }
                    var source = new CabStreamSource(stream);
                    var next = CabHeader.Read(source, 0, source.Length, ct);
                    if (next.FileTableDamage is not null || next.SetId != header.SetId || !HasPrevious(next) && next.ICabinet != 0)
                    { invalid.Add(leaf); reason = incoherent; return null; }
                    if (next.Folders.Count > MaxFolderEntries - folderEntries ||
                        next.Files.Count > ArchiveProvider.MaxEntries - fileEntries || next.TableBytes > MaxTableBytes - tableBytes)
                    { budgetReached = true; reason = EntryLimit; return null; }
                    nextVolume = new(nextPath, stream, next, lookup.State.Identity, token);
                    held.Add(leaf, nextVolume);
                    stream = null;
                    folderEntries += next.Folders.Count;
                    fileEntries += next.Files.Count;
                    tableBytes += next.TableBytes;
                }
                catch (InvalidDataException) { invalid.Add(leaf); reason = incoherent; return null; }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                { reason = unavailable; return null; }
                finally { stream?.Dispose(); }
            }
            var linked = nextVolume.Header;
            bool coherent = forward
                ? HasPrevious(linked) && linked.ICabinet == (int)current.Header.ICabinet + 1
                : HasNext(linked) && linked.ICabinet < current.Header.ICabinet;
            if (coherent) return nextVolume;
            reason = incoherent;
            return null;
        }

    }

    private static CabLookup Observe(ICabFileAccess files, CabNameIndex index, string requested)
    {
        var result = index.Find(requested);
        if (result.ExactName is not { } leaf) return result;
        try { return result with { State = files.ObserveLeaf(leaf) }; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { return result with { State = new(leaf, false, null, 0, null) }; }
    }

    private static Action VerifyLater(ICabFileAccess files, string directory, Dictionary<string, CabLookup> lookups) => () =>
    {
        if (lookups.Count == 0) return;
        lock (lookups)
        {
            try
            {
                var current = new CabNameIndex(files.ListNames(directory), CancellationToken.None);
                foreach (var (requested, before) in lookups)
                    if (Observe(files, current, requested) != before)
                        throw new IOException("The set of archive volumes changed since its catalog was built.");
            }
            finally { if (files is CabDiskFiles disk) disk.ReleaseNames(); }
        }
    };

    internal static bool HasPrevious(CabHeader header) => (header.Flags & CabFormat.HasPrevious) != 0;
    internal static bool HasNext(CabHeader header) => (header.Flags & CabFormat.HasNext) != 0;
    private static string UnexpectedCabinet(string displayedName) => $"“{displayedName}” is not the cabinet the set expects";
    private static string? GetToken(Stream stream) => stream is FileStream file ? SourceChangeToken.FromHandle(file.SafeFileHandle) : null;
}

internal readonly record struct CabLookup(string? ExactName, bool Ambiguous, CabLeafState State = default);

internal sealed class CabNameIndex
{
    internal const int MaxNames = 65536; // C-CAB-SET-NAMES
    internal const int MaxNameUnits = 8388608; // C-CAB-SET-NAME-UNITS
    private readonly HashSet<string> exact = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> folded = new(StringComparer.OrdinalIgnoreCase);

    internal CabNameIndex(IReadOnlyList<string> names, CancellationToken ct)
    {
        if (names.Count > MaxNames) throw new IOException(CabSetResolver.DirectoryUnavailable);
        int units = 0;
        for (int i = 0; i < names.Count; i++)
        {
            if (i % CabHeader.CancelEveryEntries == 0) ct.ThrowIfCancellationRequested();
            string name = names[i];
            if (name.Length > MaxNameUnits - units || !exact.Add(name))
                throw new IOException(CabSetResolver.DirectoryUnavailable);
            units += name.Length;
            if (!folded.TryAdd(name, name)) folded[name] = null;
        }
    }

    internal CabLookup Find(string name)
    {
        if (exact.Contains(name)) return new(name, false);
        if (!folded.TryGetValue(name, out string? matched)) return default;
        return new(matched, matched is null);
    }
}
