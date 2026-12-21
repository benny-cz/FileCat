using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using FileCat.Core.Resources;

namespace FileCat.Core.Compare;

/// <summary>
/// Name equivalence per target folder, for Compare and Sync in both front ends (review finding C-02): which names a
/// folder may resolve to one file, so that a plan never copies one spelling and removes another that is the target's only
/// copy. For each target folder it decides whether lookups run and which key groups names:
/// <list type="bullet">
/// <item>no lookups, exact names, on a static allow-list: Linux ext2/3/4, f2fs and tmpfs folders without the casefold
/// flag, btrfs, and xfs without ascii-ci;</item>
/// <item>NFC alone, with lookups, for folders known to keep case variants apart: case-sensitive APFS and HFSX, NTFS
/// folders with the case-sensitive flag, and folders whose probe showed it;</item>
/// <item>the wide key (<see cref="NameKeys.Wide"/>), with lookups, for every other folder.</item>
/// </list>
/// Exact names pair first. Then, per group of the key: one entry is an ordinary item, but a name only in the source is
/// looked up in the target and held back when anything answers; one name only in the source and one only in the target
/// pair when the target confirms they are one file (the same file ID, or where IDs do not count, the same type, size and
/// modification time), and are otherwise both held back; any other group may collide, and nothing in it is synchronized.
/// FileCat never pairs through its own tables alone. A comparison, which has no target, runs the same rules with lookups
/// on each side and flags what a synchronization would hold back.
/// </summary>
public sealed class NameEquivalence
{
    /// <summary>Lookups at a time on network file systems, FUSE and SFTP; one at a time elsewhere.</summary>
    public const int NetworkParallelism = 16;

    private readonly Func<Location, IFolderNameFacts?> _facts;
    private readonly Action<NameCheckProgress>? _progress;
    private readonly ConcurrentDictionary<string, NameKey> _probedDevices = new(StringComparer.Ordinal);
    private long _done, _total, _reportedAt;

    /// <param name="facts">The facts of a folder's provider; null where a provider has none (archives, result sets), whose
    /// folders pair names exactly.</param>
    /// <param name="progress">How far the lookups have come, at most a few times a second and when a folder's are done.</param>
    public NameEquivalence(Func<Location, IFolderNameFacts?> facts, Action<NameCheckProgress>? progress = null)
    {
        _facts = facts;
        _progress = progress;
    }

    /// <summary>Each folder's facts from its provider (<see cref="ResourceProvider.NameFacts"/>).</summary>
    public static NameEquivalence For(ProviderRegistry providers, Action<NameCheckProgress>? progress = null) =>
        new(location => providers.TryGet(location.Scheme, out var provider) ? provider?.NameFacts : null, progress);

    /// <summary>The lookups planned and done so far.</summary>
    public NameCheckProgress Progress => new(Interlocked.Read(ref _done), Interlocked.Read(ref _total));

    /// <summary>Tests: each target folder's rule, as decided.</summary>
    internal Action<Location, FolderNameRule>? RuleDecided { get; set; }

    /// <summary>
    /// Pairs two listings of a comparison, in both directions: exact names, then each side's names looked up on the other.
    /// Runs its lookups on the calling thread (and helper threads on network folders): call it where I/O may block.
    /// </summary>
    /// <param name="intoRight">Whether to decide the direction left to right (false where a folder above already holds it back).</param>
    public IReadOnlyList<NamePair> Pair(Location left, IReadOnlyList<EntryData> leftItems, Location right, IReadOnlyList<EntryData> rightItems,
        CancellationToken ct, bool intoRight = true, bool intoLeft = true)
    {
        var exact = ExactPairing.Of(leftItems, rightItems);
        var lr = intoRight ? Analyze(right, leftItems, rightItems, exact.LeftPartner, exact.RightPartner, ct) : null;
        var rl = intoLeft ? Analyze(left, rightItems, leftItems, exact.RightPartner, exact.LeftPartner, ct) : null;
        return Combine(leftItems, rightItems, exact, lr, rl);
    }

    /// <summary>The rows of two listings paired by their exact names only, with nothing looked up and nothing grouped.</summary>
    public static IReadOnlyList<NamePair> Exact(IReadOnlyList<EntryData> left, IReadOnlyList<EntryData> right) =>
        Combine(left, right, ExactPairing.Of(left, right), null, null);

