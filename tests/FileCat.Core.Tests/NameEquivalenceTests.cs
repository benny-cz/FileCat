using FileCat.Core.Compare;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

/// <summary>
/// Name equivalence per target folder (review finding C-02 of docs/validation/DISK_USAGE_AND_TUI_UX_REVIEW_2026-12-07.md),
/// against folders in memory (<see cref="NameLab"/>) that stand for each kind of file system: Compare and Sync pair two
/// spellings only where the target's own lookup finds one file, hold back what the target may resolve to another file,
/// and never plan a copy of one spelling with a removal of the other.
/// </summary>
public sealed class NameEquivalenceTests
{
    private static readonly long Later = NameLab.T0 + TimeSpan.FromDays(1).Ticks;
    private static readonly string Nfc = "caf" + (char)0xE9 + ".txt";
    private static readonly string Nfd = "cafe" + (char)0x301 + ".txt";

    private static Dictionary<string, TreeDiffEntry> ByPath(TreeCompareResult result) =>
        result.Entries.ToDictionary(e => e.RelativePath, StringComparer.Ordinal);

    private static Dictionary<string, SyncItem> Plan(TreeCompareResult result, SyncMode mode = SyncMode.Mirror, bool sourceIsLeft = true) =>
        SyncPlanner.Propose(result, sourceIsLeft, mode).ToDictionary(i => i.Entry.RelativePath, StringComparer.Ordinal);

    /// <summary>A lab whose left folder (the source) stores names exactly, as ext4 does, and whose right folder is the target.</summary>
    private static (NameLab Lab, LabFolder Source, LabFolder Target) Lab(FolderFacts target, Func<string, string>? fold = null)
    {
        var lab = new NameLab();
        var source = lab.Folder("L", NameLab.Ext4());
        var folder = lab.Folder("R", target);
        folder.Fold = fold;
        return (lab, source, folder);
    }

    /// <summary>Held back into the right by name equivalence: the plan does nothing with it and says why.</summary>
    private static void HeldBack(TreeCompareResult result, string path, NameVerdictKind kind)
    {
        var entry = ByPath(result)[path];
        Assert.True(entry.IntoRight is { } verdict && verdict.Kind == kind, $"{path}: {entry.IntoRight?.Kind.ToString() ?? "nothing"}, not {kind}");
        if (!entry.IsDifference) return;
        var item = Plan(result)[path];
        Assert.Equal((SyncAction.None, false, entry.IntoRight!.Reason), (item.Action, item.CanInclude, item.Reason));
    }

    /// <summary>Neither a copy of one spelling nor a removal of another: nothing in the plan copies or removes these.</summary>
    private static void NoCopyPlusRemove(TreeCompareResult result, params string[] paths)
    {
        foreach (var mode in new[] { SyncMode.Update, SyncMode.Mirror })
        {
            var plan = Plan(result, mode);
            foreach (var path in paths)
                if (plan.TryGetValue(path, out var item))
                    Assert.False(item.CanInclude && item.Action is SyncAction.Copy or SyncAction.Remove,
                        $"{mode} plans {item.Action} for {path}: {item.Reason}");
        }
    }

    // ---- The keys ------------------------------------------------------------------------------------------------

    [Fact]
    public void The_wide_key_is_the_canonical_caseless_match_with_dotless_i_and_ignorables()
    {
        Assert.Equal("16.0.0", NameKeys.UnicodeVersion);
        Assert.Equal("report.txt", NameKeys.Wide("Report.TXT"));
        Assert.Equal(NameKeys.Wide(Nfc), NameKeys.Wide(Nfd));
        Assert.Equal(NameKeys.Canonical(Nfc), NameKeys.Canonical(Nfd));
        Assert.NotEqual(NameKeys.Canonical("A.txt"), NameKeys.Canonical("a.txt"));
        // D145: NFD before folding. NFC then folding would not give these one key.
        string iotaWithBoth = (char)0x390 + ".txt", capitalThenAcute = "" + (char)0x3AA + (char)0x301 + ".txt";
        Assert.Equal(NameKeys.Wide(iotaWithBoth), NameKeys.Wide(capitalThenAcute));
        Assert.NotEqual(NameKeys.Canonical(iotaWithBoth), NameKeys.Canonical(capitalThenAcute));
        // Full case folding (status F) and the special cases of the spec.
        Assert.Equal(NameKeys.Wide("STRASSE.TXT"), NameKeys.Wide("stra" + (char)0xDF + "e.txt"));
        Assert.Equal(NameKeys.Wide("FILE"), NameKeys.Wide((char)0xFB01 + "le"));
        Assert.Equal(NameKeys.Wide((char)0x130 + ".txt"), NameKeys.Wide("i" + (char)0x307 + ".txt"));
        Assert.NotEqual(NameKeys.Wide((char)0x130 + ".txt"), NameKeys.Wide("i.txt"));
        Assert.Equal(NameKeys.Wide("I.txt"), NameKeys.Wide((char)0x131 + ".txt"));
        Assert.Equal(NameKeys.Wide("ab.txt"), NameKeys.Wide("a" + (char)0x200C + "b.txt"));
        Assert.Equal(NameKeys.Wide(".git"), NameKeys.Wide("." + (char)0xFEFF + "G" + (char)0x200D + "it"));
        Assert.NotEqual(NameKeys.Canonical("ab.txt"), NameKeys.Canonical("a" + (char)0x200C + "b.txt"));
        Assert.Equal("k", NameKeys.Wide("" + (char)0x212A)); // Kelvin sign
        Assert.Equal(NameKeys.Wide("" + (char)0x13A0), NameKeys.Wide("" + (char)0xAB70)); // Cherokee folds to the capital
        Assert.Equal(NameKeys.Wide("" + (char)0x3C3), NameKeys.Wide("" + (char)0x3C2)); // final sigma
        // Hangul syllables decompose by the algorithm; marks are put in canonical order (ogonek 202 before acute 230).
        Assert.Equal("" + (char)0x1100 + (char)0x1161 + (char)0x11A8, NameKeys.Canonical("" + (char)0xAC01));
        Assert.Equal("a" + (char)0x328 + (char)0x301, NameKeys.Canonical("a" + (char)0x301 + (char)0x328));
        // Half a surrogate pair is kept as it is, not thrown at.
        Assert.Equal("x" + (char)0xD800, NameKeys.Wide("X" + (char)0xD800));
    }

    [Fact]
    public void The_canonical_key_agrees_with_the_platform_where_the_platform_knows_the_character()
    {
        // FileCat's decompositions are pinned to Unicode 16.0.0; the platform's ICU may be older. Where the platform
        // decomposes a code point at all, both must agree; FileCat may only add decompositions of characters the
        // platform does not know yet.
        var added = new List<int>();
        int refused = 0;
        for (int point = 0; point <= 0x10FFFF; point++)
        {
            if (point is >= 0xD800 and <= 0xDFFF) continue;
            string text = char.ConvertFromUtf32(point), ours = NameKeys.Canonical(text), platform;
            // .NET refuses to normalize some code points a name can hold (U+FFFE, U+FFFF): FileCat's own keys take them.
            try { platform = text.Normalize(System.Text.NormalizationForm.FormD); }
            catch (ArgumentException) { refused++; Assert.Equal(text, ours); continue; }
            if (platform == ours) continue;
            Assert.True(platform == text, $"U+{point:X4}: the platform decomposes it otherwise");
            added.Add(point);
        }
        Assert.True(added.Count < 64, $"{added.Count} decompositions the platform lacks: {string.Join(" ", added.Take(20).Select(p => $"U+{p:X4}"))}");
    }

    // ---- The Done-when cases -------------------------------------------------------------------------------------

    [Theory]
    [InlineData("ntfs")]
    [InlineData("macos")]
    public void Case_variants_pair_as_one_item_through_the_target_lookup(string target)
    {
        var (lab, source, folder) = Lab(target == "ntfs" ? NameLab.Ntfs() : NameLab.Apfs(),
            target == "ntfs" ? NameLab.NtfsFold : NameLab.CaselessFold);
        source.File("Report.TXT", size: 2, modified: Later);
        folder.File("report.txt");
        var result = lab.Compare();
        var entry = Assert.Single(result.Entries);
        Assert.Equal(("Report.TXT", "report.txt", TreeDiffKind.LeftNewer), (entry.RelativePath, entry.RightName, entry.Kind));
        Assert.Null(entry.IntoRight);
        Assert.Contains(lab.Asked, a => a == ("R", "Report.TXT"));
        Assert.Equal(SyncAction.ReplaceOlder, Plan(result, SyncMode.Update)["Report.TXT"].Action);
        // Into the exact source folder the two names are two files: that direction plans each on its own.
        Assert.Equal(NameVerdictKind.OneWay, entry.IntoLeft?.Kind);
        var back = Plan(result, SyncMode.Update, sourceIsLeft: false);
        Assert.Equal((SyncAction.Copy, true), (back["report.txt"].Action, back["report.txt"].Include));
        Assert.Equal((TreeDiffKind.LeftOnly, SyncAction.None, "Only in the target: Update keeps it"),
            (back["Report.TXT"].Entry.Kind, back["Report.TXT"].Action, back["Report.TXT"].Reason));
    }

    [Theory]
    [InlineData("ntfs")]
    [InlineData("macos")]
    public void The_same_name_on_both_sides_is_one_ordinary_item_with_no_lookups(string target)
    {
        var (lab, source, folder) = Lab(target == "ntfs" ? NameLab.Ntfs() : NameLab.Apfs(),
            target == "ntfs" ? NameLab.NtfsFold : NameLab.CaselessFold);
        source.File("report.txt");
        folder.File("report.txt");
        var entry = Assert.Single(lab.Compare().Entries);
        Assert.Equal((TreeDiffKind.Same, null, null), (entry.Kind, entry.IntoRight, entry.IntoLeft));
        Assert.Empty(lab.Asked);
    }

    [Theory]
    [InlineData("macos")]
    [InlineData("apfs-case-sensitive")]
    [InlineData("hfsx")]
    public void NFC_against_NFD_is_one_item_where_the_target_finds_one_file(string target)
    {
        var facts = target switch { "macos" => NameLab.Apfs(), "apfs-case-sensitive" => NameLab.Apfs(caseSensitive: true), _ => NameLab.Hfs(caseSensitive: true) };
        var (lab, source, folder) = Lab(facts, target == "macos" ? NameLab.CaselessFold : NameLab.CanonicalFold);
        source.File(Nfc, size: 2, modified: Later);
        folder.File(Nfd);
        var result = lab.Compare();
        var entry = Assert.Single(result.Entries);
        Assert.Equal((Nfc, Nfd, TreeDiffKind.LeftNewer), (entry.RelativePath, entry.RightName, entry.Kind));
        Assert.Null(entry.IntoRight);
        NoCopyPlusRemove(result, Nfc, Nfd);
    }

    [Fact]
    public void NFC_against_NFD_where_the_target_does_not_find_one_file_is_held_back_both_ways()
    {
        // NTFS keeps both spellings: the wide key groups them, the lookup does not confirm, so neither is synchronized.
        var (lab, source, folder) = Lab(NameLab.Ntfs(), NameLab.NtfsFold);
        source.File(Nfc);
        folder.File(Nfd);
        var result = lab.Compare();
        Assert.Equal(2, result.Entries.Count);
        HeldBack(result, Nfc, NameVerdictKind.Unconfirmed);
        HeldBack(result, Nfd, NameVerdictKind.Unconfirmed);
        NoCopyPlusRemove(result, Nfc, Nfd);
        // The two spellings show apart (M-66): each with the code points that tell them apart.
        string reason = ByPath(result)[Nfc].IntoRight!.Reason;
        Assert.Contains("[U+00E9]", reason);
        Assert.Contains("[U+0301]", reason);
    }

    [Theory]
    [InlineData("apfs-case-sensitive")]
    [InlineData("hfsx")]
    public void Case_variants_stay_two_items_on_a_case_sensitive_volume(string target)
    {
        var (lab, source, folder) = Lab(target == "hfsx" ? NameLab.Hfs(caseSensitive: true) : NameLab.Apfs(caseSensitive: true), NameLab.CanonicalFold);
        source.File("A.txt");
        folder.File("a.txt");
        var result = lab.Compare();
        Assert.Equal(2, result.Entries.Count);
        Assert.All(result.Entries, e => Assert.Null(e.IntoRight));
        Assert.Equal((SyncAction.Copy, true), (Plan(result)["A.txt"].Action, Plan(result)["A.txt"].Include));
        Assert.Contains(lab.Asked, a => a == ("R", "A.txt"));
    }

    [Theory]
    [InlineData("vfat")]
    [InlineData("exfat")]
    public void Case_variants_pair_on_FAT_and_exFAT(string target)
    {
        var (lab, source, folder) = Lab(target == "vfat" ? NameLab.Vfat() : NameLab.ExFat(), NameLab.FatFold);
        source.File("README.MD");
        folder.File("readme.md");
        var entry = Assert.Single(lab.Compare().Entries);
        Assert.Equal(("README.MD", "readme.md", TreeDiffKind.Same), (entry.RelativePath, entry.RightName, entry.Kind));
    }

    [Theory]
    [InlineData("ext4")]
    [InlineData("tmpfs")]
    [InlineData("btrfs")]
    [InlineData("xfs")]
    public void Folders_that_store_names_exactly_pair_exactly_with_no_lookups(string target)
    {
        var facts = target switch { "ext4" => NameLab.Ext4(), "tmpfs" => NameLab.Tmpfs(), "btrfs" => NameLab.Btrfs(), _ => NameLab.Xfs(asciiCi: false) };
        var (lab, source, folder) = Lab(facts);
        source.File("A.txt").File("a.txt").File(Nfc);
        folder.File("a.txt").File(Nfd);
        var result = lab.Compare();
        Assert.Equal(4, result.Entries.Count);
        Assert.All(result.Entries, e => Assert.Null(e.IntoRight));
        Assert.Equal(0, lab.LookupsIn("R"));
        Assert.True(Plan(result)["A.txt"].Include && Plan(result)[Nfc].Include);
    }