    /// <summary>The same, with each direction's work run by <paramref name="run"/> (on the target folder's device worker).</summary>
    internal async Task<IReadOnlyList<NamePair>> PairAsync(Location left, IReadOnlyList<EntryData> leftItems, Location right,
        IReadOnlyList<EntryData> rightItems, Func<Location, Func<Direction>, Task<Direction>> run, CancellationToken ct,
        bool intoRight = true, bool intoLeft = true)
    {
        var exact = ExactPairing.Of(leftItems, rightItems);
        var lr = intoRight ? await run(right, () => Analyze(right, leftItems, rightItems, exact.LeftPartner, exact.RightPartner, ct)).ConfigureAwait(false) : null;
        var rl = intoLeft ? await run(left, () => Analyze(left, rightItems, leftItems, exact.RightPartner, exact.LeftPartner, ct)).ConfigureAwait(false) : null;
        return Combine(leftItems, rightItems, exact, lr, rl);
    }

    /// <summary>The key a known class of file system decides by itself; null where the folder's probe decides.
    /// A presentation matcher may use the wide key conservatively for that unknown case.</summary>
    public static NameKey? KnownKey(FolderFacts facts) => facts.Class switch
    {
        FolderClass.Ext or FolderClass.F2fs or FolderClass.Tmpfs or FolderClass.Xfs => facts.CaseFold == false ? NameKey.Exact : NameKey.Wide,
        FolderClass.Btrfs => NameKey.Exact,
        // NTFS folders without the flag always take the wide key: Linux NTFS drivers, WSL1 and Cygwin can write case
        // variants into them, which Win32 lookups then merge.
        FolderClass.Windows or FolderClass.Apfs or FolderClass.Hfs => facts.CaseSensitive == true ? NameKey.Canonical : NameKey.Wide,
        FolderClass.Fat or FolderClass.ExFat => NameKey.Wide,
        _ => null,
    };

    private static string Why(FolderFacts facts, NameKey key, bool probed)
    {
        string type = facts.TypeName ?? facts.Class.ToString();
        return key switch
        {
            NameKey.Exact => $"{type} stores names exactly: they pair by their exact spelling, with no lookups.",
            NameKey.Canonical => probed
                ? $"{type}: the probe found no unlisted case variant, so this folder keeps case variants apart (NFC alone)."
                : $"{type} keeps case variants apart here (NFC alone).",
            _ => probed
                ? $"{type}: the probe could not show that this folder keeps case variants apart (the wide key)."
                : $"{type} may resolve names that differ in case or form to one file (the wide key).",
        };
    }

    /// <summary>
    /// The probe of a folder outside the known classes: a listed name with an ASCII letter, and a case variant of it that
    /// the folder does not list, looked up. The listed name itself is looked up first: after a stale listing, or a file
    /// deleted since, "not found" for its variant would prove nothing, so such a name is passed over (three at most).
    /// The listed name found and its variant not: the folder keeps case variants apart (NFC alone). Anything else keeps
    /// the wide key: the variant found, a lookup error, or no name to probe. Two listed names that differ only in case
    /// prove nothing (a folder can store both and resolve both to one file). A definite answer (the variant not found, or
    /// found as the listed name's own file) holds for other folders only on the same device, and only where that file
    /// system has one case rule for all its folders.
    /// </summary>
    private NameKey Probe(FolderFacts facts, IReadOnlyList<EntryData> listed, INameLookupSession session, IFolderNameFacts provider,
        CancellationToken ct, out bool probed)
    {
        probed = false;
        string? device = facts.OneCaseRule && !facts.Network ? facts.Device : null;
        if (device is not null && _probedDevices.TryGetValue(device, out var known))
        {
            probed = true;
            return known;
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in listed) if (entry.Kind != EntryKind.Parent) names.Add(entry.Name);
        int gone = 0;
        foreach (var entry in listed)
        {
            if (entry.Kind == EntryKind.Parent || !entry.Name.Any(char.IsAsciiLetter) || provider.RefuseName(entry.Name) is not null) continue;
            string? variant = CaseVariants(entry.Name).FirstOrDefault(v => !names.Contains(v) && provider.RefuseName(v) is null);
            if (variant is null) continue;
            AddPlanned(2);
            var original = LookupSafely(session, entry.Name, ct);
            Done();
            probed = true;
            if (original.Outcome != NameLookupOutcome.Found)
            {
                // The listed name no longer answers: its variant's lookup is skipped, and nothing is learned.
                Done();
                if (++gone == 3) return NameKey.Wide;
                continue;
            }
            var found = LookupSafely(session, variant, ct);
            Done();
            var key = found.Outcome == NameLookupOutcome.NotFound ? NameKey.Canonical : NameKey.Wide;
            bool definite = found.Outcome == NameLookupOutcome.NotFound ||
                found.Outcome == NameLookupOutcome.Found && original.FileId is { } id && found.FileId == id;
            if (device is not null && definite) _probedDevices.TryAdd(device, key);
            return key;
        }
        return NameKey.Wide;
    }