    [Fact]
    public void A_case_sensitive_NTFS_folder_keeps_case_variants_apart_with_lookups()
    {
        var (lab, source, folder) = Lab(NameLab.Ntfs(caseSensitiveFlag: true));
        source.File("A.txt");
        folder.File("a.txt");
        var result = lab.Compare();
        Assert.Equal(2, result.Entries.Count);
        Assert.All(result.Entries, e => Assert.Null(e.IntoRight));
        Assert.Contains(lab.Asked, a => a == ("R", "A.txt"));
        Assert.True(Plan(result)["A.txt"].Include);
    }

    [Fact]
    public void Case_variants_that_ntfs3g_wrote_into_an_NTFS_folder_may_all_collide()
    {
        // Win32 lookups resolve both listed spellings to one of them: nothing is replaced or removed.
        var (lab, source, folder) = Lab(NameLab.Ntfs(), NameLab.NtfsFold);
        folder.ExactFirst = false;
        source.File("a.txt", size: 2, modified: Later).File("b.TXT", size: 2, modified: Later);
        folder.File("a.txt").File("A.txt").File("B.txt").File("b.txt");
        var result = lab.Compare();
        foreach (var path in new[] { "a.txt", "A.txt", "b.TXT", "B.txt", "b.txt" }) HeldBack(result, path, NameVerdictKind.Collides);
        NoCopyPlusRemove(result, "a.txt", "A.txt", "b.TXT", "B.txt", "b.txt");
        Assert.DoesNotContain(Plan(result).Values, i => i.CanInclude && i.Action is SyncAction.Replace or SyncAction.ReplaceOlder);
    }

    [Theory]
    [InlineData("ext4")]
    [InlineData("tmpfs")]
    public void Case_variants_pair_in_a_casefold_folder(string target)
    {
        var (lab, source, folder) = Lab(target == "ext4" ? NameLab.Ext4(caseFold: true) : NameLab.Tmpfs(caseFold: true), NameLab.CaselessFold);
        source.File("Makefile");
        folder.File("MAKEFILE");
        var entry = Assert.Single(lab.Compare().Entries);
        Assert.Equal(("Makefile", "MAKEFILE"), (entry.RelativePath, entry.RightName));
    }

    [Fact]
    public void NTFS_on_Linux_keeps_case_variants_apart_but_holds_back_a_short_name_resolving_to_another_file()
    {
        var (lab, source, folder) = Lab(NameLab.LinuxNtfs());
        folder.File("a.txt").File("Report for 2026.txt", size: 10).File("Makefile");
        folder.Aliases["REPORT~1.TXT"] = "Report for 2026.txt";
        source.File("A.txt").File("REPORT~1.TXT", size: 3);
        var rules = new List<FolderNameRule>();
        var names = new NameEquivalence(_ => lab) { RuleDecided = (_, rule) => rules.Add(rule) };
        var result = lab.Compare(names: names);
        Assert.Equal(NameKey.Canonical, rules.Single(r => r.Facts?.TypeName == "ntfs3").Key);
        Assert.All(new[] { "A.txt", "a.txt" }, p => Assert.Null(ByPath(result)[p].IntoRight));
        Assert.True(Plan(result)["A.txt"].Include);
        HeldBack(result, "REPORT~1.TXT", NameVerdictKind.HeldBack);
        HeldBack(result, "Report for 2026.txt", NameVerdictKind.HeldBack);
        Assert.Contains("Report for 2026.txt", ByPath(result)["REPORT~1.TXT"].IntoRight!.Reason);
        Assert.Null(ByPath(result)["Makefile"].IntoRight);
    }

    [Fact]
    public void Faked_xfs_with_ascii_ci_takes_the_wide_key()
    {
        var (lab, source, folder) = Lab(NameLab.Xfs(asciiCi: true), name => name.ToUpperInvariant());
        source.File("A.txt");
        folder.File("a.txt");
        var entry = Assert.Single(lab.Compare().Entries);
        Assert.Equal("a.txt", entry.RightName);
    }

    [Theory]
    [InlineData("9p")]
    [InlineData("fuse")]
    public void Faked_9p_and_FUSE_whose_probe_cannot_answer_take_the_wide_key_with_no_copy_plus_remove(string target)
    {
        var (lab, source, folder) = Lab(target == "9p" ? NameLab.NineP() : NameLab.Fuse("fuse.exfat"));
        // Every lookup fails, the probe's included.
        folder.Answer = _ => NameLookup.Failure(LocalizedText.Rendered("Input/output error"));
        source.File("A.txt").File("New.txt");
        folder.File("a.txt");
        var rules = new List<FolderNameRule>();
        var result = lab.Compare(names: new NameEquivalence(_ => lab) { RuleDecided = (_, rule) => rules.Add(rule) });
        Assert.Equal(NameKey.Wide, Assert.Single(rules, r => r.Facts?.TypeName != "ext4").Key);
        HeldBack(result, "A.txt", NameVerdictKind.Unconfirmed);
        HeldBack(result, "a.txt", NameVerdictKind.Unconfirmed);
        // A name the target cannot be asked about is held back too: anything but "not found" counts as found.
        HeldBack(result, "New.txt", NameVerdictKind.HeldBack);
        NoCopyPlusRemove(result, "A.txt", "a.txt", "New.txt");
    }

    [Fact]
    public void Faked_NFS_whose_probe_finds_no_unlisted_variant_syncs_case_variants_as_two_items_with_lookups()
    {
        var (lab, source, folder) = Lab(NameLab.Nfs());
        folder.File("Makefile").File("xt_dscp.c");
        source.File("Makefile").File("xt_dscp.c").File("xt_DSCP.c");
        var rules = new List<FolderNameRule>();
        var result = lab.Compare(names: new NameEquivalence(_ => lab) { RuleDecided = (_, rule) => rules.Add(rule) });
        Assert.Equal(NameKey.Canonical, rules.Single(r => r.Facts?.TypeName == "nfs").Key);
        // The probe asked an unlisted case variant of a listed name; the name only in the source was looked up.
        Assert.Contains(lab.Asked, a => a.Folder == "R" && a.Name != "Makefile" && string.Equals(a.Name, "Makefile", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(lab.Asked, a => a == ("R", "xt_DSCP.c"));
        Assert.All(result.Entries, e => Assert.Null(e.IntoRight));
        Assert.Equal((SyncAction.Copy, true), (Plan(result)["xt_DSCP.c"].Action, Plan(result)["xt_DSCP.c"].Include));
    }

    /// <summary>The lab's facts, noting for each lookup whether it ran on a device worker.</summary>
    private sealed class OnWorker(NameLab lab, System.Collections.Concurrent.ConcurrentBag<bool> workers) : IFolderNameFacts
    {
        public FolderFacts Describe(Location folder, CancellationToken ct) => lab.Describe(folder, ct);
        public LocalizedText? RefuseName(string name) => lab.RefuseName(name);
        public INameLookupSession OpenLookups(Location folder, CancellationToken ct) => new Session(lab.OpenLookups(folder, ct), workers);

        private sealed class Session(INameLookupSession inner, System.Collections.Concurrent.ConcurrentBag<bool> workers) : INameLookupSession
        {
            public NameLookup Lookup(string name, CancellationToken ct)
            {
                workers.Add(FileCat.Core.Threading.DeviceIoScheduler.IsDeviceWorker);
                return inner.Lookup(name, ct);
            }

            public void Dispose() => inner.Dispose();
        }
    }

    [Fact]
    public async Task A_long_name_check_of_answering_lookups_never_reports_its_device_as_not_responding()
    {
        // 150 lookups of 20 ms each, one at a time: 3 s in one device call, three times the hang threshold. Each answered
        // lookup is progress, so the device that answers every one is never reported as not responding (C2 review).
        await AnsweringLookupsAreNeverReported(NameLab.LinuxNtfs(), 150, TimeSpan.FromMilliseconds(20), atLeast: TimeSpan.FromSeconds(2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Side_by_side_lookups_report_their_device_only_when_one_of_them_waits_past_the_threshold(bool hung)
    {
        // A share's lookups run 16 at a time. Many answering ones (30 ms each, 2 s in all) never report the device. Where every
        // fourth one takes 1.5 s, past the 1 s threshold, while the others answer every 0.1 s, it is reported: any answer
        // restarted the clock, so a lookup stuck past the threshold beside answering ones was never reported (review round 3).
        if (!hung)
        {
            await AnsweringLookupsAreNeverReported(NameLab.Smb(), 1200, TimeSpan.FromMilliseconds(30), atLeast: TimeSpan.FromSeconds(1.5));
            return;
        }
        var (lab, source, folder) = Lab(NameLab.Smb());
        folder.File("x.txt");
        const int names = 64;
        for (int i = 0; i < names; i++) source.File($"f{i}.txt");
        folder.Answer = name =>
        {
            if (name.StartsWith('f') && int.TryParse(name[1..name.IndexOf('.')], out int index))
                Thread.Sleep(index % 4 == 0 ? 1500 : 100);
            return null;
        };
        using var scheduler = new FileCat.Core.Threading.DeviceIoScheduler(hangThreshold: TimeSpan.FromSeconds(1));
        var health = new System.Collections.Concurrent.ConcurrentQueue<FileCat.Core.Threading.DeviceHealth>();
        scheduler.HealthChanged += (_, state) => health.Enqueue(state);
        EntryData[] left = [.. source.Items.Select(i => i.Entry)], right = [.. folder.Items.Select(i => i.Entry)];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var compared = await DirectoryCompare.CompareAsync(left, right, CompareCriteria.Size, TimeSpan.Zero, null,
            TestContext.Current.CancellationToken, new ComparedFolders(lab.At("L"), lab.At("R"), new NameEquivalence(_ => lab)),
            new ComparisonIo(scheduler, lab.Providers()));
        Assert.True(clock.Elapsed > TimeSpan.FromSeconds(1.5), $"The lookups took {clock.Elapsed}: too fast to test the threshold.");
        Assert.Equal(names, compared.LeftOnly);
        Assert.Contains(FileCat.Core.Threading.DeviceHealth.NotResponding, health);
    }

    [Fact]
    public async Task A_side_by_side_lookup_that_throws_stops_the_others_and_leaves_no_start_time_behind()
    {
        // Review rounds 4 and 5: a lookup that threw kept its start as the oldest still waiting, so the device was reported as
        // not responding while the others answered, and the others went on through every name. Here f7 throws after 2.2 s,
        // and the first lookup to start after 1.9 s takes 1.7 s, under the 3 s threshold. Their combined elapsed time
        // crosses that threshold, but neither live lookup does: the device is not reported, the compare fails with the
        // lookup's error, and the lookups stop at the throw. The margin tolerates VM scheduling delays. The stop is counted on
        // the lookups' own token, not on the throw's clock: once the throw has cancelled their batch, each other worker may
        // begin only the lookup it had already taken. A count from the throw itself also took in the lookups begun while the
        // exception unwound: 16 on a loaded Windows ARM64 VM. A report a stalled host explains runs it again (Stall).
        var threshold = TimeSpan.FromSeconds(3);
        for (int attempt = 1; ; attempt++)
        {
            var (lab, source, folder) = Lab(NameLab.Smb());
            folder.File("x.txt");
            for (int i = 0; i < 1200; i++) source.File($"f{i}.txt");
            var since = System.Diagnostics.Stopwatch.StartNew();
            int slowTaken = 0, asked = 0, startedAfterStop = 0;
            CancellationToken thrower = default;
            folder.CancellableAnswer = (name, ct) =>
            {
                Interlocked.Increment(ref asked);
                if (ct.IsCancellationRequested) Interlocked.Increment(ref startedAfterStop);
                if (name == "f7.txt")
                {
                    thrower = ct;
                    Thread.Sleep(2200);
                    throw new InvalidProgramException("The lookup broke.");
                }
                Thread.Sleep(since.Elapsed > TimeSpan.FromSeconds(1.9) && Interlocked.Exchange(ref slowTaken, 1) == 0 ? 1700 : 30);
                return null;
            };
            using var scheduler = new FileCat.Core.Threading.DeviceIoScheduler(hangThreshold: threshold);
            var health = new System.Collections.Concurrent.ConcurrentQueue<FileCat.Core.Threading.DeviceHealth>();
            scheduler.HealthChanged += (_, state) => health.Enqueue(state);
            EntryData[] left = [.. source.Items.Select(i => i.Entry)], right = [.. folder.Items.Select(i => i.Entry)];
            Exception error;
            (bool Explains, string Facts) stall;
            using (var host = new HostStallWatch())
            {
                error = await Assert.ThrowsAnyAsync<Exception>(() => DirectoryCompare.CompareAsync(left, right, CompareCriteria.Size, TimeSpan.Zero, null,
                    TestContext.Current.CancellationToken, new ComparedFolders(lab.At("L"), lab.At("R"), new NameEquivalence(_ => lab)),
                    new ComparisonIo(scheduler, lab.Providers())));
                stall = Stall(lab, host, threshold);
            }
            Assert.Contains("The lookup broke.", error.ToString(), StringComparison.Ordinal);
            Assert.True(Volatile.Read(ref slowTaken) == 1, "No lookup started after 1.9 s: too fast to test the threshold.");
            Assert.True(thrower.IsCancellationRequested, "The throw did not stop the lookups beside it.");
            Assert.True(Volatile.Read(ref startedAfterStop) < NameEquivalence.NetworkParallelism, $"{startedAfterStop} lookups started after the stop.");
            Assert.True(Volatile.Read(ref asked) < 1200, $"All {asked} names were asked: the lookups did not stop at the throw.");
            if (!health.Contains(FileCat.Core.Threading.DeviceHealth.NotResponding)) return;
            Assert.True(stall.Explains, $"The device was reported as not responding although no lookup waited past the threshold ({stall.Facts}).");
            Assert.True(attempt < 3, $"The host stalled in each of three runs, the last with {stall.Facts}.");
        }
    }

    /// <summary>
    /// Compares <paramref name="names"/> names found only on the left with a folder whose lookups each answer in
    /// <paramref name="latency"/>, under a 1 s hang threshold, and asserts that the device is not reported as not
    /// responding. Answering lookups are reported only when the host stalls (<see cref="Stall"/>); a run where it did is
    /// repeated, up to three times, so that a run without a stall shows the answering device unreported.
    /// </summary>
    private static async Task AnsweringLookupsAreNeverReported(FolderFacts facts, int names, TimeSpan latency, TimeSpan atLeast)
    {
        var threshold = TimeSpan.FromSeconds(1);
        for (int attempt = 1; ; attempt++)
        {
            var (lab, source, folder) = Lab(facts);
            folder.File("x.txt");
            for (int i = 0; i < names; i++) source.File($"f{i}.txt");
            folder.Latency = latency;
            using var scheduler = new FileCat.Core.Threading.DeviceIoScheduler(hangThreshold: threshold);
            var health = new System.Collections.Concurrent.ConcurrentQueue<FileCat.Core.Threading.DeviceHealth>();
            scheduler.HealthChanged += (_, state) => health.Enqueue(state);
            EntryData[] left = [.. source.Items.Select(i => i.Entry)], right = [.. folder.Items.Select(i => i.Entry)];
            int leftOnly;
            TimeSpan elapsed;
            (bool Explains, string Facts) stall;
            using (var host = new HostStallWatch())
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var compared = await DirectoryCompare.CompareAsync(left, right, CompareCriteria.Size, TimeSpan.Zero, null,
                    TestContext.Current.CancellationToken, new ComparedFolders(lab.At("L"), lab.At("R"), new NameEquivalence(_ => lab)),
                    new ComparisonIo(scheduler, lab.Providers()));
                (leftOnly, elapsed, stall) = (compared.LeftOnly, clock.Elapsed, Stall(lab, host, threshold));
            }
            Assert.True(elapsed > atLeast, $"The lookups took {elapsed}: too fast to test the threshold.");
            Assert.Equal(names, leftOnly);
            if (!health.Contains(FileCat.Core.Threading.DeviceHealth.NotResponding)) return;
            Assert.True(stall.Explains, $"The device was reported as not responding although every lookup answered in time ({stall.Facts}).");
            Assert.True(attempt < 3, $"The host stalled in each of three runs, the last with {stall.Facts}: no run shows the answering device unreported.");
        }
    }

    /// <summary>
    /// Whether a stalled host explains a report of the device as not responding, with the facts: by the lab's own clock a
    /// lookup waited to within 250 ms of the threshold, or the stall watch saw the host pause for half of it. Then the
    /// report was due: the device call did wait that long. A loaded Linux ARM64 runner VM once took 15 s over 1,200
    /// lookups of 30 ms that take about 2.5 s, and its device was reported (pipeline 3221340269). A report beside
    /// lookups that the lab saw answer in time stays a fault.
    /// </summary>
    private static (bool Explains, string Facts) Stall(NameLab lab, HostStallWatch host, TimeSpan threshold) =>
        (lab.SlowestLookup > threshold - TimeSpan.FromMilliseconds(250) || host.Longest > threshold / 2,
            $"slowest lookup {lab.SlowestLookup.TotalMilliseconds:0} ms, longest host pause {host.Longest.TotalMilliseconds:0} ms");

    [Fact]
    public void A_lookup_that_fails_with_a_native_error_holds_its_name_back_and_the_compare_completes()
    {
        // Review round 5: a Win32Exception from a lookup failed the whole compare. It is a failed lookup now, and its name is
        // held back because the target may already resolve it.
        var (lab, source, folder) = Lab(NameLab.Smb());
        folder.File("x.txt");
        source.File("f7.txt").File("f8.txt");
        folder.Answer = name => name == "f7.txt" ? throw new System.ComponentModel.Win32Exception(59, "An unexpected network error occurred.") : null;
        var result = lab.Compare();
        HeldBack(result, "f7.txt", NameVerdictKind.HeldBack);
        Assert.Contains("could not be asked", ByPath(result)["f7.txt"].IntoRight!.Reason, StringComparison.Ordinal);
        Assert.Null(ByPath(result)["f8.txt"].IntoRight);
    }

    [Fact]
    public async Task The_panel_compare_checks_names_on_each_folders_device_worker_and_says_how_far_it_has_come()
    {
        // The panel compare's lookups ran on a thread of their own, past the device workers, and said nothing for minutes
        // on a share with many one-sided names (C2 review).
        var (lab, source, folder) = Lab(NameLab.Ntfs(), NameLab.NtfsFold);
        folder.File("report.txt").File("old.txt");
        source.File("Report.TXT", size: 2, modified: Later).File("new.txt");
        var workers = new System.Collections.Concurrent.ConcurrentBag<bool>();
        var progress = new System.Collections.Concurrent.ConcurrentBag<NameCheckProgress>();
        using var scheduler = new FileCat.Core.Threading.DeviceIoScheduler(hangThreshold: TimeSpan.FromMinutes(1));
        EntryData[] left = [.. source.Items.Select(i => i.Entry)], right = [.. folder.Items.Select(i => i.Entry)];
        var compared = await DirectoryCompare.CompareAsync(left, right, CompareCriteria.Size, TimeSpan.Zero, null,
            TestContext.Current.CancellationToken, new ComparedFolders(lab.At("L"), lab.At("R"),
                new NameEquivalence(_ => new OnWorker(lab, workers), progress.Add)), new ComparisonIo(scheduler, lab.Providers()));
        Assert.NotEmpty(workers);
        Assert.All(workers, Assert.True);
        Assert.Contains(progress, p => p.Total > 0 && p.Done == p.Total);
        // The same pairs as on the calling thread.
        var direct = DirectoryCompare.Compare(left, right, CompareCriteria.Size, TimeSpan.Zero, null, TestContext.Current.CancellationToken,
            new ComparedFolders(lab.At("L"), lab.At("R"), new NameEquivalence(_ => lab)));
        Assert.Equal((direct.Same, direct.Different, direct.LeftOnly, direct.RightOnly, direct.NameIssues),
            (compared.Same, compared.Different, compared.LeftOnly, compared.RightOnly, compared.NameIssues));
        Assert.Equal(direct.LeftMarks.Order(StringComparer.Ordinal), compared.LeftMarks.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_probe_whose_listed_name_is_gone_learns_nothing_and_its_answer_is_not_kept_for_the_device()
    {
        // The listing is stale: a.txt was deleted since, so "not found" for A.TXT says nothing about case (C2 review).
        var lab = new NameLab();
        var rules = new List<(string Folder, NameKey Key)>();
        var keyed = new NameEquivalence(_ => lab) { RuleDecided = (folder, rule) => rules.Add((folder.Path, rule.Key)) };
        lab.Folder("L0", NameLab.Ext4()).File("A.txt", size: 2, modified: Later);
        lab.Folder("R0", NameLab.LinuxNtfs()).File("a.txt").Answer = name => name == "a.txt" ? NameLookup.NotFound : null;
        _ = lab.Compare("L0", "R0", keyed);
        Assert.Contains(("R0", NameKey.Wide), rules);
        Assert.DoesNotContain(lab.Asked, a => a == ("R0", "A.TXT"));
        // On the same device, a folder whose listed name answers is probed afresh, and its answer is kept.
        lab.Folder("L1", NameLab.Ext4()).File("A.txt", size: 2, modified: Later);
        lab.Folder("R1", NameLab.LinuxNtfs()).File("a.txt");
        _ = lab.Compare("L1", "R1", keyed);
        Assert.Contains(("R1", NameKey.Canonical), rules);
        Assert.Contains(lab.Asked, a => a == ("R1", "A.TXT"));
    }

    [Fact]
    public void A_folder_listing_every_case_variant_of_its_names_takes_the_wide_key_and_both_may_collide()
    {
        var (lab, source, folder) = Lab(NameLab.Nfs());
        folder.File("x").File("X");
        source.File("x", size: 2, modified: Later).File("X", size: 2, modified: Later);
        var result = lab.Compare();
        HeldBack(result, "x", NameVerdictKind.Collides);
        HeldBack(result, "X", NameVerdictKind.Collides);
        // No name was left to probe with.
        Assert.Empty(lab.Asked);
    }

    [Fact]
    public void A_FUSE_folder_resolving_two_listed_names_to_one_file_makes_both_collide()
    {
        var (lab, source, folder) = Lab(NameLab.Fuse(), name => name.ToUpperInvariant());
        folder.ExactFirst = false;
        folder.IdPerName = true;
        folder.File("a.txt").File("A.txt");
        source.File("a.txt", size: 2, modified: Later);
        var rules = new List<FolderNameRule>();
        var result = lab.Compare(names: new NameEquivalence(_ => lab) { RuleDecided = (_, rule) => rules.Add(rule) });
        Assert.Equal(NameKey.Wide, rules.Single(r => r.Facts?.TypeName == "fuse.sshfs").Key);
        Assert.Contains(lab.Asked, a => a.Folder == "R" && a.Name is not "a.txt" and not "A.txt");
        HeldBack(result, "a.txt", NameVerdictKind.Collides);
        HeldBack(result, "A.txt", NameVerdictKind.Collides);
        NoCopyPlusRemove(result, "a.txt", "A.txt");
        Assert.DoesNotContain(Plan(result).Values, i => i.CanInclude);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_FUSE_folder_confirms_a_pair_by_type_size_and_time_since_its_file_IDs_do_not_count(bool same)
    {
        var (lab, source, folder) = Lab(NameLab.Fuse(), name => name.ToUpperInvariant());
        folder.IdPerName = true;
        folder.File("a.txt", size: 5);
        // The lookup of "A.txt" answers with another file's metadata where the pair must not be made.
        if (!same) folder.Answer = name => name == "A.txt" ? new NameLookup(NameLookupOutcome.Found) { Size = 7, ModifiedTicks = NameLab.T0 } : null;
        source.File("A.txt", size: 5);
        var result = lab.Compare();
        if (same)
        {
            var entry = Assert.Single(result.Entries);
            Assert.Equal(("A.txt", "a.txt", TreeDiffKind.Same), (entry.RelativePath, entry.RightName, entry.Kind));
        }
        else
        {
            HeldBack(result, "A.txt", NameVerdictKind.Unconfirmed);
            HeldBack(result, "a.txt", NameVerdictKind.Unconfirmed);
        }
        NoCopyPlusRemove(result, "A.txt", "a.txt");
    }

    [Fact]
    public void A_lookup_denied_by_the_target_holds_the_source_name_back()
    {
        var (lab, source, folder) = Lab(NameLab.Ntfs(), NameLab.NtfsFold);
        folder.Answer = name => name == "secret.txt" ? NameLookup.Failure(LocalizedText.Rendered("Access is denied.")) : null;
        source.File("secret.txt").File("open.txt");
        var result = lab.Compare();
        HeldBack(result, "secret.txt", NameVerdictKind.HeldBack);
        Assert.Contains("Access is denied.", ByPath(result)["secret.txt"].IntoRight!.Reason);
        Assert.True(Plan(result)["open.txt"].Include);
    }

    public static TheoryData<string, string, string> FoldedPairs => new()
    {
        { "stra" + (char)0xDF + "e.txt", "STRASSE.TXT", "ntfs" },
        { (char)0xFB01 + "le.txt", "FILE.TXT", "ntfs" },
        { (char)0x130 + ".txt", "i" + (char)0x307 + ".txt", "ntfs" },
        { "stra" + (char)0xDF + "e.txt", "STRASSE.TXT", "casefold" },
        { (char)0xFB01 + "le.txt", "FILE.TXT", "casefold" },
        { (char)0x130 + ".txt", "i" + (char)0x307 + ".txt", "casefold" },
        { "stra" + (char)0xDF + "e.txt", "STRASSE.TXT", "unprobed" },
        { (char)0xFB01 + "le.txt", "FILE.TXT", "unprobed" },
        { (char)0x130 + ".txt", "i" + (char)0x307 + ".txt", "unprobed" },
    };

    [Theory]
    [MemberData(nameof(FoldedPairs))]
    public void Folded_spellings_pair_only_where_the_target_finds_one_file(string sourceName, string targetName, string target)
    {
        var (lab, source, folder) = target switch
        {
            "ntfs" => Lab(NameLab.Ntfs(), NameLab.NtfsFold),
            "casefold" => Lab(NameLab.Ext4(caseFold: true), NameLab.CaselessFold),
            // Outside the known classes, and its probe cannot answer: the wide key, and lookups by exact name.
            _ => Lab(NameLab.Zfs()),
        };
        if (target == "unprobed") folder.Answer = name => name == sourceName || name == targetName ? null : NameLookup.Failure(LocalizedText.Rendered("Input/output error"));
        source.File(sourceName);
        folder.File(targetName);
        var result = lab.Compare();
        if (target == "casefold")
        {
            var entry = Assert.Single(result.Entries);
            Assert.Equal((sourceName, targetName), (entry.RelativePath, entry.RightName));
        }
        else
        {
            HeldBack(result, sourceName, NameVerdictKind.Unconfirmed);
            HeldBack(result, targetName, NameVerdictKind.Unconfirmed);
        }
        NoCopyPlusRemove(result, sourceName, targetName);
    }

    [Fact]
    public void Dotless_i_and_capital_I_from_one_source_may_collide_in_NTFS_and_are_never_copied_both()
    {
        var (lab, source, folder) = Lab(NameLab.Ntfs(), NameLab.NtfsFold);
        string dotless = (char)0x131 + ".txt";
        source.File(dotless).File("I.txt");
        folder.File("other.txt");
        var result = lab.Compare();
        HeldBack(result, dotless, NameVerdictKind.Collides);
        HeldBack(result, "I.txt", NameVerdictKind.Collides);
        NoCopyPlusRemove(result, dotless, "I.txt");
    }

    [Fact]
    public void A_name_with_a_zero_width_non_joiner_and_its_plain_twin_may_collide_in_HFS_plus()
    {
        // HFS+ ignores U+200C when it compares names (one route of CVE-2014-9390).
        var (lab, source, folder) = Lab(NameLab.Hfs(), NameLab.CaselessFold);
        string joined = "a" + (char)0x200C + "b.txt";
        source.File("ab.txt").File(joined);
        folder.File("other.txt");
        var result = lab.Compare();
        HeldBack(result, "ab.txt", NameVerdictKind.Collides);
        HeldBack(result, joined, NameVerdictKind.Collides);
        NoCopyPlusRemove(result, "ab.txt", joined);
    }

    [Theory]
    [InlineData("macos")]
    [InlineData("casefold")]
    public void Iota_with_dialytika_and_tonos_and_its_decomposed_capital_are_one_group(string target)
    {
        string precomposed = (char)0x390 + ".txt", decomposed = "" + (char)0x3AA + (char)0x301 + ".txt";
        var (lab, source, folder) = Lab(target == "macos" ? NameLab.Apfs() : NameLab.Ext4(caseFold: true), NameLab.CaselessFold);
        source.File(precomposed);
        folder.File(decomposed);
        var entry = Assert.Single(lab.Compare().Entries);
        Assert.Equal((precomposed, decomposed), (entry.RelativePath, entry.RightName));
        // Where the target does not find one file, the group is held back instead.
        (lab, source, folder) = Lab(target == "macos" ? NameLab.Apfs() : NameLab.Ext4(caseFold: true));
        source.File(precomposed);
        folder.File(decomposed);
        var result = lab.Compare();
        HeldBack(result, precomposed, NameVerdictKind.Unconfirmed);
        HeldBack(result, decomposed, NameVerdictKind.Unconfirmed);
    }

    [Fact]
    public void A_short_name_over_sshfs_holds_back_the_source_name_and_the_matching_listed_file()
    {
        // sshfs numbers each name on its own: the listed entry is found by type, size and modification time.
        var (lab, source, folder) = Lab(NameLab.Fuse());
        folder.IdPerName = true;
        folder.File("Report for 2026.txt", size: 10).File("Other report.txt", size: 11);
        folder.Aliases["REPORT~1.TXT"] = "Report for 2026.txt";
        source.File("REPORT~1.TXT", size: 4);
        var result = lab.Compare();
        HeldBack(result, "REPORT~1.TXT", NameVerdictKind.HeldBack);
        HeldBack(result, "Report for 2026.txt", NameVerdictKind.HeldBack);
        Assert.Null(ByPath(result)["Other report.txt"].IntoRight);
        NoCopyPlusRemove(result, "REPORT~1.TXT", "Report for 2026.txt");
    }

    [Fact]
    public void A_name_that_ZFS_formKC_resolves_holds_back_the_source_name_and_the_file_with_its_ID()
    {
        var (lab, source, folder) = Lab(NameLab.Zfs());
        string circled = (char)0x2460 + ".txt";
        folder.File("1.txt").File("2.txt");
        folder.Aliases[circled] = "1.txt";
        source.File(circled);
        var result = lab.Compare();
        HeldBack(result, circled, NameVerdictKind.HeldBack);
        HeldBack(result, "1.txt", NameVerdictKind.HeldBack);
        Assert.Null(ByPath(result)["2.txt"].IntoRight);
        NoCopyPlusRemove(result, circled, "1.txt");
    }

    [Fact]
    public void Names_the_target_cannot_hold_are_refused_before_any_lookup_and_never_paired_by_pattern()
    {
        var (lab, source, folder) = Lab(NameLab.Ntfs(), NameLab.NtfsFold);
        lab.Refuse = name => name.IndexOfAny(['<', '>', ':', '"', '/', '\\', '|', '?', '*']) >= 0 || name.EndsWith('.') || name.EndsWith(' ')
            ? "The name cannot be written on Windows." : null;
        string[] refused = ["a*.txt", "b?.txt", "c.", "d "];
        foreach (var name in refused) source.File(name);
        folder.File("ab.txt").File("bb.txt").File("c").File("d");
        var result = lab.Compare();
        Assert.DoesNotContain(lab.Asked, a => refused.Contains(a.Name));
        // Never grouped or paired by what a pattern would match.
        Assert.All(new[] { "ab.txt", "bb.txt" }, p => Assert.Null(ByPath(result)[p].IntoRight));
        Assert.All(refused, p => Assert.Null(ByPath(result)[p].RightName));
        // Win32 writes and opens "c." and "d " as "c" and "d": those are likely their only copies, held back, so Mirror
        // never removes the one spelling while the other is not copied (C2 review).
        HeldBack(result, "c", NameVerdictKind.HeldBack);
        HeldBack(result, "d", NameVerdictKind.HeldBack);
        NoCopyPlusRemove(result, "c", "d");
        Assert.Contains("which this folder cannot hold", ByPath(result)["c"].IntoRight!.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_compare_against_an_SFTP_folder_pairs_NFC_and_NFD_where_the_server_finds_one_file_and_flags_both_otherwise()
    {
        var (lab, source, folder) = Lab(NameLab.Sftp(), NameLab.CanonicalFold);
        source.File(Nfc);
        folder.File(Nfd);
        var entry = Assert.Single(lab.Compare().Entries);
        Assert.Equal((Nfc, Nfd), (entry.RelativePath, entry.RightName));
        Assert.Contains("on the right " + NameEquivalence.Quote(Nfd, Nfc), entry.Note);

        (lab, source, folder) = Lab(NameLab.Sftp());
        source.File(Nfc);
        folder.File(Nfd);
        var result = lab.Compare();
        Assert.Equal(2, result.Entries.Count);
        Assert.All(result.Entries, e => Assert.Contains("into the right: Not synchronized:", e.Note));
        // The panel compare flags and marks both.
        var compared = DirectoryCompare.Compare([.. source.Items.Select(i => i.Entry)], [.. folder.Items.Select(i => i.Entry)],
            CompareCriteria.Size, TimeSpan.Zero, null, TestContext.Current.CancellationToken, new ComparedFolders(lab.At("L"), lab.At("R"), new NameEquivalence(_ => lab)));
        Assert.Equal(2, compared.NameIssues);
        Assert.Equal([Nfc], compared.LeftMarks);
        Assert.Equal([Nfd], compared.RightMarks);
    }

    [Fact]
    public void A_case_sensitive_source_with_both_case_variants_may_collide_in_an_insensitive_target()
    {
        var (lab, source, folder) = Lab(NameLab.Ntfs(), NameLab.NtfsFold);
        source.File("A.txt", size: 2, modified: Later).File("a.txt", size: 2, modified: Later);
        var empty = lab.Compare();
        HeldBack(empty, "A.txt", NameVerdictKind.Collides);
        HeldBack(empty, "a.txt", NameVerdictKind.Collides);
        NoCopyPlusRemove(empty, "A.txt", "a.txt");

        folder.File("a.txt");
        var holding = lab.Compare();
        HeldBack(holding, "A.txt", NameVerdictKind.Collides);
        HeldBack(holding, "a.txt", NameVerdictKind.Collides);
        Assert.DoesNotContain(Plan(holding).Values, i => i.CanInclude);
    }

    [Fact]
    public void What_a_held_back_folder_holds_is_held_back_in_that_direction()
    {
        var lab = new NameLab();
        var source = lab.Folder("L", NameLab.Ext4());
        var target = lab.Folder("R", NameLab.Ntfs());
        target.Fold = NameLab.NtfsFold;
        target.ExactFirst = false;
        source.Dir("Docs");
        target.Dir("Docs").Dir("DOCS");
        lab.Folder("L/Docs", NameLab.Ext4()).File("new.txt");
        lab.Folder("R/Docs", NameLab.Ntfs()).Fold = NameLab.NtfsFold;
        var result = lab.Compare();
        HeldBack(result, "DOCS", NameVerdictKind.Collides);
        // The pair itself has a row, which the plan lists with why (C2 review).
        HeldBack(result, "Docs", NameVerdictKind.Collides);
        Assert.Equal((TreeDiffKind.Same, SyncAction.None), (ByPath(result)["Docs"].Kind, Plan(result)["Docs"].Action));
        var inside = ByPath(result)["Docs/new.txt"];
        Assert.Equal(NameVerdictKind.Inherited, inside.IntoRight?.Kind);
        Assert.Equal(SyncAction.None, Plan(result)["Docs/new.txt"].Action);
        // Into the left nothing holds it back.
        Assert.Null(inside.IntoLeft);
    }

    [Fact]
    public void A_folder_pair_held_back_one_way_is_reported_by_the_plan_where_all_it_holds_is_the_same()
    {
        // vfat takes Docs and docs for one folder, ext4 keeps them apart: Mirror into ext4 said "nothing to do", ext4 kept
        // docs, and no row said why (C2 review).
        var lab = new NameLab();
        var vfat = lab.Folder("L", NameLab.Vfat());
        vfat.Fold = NameLab.CaselessFold;
        vfat.Dir("Docs");
        lab.Folder("R", NameLab.Ext4()).Dir("docs");
        lab.Folder("L/Docs", NameLab.Vfat()).File("a.txt");
        lab.Folder("R/docs", NameLab.Ext4()).File("a.txt");
        var result = lab.Compare();
        Assert.DoesNotContain(result.Entries, e => e.IsDifference);
        var pair = ByPath(result)["Docs"];
        Assert.Equal((TreeDiffKind.Same, "docs", NameVerdictKind.OneWay), (pair.Kind, pair.RightName, pair.IntoRight?.Kind));
        var item = Assert.Single(SyncPlanner.Propose(result, sourceIsLeft: true, SyncMode.Mirror));
        Assert.Equal(("Docs", SyncAction.None, false), (item.Entry.RelativePath, item.Action, item.CanInclude));
        Assert.StartsWith("Not synchronized", item.Reason, StringComparison.Ordinal);
        // Into vfat the two are one folder, the same: nothing to report.
        Assert.Empty(SyncPlanner.Propose(result, sourceIsLeft: false, SyncMode.Mirror));
    }

    [Fact]
    public void Names_in_a_folder_the_plan_creates_cost_no_lookups()
    {
        var (lab, source, folder) = Lab(NameLab.Smb());
        source.Dir("new");
        var created = lab.Folder("L/new", NameLab.Ext4());
        for (int i = 0; i < 1000; i++) created.File($"file{i}.txt");
        folder.File("old.txt");
        var result = lab.Compare();
        Assert.Equal([("R", "new")], lab.Asked.ToArray());
        Assert.Equal(SyncAction.Copy, Plan(result)["new"].Action);
    }

    [Fact]
    public void Lookups_run_up_to_sixteen_at_a_time_on_network_folders_and_one_at_a_time_elsewhere()
    {
        foreach (var (facts, expected) in new[] { (NameLab.Smb(), 16), (NameLab.Ntfs(), 1) })
        {
            var (lab, source, folder) = Lab(facts);
            folder.Latency = TimeSpan.FromMilliseconds(5);
            for (int i = 0; i < 80; i++) source.File($"new{i}.txt");
            var progress = new List<NameCheckProgress>();
            var result = lab.Compare(names: new NameEquivalence(_ => lab, p => { lock (progress) progress.Add(p); }));
            Assert.Equal(80, result.Entries.Count);
            Assert.True(expected == 1 ? lab.MaxInFlight == 1 : lab.MaxInFlight is > 1 and <= 16, $"{facts.TypeName}: {lab.MaxInFlight} at a time");
            Assert.Equal(new NameCheckProgress(80, 80), progress[^1]);
            Assert.Equal("Checking names in the target: 80 of 80", progress[^1].Text);
        }
    }

    [Fact]
    public void A_folder_whose_lookups_cannot_be_opened_holds_back_what_they_would_decide()
    {
        // A lost server connection fails the comparison of nothing: every lookup counts as found.
        var (lab, source, folder) = Lab(NameLab.Sftp());
        folder.OpenFails = "The connection to the server was lost.";
        source.File("new.txt").File("A.txt");
        folder.File("a.txt").File("same.txt");
        source.File("same.txt");
        var result = lab.Compare();
        HeldBack(result, "new.txt", NameVerdictKind.HeldBack);
        Assert.Contains("The connection to the server was lost.", ByPath(result)["new.txt"].IntoRight!.Reason);
        HeldBack(result, "A.txt", NameVerdictKind.Unconfirmed);
        HeldBack(result, "a.txt", NameVerdictKind.Unconfirmed);
        Assert.Equal((TreeDiffKind.Same, null), (ByPath(result)["same.txt"].Kind, ByPath(result)["same.txt"].IntoRight));
    }

    [Fact]
    public void A_probe_answer_holds_for_the_same_device_only_where_one_case_rule_holds()
    {
        int Probes(FolderFacts facts)
        {
            var lab = new NameLab();
            var names = new NameEquivalence(_ => lab);
            for (int i = 0; i < 3; i++)
            {
                lab.Folder($"L{i}", NameLab.Ext4()).File("A.txt", size: 2, modified: Later);
                lab.Folder($"R{i}", facts).File("a.txt");
                _ = lab.Compare($"L{i}", $"R{i}", names);
            }
            return lab.Asked.Count(a => a.Name == "A.TXT");
        }
        Assert.Equal(1, Probes(NameLab.LinuxNtfs()));
        Assert.Equal(3, Probes(NameLab.Nfs()));
    }
}