    /// <summary>Case variants of a name, by its ASCII letters: all swapped, all upper, all lower, then one letter at a time.</summary>
    internal static IEnumerable<string> CaseVariants(string name)
    {
        static char Swap(char c) => char.IsAsciiLetterUpper(c) ? char.ToLowerInvariant(c) : char.IsAsciiLetterLower(c) ? char.ToUpperInvariant(c) : c;
        yield return string.Create(name.Length, name, (span, source) => { for (int i = 0; i < span.Length; i++) span[i] = Swap(source[i]); });
        yield return string.Create(name.Length, name, (span, source) => { for (int i = 0; i < span.Length; i++) span[i] = char.IsAsciiLetterLower(source[i]) ? char.ToUpperInvariant(source[i]) : source[i]; });
        yield return string.Create(name.Length, name, (span, source) => { for (int i = 0; i < span.Length; i++) span[i] = char.IsAsciiLetterUpper(source[i]) ? char.ToLowerInvariant(source[i]) : source[i]; });
        int swapped = 0;
        for (int i = 0; i < name.Length && swapped < 8; i++)
        {
            if (!char.IsAsciiLetter(name[i])) continue;
            swapped++;
            var chars = name.ToCharArray();
            chars[i] = Swap(chars[i]);
            yield return new string(chars);
        }
    }

    /// <summary>One entry of a direction: an exact pair, a name only in the source, or one only in the target.</summary>
    private readonly record struct Entry(int Source, int Target, string Name)
    {
        public bool SourceOnly => Target < 0;
        public bool TargetOnly => Source < 0;
    }

    /// <summary>What one direction decided: verdicts by source and by target index, and the pairs the target confirmed.</summary>
    internal sealed class Direction
    {
        public FolderNameRule? Rule;
        public readonly Dictionary<int, NameVerdict> Source = [];
        public readonly Dictionary<int, NameVerdict> Target = [];
        public readonly Dictionary<int, int> Confirmed = [];

        public NameVerdict? OfSource(int index) => index >= 0 && Source.TryGetValue(index, out var v) ? v : null;
        public NameVerdict? OfTarget(int index) => index >= 0 && Target.TryGetValue(index, out var v) ? v : null;
    }

    /// <summary>
    /// One direction: <paramref name="source"/> synchronized into <paramref name="targetFolder"/>, which lists
    /// <paramref name="target"/>. <paramref name="sourcePartner"/> and <paramref name="targetPartner"/> are the exact pairs.
    /// </summary>
    private Direction Analyze(Location targetFolder, IReadOnlyList<EntryData> source, IReadOnlyList<EntryData> target,
        int[] sourcePartner, int[] targetPartner, CancellationToken ct)
    {
        var result = new Direction();
        var provider = _facts(targetFolder);
        if (provider is null)
        {
            result.Rule = new FolderNameRule(NameKey.Exact, null, "This kind of folder has no lookups: names pair by their exact spelling.");
            RuleDecided?.Invoke(targetFolder, result.Rule);
            return result;
        }
        ct.ThrowIfCancellationRequested();
        FolderFacts facts;
        try { facts = provider.Describe(targetFolder, ct); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            // Facts that cannot be read leave the folder outside the known classes: lookups, and the wide key unless probed.
            facts = new FolderFacts(FolderClass.Unknown) { TypeName = "unknown (" + ex.Message + ")" };
        }
        var known = KnownKey(facts);
        if (known == NameKey.Exact)
        {
            result.Rule = new FolderNameRule(NameKey.Exact, facts, Why(facts, NameKey.Exact, false));
            RuleDecided?.Invoke(targetFolder, result.Rule);
            return result;
        }

        // A name the target cannot hold is refused before any lookup (the plan reports it): it is never looked up or grouped.
        var entries = new List<Entry>(source.Count + target.Count);
        // Win32 writes and opens a refused "report.txt." as "report.txt": what each refused name is, stripped of its
        // trailing dots and spaces, under the wide key.
        var refusedAs = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int s = 0; s < source.Count; s++)
        {
            if (source[s].Kind == EntryKind.Parent) continue;
            if (sourcePartner[s] >= 0) entries.Add(new Entry(s, sourcePartner[s], source[s].Name));
            else if (provider.RefuseName(source[s].Name) is null) entries.Add(new Entry(s, -1, source[s].Name));
            else if (source[s].Name.TrimEnd('.', ' ') is { Length: > 0 } stripped && stripped.Length < source[s].Name.Length)
                refusedAs.TryAdd(NameKeys.Wide(stripped), source[s].Name);
        }
        for (int t = 0; t < target.Count; t++)
            if (target[t].Kind != EntryKind.Parent && targetPartner[t] < 0) entries.Add(new Entry(-1, t, target[t].Name));
        // The target's entry by a refused name's stripped spelling is likely that name's only copy here, written by a
        // Windows program: held back, so Mirror never removes it while the name itself is not synchronized (C2 review).
        if (refusedAs.Count > 0)
            foreach (var e in entries)
                if (e.TargetOnly && refusedAs.TryGetValue(NameKeys.Wide(e.Name), out var refused))
                    Hold(result, e, new NameVerdict(NameVerdictKind.HeldBack,
                        $"Not synchronized: the source's {Quote(refused)}, which this folder cannot hold, is written and opened here as {Quote(e.Name)}"));
        var wide = new string[entries.Count];
        var wideCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < entries.Count; i++)
        {
            wide[i] = NameKeys.Wide(entries[i].Name);
            wideCounts[wide[i]] = wideCounts.GetValueOrDefault(wide[i]) + 1;
        }
        bool anyGroup = wideCounts.Values.Any(n => n > 1);
        bool anySourceOnly = entries.Any(e => e.SourceOnly);
        // Nothing only in the source and nothing that any key could group: no lookups, and no probe.
        if (!anySourceOnly && !anyGroup)
        {
            result.Rule = new FolderNameRule(known ?? NameKey.Wide, facts, Why(facts, known ?? NameKey.Wide, false));
            RuleDecided?.Invoke(targetFolder, result.Rule);
            return result;
        }

        using var session = OpenLookups(provider, targetFolder, ct);
        bool probed = false;
        // The key only matters where the wide key groups names; otherwise every group has one entry under either key.
        var key = known ?? (anyGroup ? Probe(facts, target, session, provider, ct, out probed) : NameKey.Wide);
        result.Rule = new FolderNameRule(key, facts, Why(facts, key, probed || known is null && anyGroup));
        RuleDecided?.Invoke(targetFolder, result.Rule);
        var groupKeys = key == NameKey.Wide ? wide : entries.Select(e => NameKeys.Canonical(e.Name)).ToArray();
        var groups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int i = 0; i < entries.Count; i++)
        {
            if (!groups.TryGetValue(groupKeys[i], out var members)) groups[groupKeys[i]] = members = [];
            members.Add(i);
        }

        // The first lookups: each name only in the source, alone or against one name only in the target (and that target
        // name's file ID, where IDs count).
        var wanted = new List<string>();
        foreach (var members in groups.Values)
        {
            if (members.Count == 1 && entries[members[0]].SourceOnly) wanted.Add(entries[members[0]].Name);
            else if (TwoSided(members) is (int so, int to))
            {
                wanted.Add(entries[so].Name);
                if (facts.FileIdsCount) wanted.Add(entries[to].Name);
            }
        }
        var found = new Dictionary<string, NameLookup>(StringComparer.Ordinal);
        RunLookups(session, wanted, found, facts.Network, ct);

        var resolved = new List<(int Entry, NameLookup Lookup)>();
        foreach (var members in groups.Values)
        {
            if (members.Count == 1)
            {
                var e = entries[members[0]];
                if (!e.SourceOnly || !found[e.Name].Resolves) continue;
                var lookup = found[e.Name];
                Hold(result, e, new NameVerdict(NameVerdictKind.HeldBack, lookup.Outcome == NameLookupOutcome.Failed
                    ? $"Not synchronized: the target could not be asked about {Quote(e.Name)} ({lookup.Error}), so it may already resolve it"
                    : $"Not synchronized: the target already resolves {Quote(e.Name)}"));
                resolved.Add((members[0], lookup));
                // Under NFC alone, the target's case variants of it are held back too, as the wide key would have grouped them.
                if (key != NameKey.Wide)
                    for (int i = 0; i < entries.Count; i++)
                        if (!entries[i].SourceOnly && i != members[0] && wide[i] == wide[members[0]])
                            Hold(result, entries[i], new NameVerdict(NameVerdictKind.HeldBack,
                                $"Not synchronized: it may be one file with {Quote(e.Name, entries[i].Name)} from the source, which the target already resolves"));
                continue;
            }
            if (TwoSided(members) is (int sourceOnly, int targetOnly))
            {
                Entry s = entries[sourceOnly], t = entries[targetOnly];
                var lookup = found[s.Name];
                NameLookup? listed = facts.FileIdsCount ? found[t.Name] : null;
                if (Confirms(lookup, listed, target[t.Target], facts.FileIdsCount))
                {
                    result.Confirmed[s.Source] = t.Target;
                    continue;
                }
                var unconfirmed = new NameVerdict(NameVerdictKind.Unconfirmed,
                    $"Not synchronized: {Quote(s.Name, t.Name)} and {Quote(t.Name, s.Name)} may name one file in the target, which did not confirm it");
                Hold(result, s, unconfirmed);
                Hold(result, t, unconfirmed);
                if (lookup.Resolves) resolved.Add((sourceOnly, lookup));
                continue;
            }
            foreach (int member in members)
            {
                var others = members.Where(m => m != member).Select(m => entries[m].Name).ToArray();
                Hold(result, entries[member], new NameVerdict(NameVerdictKind.Collides,
                    $"May collide in the target with {QuoteAll(others, entries[member].Name)}; not synchronized"));
            }
        }

        // What a name only in the source resolved to: where file IDs count, the listed entry with the returned ID (an 8.3
        // short name, a name that ZFS formKC resolves); elsewhere every listed entry whose type, size and modification
        // time match the lookup's.
        if (resolved.Count > 0)
        {
            bool byId = facts.FileIdsCount && resolved.Any(r => r.Lookup.FileId is not null);
            if (byId)
                RunLookups(session, entries.Where(e => !e.SourceOnly).Select(e => e.Name).ToList(), found, facts.Network, ct);
            // The target's entries by file ID, so a resolved name finds its entries without reading the whole folder again: n
            // names against n entries took n * n steps (C2 review: 40,000 against 40,000 took 12 s on the device worker).
            Dictionary<string, List<int>>? byFileId = null;
            if (byId)
            {
                byFileId = new(StringComparer.Ordinal);
                for (int i = 0; i < entries.Count; i++)
                    if (!entries[i].SourceOnly && found.TryGetValue(entries[i].Name, out var listedEntry) && listedEntry.FileId is { } listedId)
                    {
                        if (!byFileId.TryGetValue(listedId, out var same)) byFileId[listedId] = same = [];
                        same.Add(i);
                    }
            }
            foreach (var (index, lookup) in resolved)
            {
                // A lookup that found nothing (it failed, which counts as found) matches no entry: nothing to read.
                if (lookup.Outcome != NameLookupOutcome.Found) continue;
                var from = entries[index];
                var to = new List<string>();
                IEnumerable<int> candidates = facts.FileIdsCount && lookup.FileId is { } lookedUpId
                    ? byFileId?.GetValueOrDefault(lookedUpId) ?? []
                    : Enumerable.Range(0, entries.Count);
                foreach (int i in candidates)
                {
                    var e = entries[i];
                    if (e.SourceOnly) continue;
                    bool same = facts.FileIdsCount && lookup.FileId is { } id
                        ? found.TryGetValue(e.Name, out var listed) && listed.FileId == id
                        : MayMatch(lookup, target[e.Target]);
                    if (!same) continue;
                    to.Add(e.Name);
                    Hold(result, e, new NameVerdict(NameVerdictKind.HeldBack,
                        $"Not synchronized: {Quote(from.Name, e.Name)} from the source resolves to it in the target"));
                }
                if (to.Count > 0 && result.Source.TryGetValue(from.Source, out var held) && held.Kind == NameVerdictKind.HeldBack &&
                    lookup.Outcome == NameLookupOutcome.Found)
                    result.Source[from.Source] = held with
                    {
                        Reason = $"Not synchronized: the target already resolves {Quote(from.Name, to[0])}, to {QuoteAll(to, from.Name)}",
                    };
            }
        }
        return result;

        (int SourceOnly, int TargetOnly)? TwoSided(List<int> members)
        {
            if (members.Count != 2) return null;
            Entry a = entries[members[0]], b = entries[members[1]];
            return a.SourceOnly && b.TargetOnly ? (members[0], members[1]) : b.SourceOnly && a.TargetOnly ? (members[1], members[0]) : null;
        }
    }

    /// <summary>
    /// Whether a lookup confirms that a source name and a listed target entry are one file: the listed entry's file ID,
    /// queried the same way, where IDs count; otherwise the same type, size and modification time.
    /// </summary>
    private static bool Confirms(NameLookup lookup, NameLookup? listed, in EntryData entry, bool idsCount)
    {
        if (lookup.Outcome != NameLookupOutcome.Found) return false;
        if (idsCount && lookup.FileId is { } id && listed is { Outcome: NameLookupOutcome.Found, FileId: { } listedId })
            return string.Equals(id, listedId, StringComparison.Ordinal);
        return SameKind(lookup, entry) && (entry.IsContainer || lookup.Size >= 0 && entry.Size >= 0 && lookup.Size == entry.Size) &&
            lookup.ModifiedTicks > 0 && entry.Modified > 0 && lookup.ModifiedTicks == entry.Modified;
    }

    /// <summary>Whether a listed entry may be what a lookup found: nothing it states differs (an unknown size or time may).</summary>
    private static bool MayMatch(NameLookup lookup, in EntryData entry)
    {
        if (lookup.Outcome != NameLookupOutcome.Found) return false;
        return SameKind(lookup, entry) &&
            (entry.IsContainer || lookup.Size < 0 || entry.Size < 0 || lookup.Size == entry.Size) &&
            (lookup.ModifiedTicks <= 0 || entry.Modified <= 0 || lookup.ModifiedTicks == entry.Modified);
    }

    private static bool SameKind(NameLookup lookup, in EntryData entry) =>
        lookup.IsLink == entry.Has(EntryFlags.Link) && (lookup.IsLink || lookup.IsDirectory == entry.IsContainer);

    private static void Hold(Direction result, Entry entry, NameVerdict verdict)
    {
        if (entry.Source >= 0) Keep(result.Source, entry.Source, verdict);
        if (entry.Target >= 0) Keep(result.Target, entry.Target, verdict);

        static void Keep(Dictionary<int, NameVerdict> verdicts, int index, NameVerdict verdict)
        {
            if (!verdicts.TryGetValue(index, out var old) || old.Kind < verdict.Kind) verdicts[index] = verdict;
        }
    }

    private void RunLookups(INameLookupSession session, IReadOnlyList<string> names, Dictionary<string, NameLookup> into, bool network,
        CancellationToken ct)
    {
        var todo = names.Where(n => !into.ContainsKey(n)).Distinct(StringComparer.Ordinal).ToArray();
        if (todo.Length == 0) return;
        AddPlanned(todo.Length);
        var results = new NameLookup[todo.Length];
        int workers = network ? Math.Min(NetworkParallelism, todo.Length) : 1;
        if (workers <= 1)
        {
            for (int i = 0; i < todo.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                results[i] = LookupSafely(session, todo[i], ct);
                Done();
            }
        }
        else
        {
            int next = -1;
            // When each worker's lookup started (0 between lookups): the device call's hang clock follows the oldest still
            // waiting, so one lookup slower than the threshold is reported while the others answer (review round 3).
            var started = new long[workers];
            var clock = new object();
            // The first lookup that fails in an unexpected way stops the others: the compare fails anyway (review round 5).
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // Dedicated threads: the lookups block on the network, which the shared thread pool must not wait for.
            var threads = Enumerable.Range(0, workers).Select(worker => Task.Factory.StartNew(() =>
            {
                for (int i; !stop.IsCancellationRequested && (i = Interlocked.Increment(ref next)) < todo.Length;)
                {
                    lock (clock) started[worker] = System.Diagnostics.Stopwatch.GetTimestamp();
                    try { results[i] = LookupSafely(session, todo[i], stop.Token, progress: false); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        stop.Cancel();
                        throw;
                    }
                    finally
                    {
                        // A lookup that answered, failed or was stopped no longer waits. Its slot is cleared and the clock set
                        // under one lock, so no ended lookup's start is ever written after it ended (review round 4).
                        lock (clock)
                        {
                            started[worker] = 0;
                            long oldest = 0;
                            foreach (long at in started)
                                if (at > 0 && (oldest == 0 || at < oldest)) oldest = at;
                            Threading.DeviceIoScheduler.CallProgressed(oldest > 0 ? oldest : null);
                        }
                    }
                    Done();
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
            try { Task.WaitAll(threads, CancellationToken.None); }
            catch (AggregateException ex) when (ex.InnerExceptions.All(e => e is OperationCanceledException)) { }
            ct.ThrowIfCancellationRequested();
        }
        for (int i = 0; i < todo.Length; i++) into[todo[i]] = results[i];
        Report(force: true);
    }

    /// <summary>The folder's lookups; where they cannot be opened, every lookup fails, which counts as found.</summary>
    private static INameLookupSession OpenLookups(IFolderNameFacts provider, Location folder, CancellationToken ct)
    {
        try { return provider.OpenLookups(folder, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException
            or OperationCanceledException)
        {
            return new Unavailable(ex.Message);
        }
    }

    private sealed class Unavailable(string error) : INameLookupSession
    {
        public NameLookup Lookup(string name, CancellationToken ct) => NameLookup.Failure("the folder's lookups could not be opened: " + error);
        public void Dispose() { }
    }

    /// <param name="progress">Whether the answer restarts the device call's hang clock: one lookup at a time; side by side
    /// the caller sets it from the oldest lookup still waiting.</param>
    private static NameLookup LookupSafely(INameLookupSession session, string name, CancellationToken ct, bool progress = true)
    {
        try { return session.Lookup(name, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException
            or ArgumentException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            // Anything but "not found" counts as found.
            return NameLookup.Failure(ex.Message);
        }
        finally
        {
            // An answered lookup is progress: the device call's hang clock measures one lookup, not the folder's (C2 review).
            if (progress) Threading.DeviceIoScheduler.CallProgressed();
        }
    }

    private void AddPlanned(int count)
    {
        Interlocked.Add(ref _total, count);
        Report(force: true);
    }

    private void Done()
    {
        Interlocked.Increment(ref _done);
        Report(force: false);
    }

    private void Report(bool force)
    {
        if (_progress is null) return;
        long now = Environment.TickCount64, last = Interlocked.Read(ref _reportedAt);
        if (!force && now - last < 100) return;
        if (!force && Interlocked.CompareExchange(ref _reportedAt, now, last) != last) return;
        if (force) Interlocked.Exchange(ref _reportedAt, now);
        _progress(Progress);
    }

    /// <summary>The rows of two listings: exact and confirmed pairs, then what is on one side only, with both directions' verdicts.</summary>
    private static List<NamePair> Combine(IReadOnlyList<EntryData> left, IReadOnlyList<EntryData> right, ExactPairing exact, Direction? lr, Direction? rl)
    {
        var leftPartner = (int[])exact.LeftPartner.Clone();
        var rightPartner = (int[])exact.RightPartner.Clone();
        var byLr = new HashSet<int>();
        var byRl = new HashSet<int>();
        var conflicting = new HashSet<(int Left, int Right)>();
        if (lr is not null)
            foreach (var (l, r) in lr.Confirmed) Confirm(l, r, byLr);
        if (rl is not null)
            foreach (var (r, l) in rl.Confirmed) Confirm(l, r, byRl);

        var rows = new List<NamePair>(left.Count + right.Count);
        var usedRight = new bool[right.Count];
        for (int i = 0; i < left.Count; i++)
        {
            if (left[i].Kind == EntryKind.Parent) continue;
            int j = leftPartner[i];
            if (j < 0)
            {
                rows.Add(new NamePair(left[i], null, lr?.OfSource(i), rl?.OfTarget(i)));
                continue;
            }
            usedRight[j] = true;
            bool isExact = exact.LeftPartner[i] == j;
            NameVerdict? intoRight = lr is null ? null : isExact || byLr.Contains(i)
                ? Worst(lr.OfSource(i), lr.OfTarget(j))
                : Worst(lr.OfSource(i), lr.OfTarget(j)) ?? OneWay(left[i].Name, right[j].Name);
            NameVerdict? intoLeft = rl is null ? null : isExact || byRl.Contains(i)
                ? Worst(rl.OfSource(j), rl.OfTarget(i))
                : Worst(rl.OfSource(j), rl.OfTarget(i)) ?? OneWay(right[j].Name, left[i].Name);
            rows.Add(new NamePair(left[i], right[j], intoRight, intoLeft));
        }
        for (int j = 0; j < right.Count; j++)
            if (!usedRight[j] && right[j].Kind != EntryKind.Parent)
                rows.Add(new NamePair(null, right[j], lr?.OfTarget(j), rl?.OfSource(j)));
        if (conflicting.Count == 0) return rows;
        // Two directions that confirmed different partners (which their keys should rule out): neither pair is made.
        var unconfirmed = new NameVerdict(NameVerdictKind.Unconfirmed, "Not synchronized: the two folders' lookups paired these names differently");
        return rows.Select(row => conflicting.Any(c => row.Left is { } l && left[c.Left].Name == l.Name || row.Right is { } r && right[c.Right].Name == r.Name)
            ? row with { IntoRight = unconfirmed, IntoLeft = unconfirmed } : row).ToList();

        void Confirm(int l, int r, HashSet<int> by)
        {
            if (leftPartner[l] == r) { by.Add(l); return; }
            if (leftPartner[l] < 0 && rightPartner[r] < 0)
            {
                leftPartner[l] = r;
                rightPartner[r] = l;
                by.Add(l);
                return;
            }
            conflicting.Add((l, r));
        }
    }

    private static NameVerdict? Worst(NameVerdict? a, NameVerdict? b) => a is null ? b : b is null ? a : a.Kind >= b.Kind ? a : b;

    private static NameVerdict OneWay(string source, string target) => new(NameVerdictKind.OneWay,
        $"Not synchronized in this direction: {Quote(source, target)} and {Quote(target, source)} are one file only on the other side, and this target keeps them apart");

    /// <summary>A verdict for what lies below a folder that is not synchronized in this direction.</summary>
    internal static NameVerdict Below(string folder, NameVerdict verdict) => verdict.Kind == NameVerdictKind.Inherited ? verdict
        : new(NameVerdictKind.Inherited, $"Not synchronized: the folder {Quote(folder)} above it is not synchronized in this direction");

    /// <summary>
    /// A name in a reason, between ‹ and ›. A name that another name of the same reason could be mistaken for (the same
    /// wide key, another spelling, such as NFC against NFD) also shows the code points beyond ASCII that tell them apart.
    /// </summary>
    internal static string Quote(string name, params string[] others)
    {
        string quoted = "‹" + name + "›";
        if (Ascii.IsValid(name) || !others.Any(o => o != name && NameKeys.Wide(o) == NameKeys.Wide(name))) return quoted;
        var points = new StringBuilder();
        int shown = 0;
        for (int i = 0; i < name.Length; i += char.IsSurrogatePair(name, i) ? 2 : 1)
        {
            int point = char.IsSurrogatePair(name, i) ? char.ConvertToUtf32(name, i) : name[i];
            if (point < 0x80) continue;
            if (shown++ == 6) { points.Append(" …"); break; }
            points.Append(points.Length == 0 ? "" : " ").Append(CultureInfo.InvariantCulture, $"U+{point:X4}");
        }
        return $"{quoted} [{points}]";
    }

    private static string QuoteAll(IReadOnlyList<string> names, string alongside)
    {
        var shown = names.Take(3).Select(n => Quote(n, [.. names.Where(o => o != n), alongside])).ToList();
        if (names.Count > 3) shown.Add($"{names.Count - 3} more");
        return shown.Count switch
        {
            1 => shown[0],
            2 => shown[0] + " and " + shown[1],
            _ => string.Join(", ", shown.Take(shown.Count - 1)) + " and " + shown[^1],
        };
    }

    /// <summary>Exact names pair first, the first of equal names with the first (an archive can list a name twice).</summary>
    internal sealed class ExactPairing
    {
        public int[] LeftPartner = [];
        public int[] RightPartner = [];

        public static ExactPairing Of(IReadOnlyList<EntryData> left, IReadOnlyList<EntryData> right)
        {
            var pairing = new ExactPairing { LeftPartner = new int[left.Count], RightPartner = new int[right.Count] };
            Array.Fill(pairing.LeftPartner, -1);
            Array.Fill(pairing.RightPartner, -1);
            var byName = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
            for (int j = 0; j < right.Count; j++)
            {
                if (right[j].Kind == EntryKind.Parent) continue;
                if (!byName.TryGetValue(right[j].Name, out var queue)) byName[right[j].Name] = queue = new Queue<int>();
                queue.Enqueue(j);
            }
            for (int i = 0; i < left.Count; i++)
            {
                if (left[i].Kind == EntryKind.Parent || !byName.TryGetValue(left[i].Name, out var queue) || queue.Count == 0) continue;
                int j = queue.Dequeue();
                pairing.LeftPartner[i] = j;
                pairing.RightPartner[j] = i;
            }
            return pairing;
        }
    }
}
