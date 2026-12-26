using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.Compare;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

/// <summary>
/// Name equivalence (C-02) on the real file systems of this machine: NTFS with and without the case-sensitive flag and
/// with 8.3 short names on Windows; ext4 and tmpfs on Linux, and, where a root-prepared mount is named by an environment
/// variable, ext4 casefold and vfat images (FILECAT_C02_CASEFOLD_DIR, FILECAT_C02_VFAT_DIR).
/// </summary>
public sealed partial class NameEquivalencePlatformTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose()
    {
        // A case-sensitive folder may hold names that differ only in case: remove its entries one by one.
        try { _dir.Dispose(); }
        catch (IOException) { }
    }

    /// <summary>The local facts, counting lookups.</summary>
    private sealed class Counting(IFolderNameFacts inner) : IFolderNameFacts
    {
        private int _lookups;
        public int Lookups => Volatile.Read(ref _lookups);
        public List<string> Names { get; } = [];
        public FolderFacts Describe(Location folder, CancellationToken ct) => inner.Describe(folder, ct);
        public INameLookupSession OpenLookups(Location folder, CancellationToken ct) => new Session(this, inner.OpenLookups(folder, ct));
        public LocalizedText? RefuseName(string name) => inner.RefuseName(name);

        private sealed class Session(Counting owner, INameLookupSession inner) : INameLookupSession
        {
            public NameLookup Lookup(string name, CancellationToken ct)
            {
                Interlocked.Increment(ref owner._lookups);
                lock (owner.Names) owner.Names.Add(name);
                return inner.Lookup(name, ct);
            }

            public void Dispose() => inner.Dispose();
        }
    }

    private static ProviderRegistry Providers(params ResourceProvider[] more)
    {
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        foreach (var provider in more) providers.Register(provider);
        return providers;
    }

    private static TreeCompareResult Compare(ProviderRegistry providers, Location left, Location right, Counting counting) =>
        TreeCompare.Compare(providers, left, right, CompareCriteria.Size | CompareCriteria.Time, TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken, names: new NameEquivalence(l => l.IsFileSystem ? counting : providers.For(l).NameFacts));

    private static Dictionary<string, TreeDiffEntry> ByPath(TreeCompareResult result) =>
        result.Entries.ToDictionary(e => e.RelativePath, StringComparer.Ordinal);

    private static Dictionary<string, SyncItem> Plan(TreeCompareResult result, SyncMode mode = SyncMode.Mirror, bool sourceIsLeft = true) =>
        SyncPlanner.Propose(result, sourceIsLeft, mode).ToDictionary(i => i.Entry.RelativePath, StringComparer.Ordinal);

    private string Put(string folder, string name, string content = "x", DateTime? modified = null)
    {
        string path = Path.Combine(folder, name);
        File.WriteAllText(path, content);
        if (modified is { } time) File.SetLastWriteTimeUtc(path, time);
        return path;
    }

    /// <summary>Sets a folder's case-sensitive flag with fsutil, or skips where this machine refuses it.</summary>
    internal static void SetCaseSensitive(string folder, bool on)
    {
        var start = new ProcessStartInfo("fsutil.exe") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "file", "setCaseSensitiveInfo", folder, on ? "enable" : "disable" }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(30_000), "fsutil did not finish");
        Assert.SkipWhen(process.ExitCode != 0, $"fsutil cannot set the case-sensitive flag here: {output.Trim()}");
    }

    // ---- The check before a removal (every platform) -----------------------------------------------------------------

    [Fact]
    public async Task A_removal_keeps_the_item_a_written_source_name_resolves_to_and_only_that()
    {
        // The executor's own check (C2 review): a synchronization removes a.txt and writes A.txt in the same folder. Where
        // A.txt resolves to a.txt when the removal runs, the copy did not happen and a.txt is the target's only copy.
        string folder = _dir.Dir("removal");
        string item = Path.Combine(folder, "a.txt");
        File.WriteAllText(item, "the target's only copy");
        File.WriteAllText(Path.Combine(folder, "b.txt"), "another file");
        if (!File.Exists(Path.Combine(folder, "A.TXT")))
        {
            // A case-sensitive folder (Linux): A.txt as a hard link is the same file by another name.
            Assert.SkipWhen(OperatingSystem.IsWindows(), "This temporary folder is case-sensitive.");
            using var ln = Process.Start(new ProcessStartInfo("ln") { ArgumentList = { item, Path.Combine(folder, "A.txt") } })!;
            Assert.True(ln.WaitForExit(30_000) && ln.ExitCode == 0, "ln failed");
        }
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var jobs = new FileCat.Core.Jobs.JobManager(new PortableFileOperations(), providers, Path.Combine(_dir.Path, "journal"));
        async Task<string[]> Remove(string written)
        {
            var source = ItemRef.ForFileSystemPath(item, EntryKind.File);
            var job = jobs.Submit(new FileCat.Core.Jobs.JobRequest
            {
                Kind = FileCat.Core.Jobs.JobKind.Delete, Sources = [source], OnlyAsCompared = true,
                ResolvingNames = new Dictionary<ItemRef, IReadOnlyList<string>> { [source] = [written] },
            });
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!job.State.IsFinished())
            {
                Assert.True(DateTime.UtcNow < deadline, "The removal did not finish.");
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }
            return [.. job.Issues.Select(issue => issue.Message)];
        }
        // A.txt resolves to a.txt itself: kept, and said why.
        Assert.Contains(await Remove("A.txt"), message => message.Contains("from the source resolves to it in the target", StringComparison.Ordinal));
        Assert.Equal("the target's only copy", File.ReadAllText(item));
        // b.txt is another file: this check does not keep a.txt (no review of the comparison approves the removal here,
        // so another guard still keeps it, for its own reason).
        Assert.DoesNotContain(await Remove("b.txt"), message => message.Contains("resolves to it", StringComparison.Ordinal));
    }

    // ---- Windows ---------------------------------------------------------------------------------------------------

    [Fact]
    public void A_local_link_to_a_network_share_is_described_as_the_share_it_opens()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows handles only.");
        // A share reachable here without credentials: WSL's, served by a network redirector like an SMB share.
        string? distribution = null;
        using (var lxss = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss"))
            if (lxss is not null)
                foreach (string id in lxss.GetSubKeyNames())
                    using (var key = lxss.OpenSubKey(id))
                        distribution ??= key?.GetValue("DistributionName") as string;
        string share = @"\\wsl.localhost\" + distribution + @"\tmp";
        Assert.SkipWhen(distribution is null || !Directory.Exists(share), "No network share is reachable here (WSL's \\wsl.localhost).");
        string link = Path.Combine(_dir.Path, "to-share");
        try { Directory.CreateSymbolicLink(link, share); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Assert.Skip("Symbolic links need Developer Mode or the privilege here: " + ex.Message); return; }
        // The path reads local; the folder it opens is on a server, whose file IDs do not count (C2 review).
        var facts = LocalFolderNameFacts.Instance.Describe(Location.FileSystem(link), TestContext.Current.CancellationToken);
        Assert.True(facts.Network, facts.TypeName);
        Assert.False(facts.FileIdsCount);
        var local = LocalFolderNameFacts.Instance.Describe(Location.FileSystem(_dir.Path), TestContext.Current.CancellationToken);
        Assert.False(local.Network);
        Assert.NotNull(local.Device);
        Assert.Equal(local.TypeName is "NTFS" or "ReFS" or "FAT" or "FAT32" or "exFAT", local.FileIdsCount);
    }

    private void WindowsNtfs()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows NTFS only.");
        var facts = LocalFolderNameFacts.Instance.Describe(Location.FileSystem(_dir.Path), TestContext.Current.CancellationToken);
        Assert.SkipUnless(facts.TypeName == "NTFS", $"The temporary folder is on {facts.TypeName}, not NTFS.");
    }

    [Fact]
    public void NTFS_resolves_a_case_variant_to_the_same_file_by_an_exact_lookup_that_expands_no_pattern()
    {
        WindowsNtfs();
        Put(_dir.Path, "Report.txt");
        Put(_dir.Path, "Report-2.txt");
        var folder = Location.FileSystem(_dir.Path);
        var facts = LocalFolderNameFacts.Instance.Describe(folder, TestContext.Current.CancellationToken);
        Assert.Equal((FolderClass.Windows, false, true, false), (facts.Class, facts.CaseSensitive, facts.FileIdsCount, facts.Network));
        Assert.Equal(NameKey.Wide, NameEquivalence.KnownKey(facts));
        using var lookups = LocalFolderNameFacts.Instance.OpenLookups(folder, TestContext.Current.CancellationToken);
        var exact = lookups.Lookup("Report.txt", TestContext.Current.CancellationToken);
        var variant = lookups.Lookup("REPORT.TXT", TestContext.Current.CancellationToken);
        Assert.Equal(NameLookupOutcome.Found, exact.Outcome);
        Assert.NotNull(exact.FileId);
        Assert.Equal((NameLookupOutcome.Found, exact.FileId, 1L), (variant.Outcome, variant.FileId, variant.Size));
        Assert.Equal(NameLookupOutcome.NotFound, lookups.Lookup("missing.txt", TestContext.Current.CancellationToken).Outcome);
        // A pattern is a name, never a wildcard: it finds neither "Report.txt" nor "Report-2.txt".
        foreach (var pattern in new[] { "Report*", "Report?txt", "Report.tx<" })
            Assert.NotEqual(NameLookupOutcome.Found, lookups.Lookup(pattern, TestContext.Current.CancellationToken).Outcome);
        // Names Windows cannot hold are refused before any lookup.
        foreach (var name in new[] { "a*.txt", "b?.txt", "c.", "d ", "CON", "x:y", "q\"" })
            Assert.NotNull(LocalFolderNameFacts.Instance.RefuseName(name));
        Assert.Null(LocalFolderNameFacts.Instance.RefuseName("ok.txt"));
    }

    [Fact]
    public void Case_variants_pair_as_one_item_through_NTFS_lookups()
    {
        WindowsNtfs();
        string left = _dir.Dir("L"), right = _dir.Dir("R");
        Put(left, "Report.TXT", "newer", new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc));
        Put(right, "report.txt", "old", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Put(left, "report.md", "same", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Put(right, "report.md", "same", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var providers = Providers();
        var counting = new Counting(LocalFolderNameFacts.Instance);
        var result = Compare(providers, Location.FileSystem(left), Location.FileSystem(right), counting);
        var by = ByPath(result);
        Assert.Equal(2, result.Entries.Count);
        Assert.Equal(("report.txt", TreeDiffKind.LeftNewer, null, null), (by["Report.TXT"].RightName, by["Report.TXT"].Kind, by["Report.TXT"].IntoRight, by["Report.TXT"].IntoLeft));
        Assert.Equal(TreeDiffKind.Same, by["report.md"].Kind);
        Assert.Contains("Report.TXT", counting.Names);
        Assert.Equal(SyncAction.ReplaceOlder, Plan(result)["Report.TXT"].Action);
        Assert.DoesNotContain(Plan(result).Values, i => i.Action is SyncAction.Copy or SyncAction.Remove);
    }

    [Fact]
    public void A_case_sensitive_NTFS_folder_keeps_its_case_variants_two_items_with_lookups()
    {
        WindowsNtfs();
        string left = _dir.Dir("L"), right = _dir.Dir("R");
        SetCaseSensitive(left, true);
        SetCaseSensitive(right, true);
        var newer = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        Put(left, "A.txt", "upper", newer);
        Put(left, "a.txt", "lower", newer);
        Put(right, "a.txt", "old", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var facts = LocalFolderNameFacts.Instance.Describe(Location.FileSystem(right), TestContext.Current.CancellationToken);
        Assert.Equal((FolderClass.Windows, true), (facts.Class, facts.CaseSensitive));
        Assert.Equal(NameKey.Canonical, NameEquivalence.KnownKey(facts));
        var counting = new Counting(LocalFolderNameFacts.Instance);
        var result = Compare(Providers(), Location.FileSystem(left), Location.FileSystem(right), counting);
        var by = ByPath(result);
        Assert.Equal(2, result.Entries.Count);
        Assert.All(result.Entries, e => Assert.Null(e.IntoRight));
        Assert.Contains("A.txt", counting.Names);
        Assert.Equal((SyncAction.Copy, true), (Plan(result)["A.txt"].Action, Plan(result)["A.txt"].Include));
        Assert.Equal(SyncAction.ReplaceOlder, Plan(result)["a.txt"].Action);
        // Into a folder without the flag both would collide.
        SetCaseSensitive(right, false);
        result = Compare(Providers(), Location.FileSystem(left), Location.FileSystem(right), new Counting(LocalFolderNameFacts.Instance));
        Assert.All(new[] { "A.txt", "a.txt" }, p => Assert.Equal(NameVerdictKind.Collides, ByPath(result)[p].IntoRight?.Kind));
    }

    [Fact]
    public void An_8dot3_short_name_is_held_back_with_the_file_it_resolves_to_and_Mirror_removes_neither()
    {
        WindowsNtfs();
        string left = _dir.Dir("L"), right = _dir.Dir("R");
        string target = Put(right, "Report for 2026.txt", "the report");
        Put(right, "Other.txt", "other");
        string shortName = ShortName(target);
        Assert.SkipWhen(shortName == "Report for 2026.txt", "8.3 names are not created on this volume.");
        Put(left, shortName, "a different file");
        var counting = new Counting(LocalFolderNameFacts.Instance);
        var result = Compare(Providers(), Location.FileSystem(left), Location.FileSystem(right), counting);
        var by = ByPath(result);
        Assert.Equal(NameVerdictKind.HeldBack, by[shortName].IntoRight?.Kind);
        Assert.Equal(NameVerdictKind.HeldBack, by["Report for 2026.txt"].IntoRight?.Kind);
        Assert.Contains("Report for 2026.txt", by[shortName].IntoRight!.Reason);
        Assert.Null(by["Other.txt"].IntoRight);
        var plan = Plan(result);
        Assert.Equal((SyncAction.None, SyncAction.None), (plan[shortName].Action, plan["Report for 2026.txt"].Action));
        Assert.Equal(SyncAction.Remove, plan["Other.txt"].Action);
    }

    [Fact]
    public void NTFS_pairs_folded_spellings_only_where_its_own_lookup_finds_one_file()
    {
        WindowsNtfs();
        // The spec's Check: whether NTFS's upcase table maps dotless i to I. Either way "ı.txt" and "I.txt" from one source
        // may collide (the wide key reads ı as i), and a pair is made only where the lookup finds one file.
        string[] sourceNames = ["stra" + (char)0xDF + "e.txt", (char)0xFB01 + "le.txt", (char)0x130 + ".txt", (char)0x131 + ".txt", "K" + (char)0x212A + ".txt"];
        string[] targetNames = ["STRASSE.TXT", "FILE.TXT", "i" + (char)0x307 + ".txt", "I.txt", "kk.txt"];
        for (int i = 0; i < sourceNames.Length; i++)
        {
            string left = _dir.Dir("L" + i), right = _dir.Dir("R" + i);
            Put(left, sourceNames[i]);
            Put(right, targetNames[i]);
            bool found;
            using (var lookups = LocalFolderNameFacts.Instance.OpenLookups(Location.FileSystem(right), TestContext.Current.CancellationToken))
                found = lookups.Lookup(sourceNames[i], TestContext.Current.CancellationToken).Outcome == NameLookupOutcome.Found;
            var result = Compare(Providers(), Location.FileSystem(left), Location.FileSystem(right), new Counting(LocalFolderNameFacts.Instance));
            var row = ByPath(result)[sourceNames[i]];
            if (found) Assert.Equal(targetNames[i], row.RightName);
            else Assert.Equal(NameVerdictKind.Unconfirmed, row.IntoRight?.Kind);
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"C02_NTFS {string.Join(" ", sourceNames[i].EnumerateRunes().Select(r => $"U+{r.Value:X4}"))} against {targetNames[i]}: {(found ? "one file" : "two files")}");
        }
    }

    private static string ShortName(string path)
    {
        var buffer = new char[1024];
        uint length = GetShortPathName(path, buffer, (uint)buffer.Length);
        return length == 0 ? Path.GetFileName(path) : Path.GetFileName(new string(buffer, 0, (int)length));
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetShortPathNameW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint GetShortPathName(string longPath, [Out] char[] shortPath, uint length);

    [Fact]
    public void Source_names_Windows_cannot_hold_are_refused_and_reported_never_looked_up_or_paired_by_pattern()
    {
        WindowsNtfs();
        // A source that holds names a Windows folder cannot: a server's or an archive's listing.
        var lab = new NameLab();
        var source = lab.Folder("L", NameLab.Ext4());
        foreach (var name in new[] { "a*.txt", "b?.txt", "c.", "d ", "CON" }) source.File(name);
        string right = _dir.Dir("R");
        foreach (var name in new[] { "ab.txt", "bb.txt", "c", "d", "CON.txt" }) Put(right, name);
        var counting = new Counting(LocalFolderNameFacts.Instance);
        var result = Compare(Providers(lab), lab.At("L"), Location.FileSystem(right), counting);
        Assert.Equal(0, counting.Lookups);
        var plan = Plan(result, SyncMode.Update);
        foreach (var name in new[] { "a*.txt", "b?.txt", "c.", "d ", "CON" })
        {
            Assert.Equal(SyncAction.None, plan[name].Action);
            Assert.StartsWith("Not synchronized: “" + name + "”:", plan[name].Reason);
        }
        Assert.All(new[] { "ab.txt", "bb.txt", "CON.txt" }, p => Assert.Null(ByPath(result)[p].IntoRight));
        // Win32 writes and opens "c." and "d " as "c" and "d": likely their only copies, held back, so Mirror removes
        // neither while the refused names are not copied (C2 review).
        var mirror = Plan(result, SyncMode.Mirror);
        foreach (var name in new[] { "c", "d" })
        {
            Assert.Equal(NameVerdictKind.HeldBack, ByPath(result)[name].IntoRight?.Kind);
            Assert.Equal((SyncAction.None, false), (mirror[name].Action, mirror[name].CanInclude));
        }
    }

    [Fact]
    public void A_link_whose_name_is_a_case_variant_is_looked_up_as_itself_never_followed()
    {
        string folder = _dir.Dir("R");
        string other = _dir.Dir(Path.Combine("R", "other"));
        Put(other, "inside.txt");
        string link = Path.Combine(folder, "LINK");
        try { Directory.CreateSymbolicLink(link, other); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This process cannot create a symbolic link: " + ex.Message);
        }
        var location = Location.FileSystem(folder);
        using var lookups = LocalFolderNameFacts.Instance.OpenLookups(location, TestContext.Current.CancellationToken);
        string asked = OperatingSystem.IsWindows() ? "link" : "LINK";
        var found = lookups.Lookup(asked, TestContext.Current.CancellationToken);
        var itself = lookups.Lookup("LINK", TestContext.Current.CancellationToken);
        var target = lookups.Lookup("other", TestContext.Current.CancellationToken);
        Assert.Equal((NameLookupOutcome.Found, true), (found.Outcome, found.IsLink));
        Assert.Equal(itself.FileId, found.FileId);
        Assert.NotEqual(target.FileId, found.FileId);
    }

    // ---- Linux ---------------------------------------------------------------------------------------------------

    [Fact]
    public void Ext4_and_tmpfs_folders_without_casefold_pair_exactly_with_no_lookups()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        int checkedRoots = 0;
        foreach (string root in new[] { _dir.Path, "/dev/shm" })
        {
            if (!Directory.Exists(root)) continue;
            string folder = Directory.CreateDirectory(Path.Combine(root, "filecat-c02-" + Guid.NewGuid().ToString("N")[..8])).FullName;
            try
            {
                var facts = LocalFolderNameFacts.Instance.Describe(Location.FileSystem(folder), TestContext.Current.CancellationToken);
                TestContext.Current.TestOutputHelper?.WriteLine($"C02_LINUX {root}: {facts.TypeName}, casefold {facts.CaseFold}, device {facts.Device}");
                if (facts.Class is not (FolderClass.Ext or FolderClass.Tmpfs)) continue;
                checkedRoots++;
                Assert.Equal(false, facts.CaseFold);
                Assert.Equal(NameKey.Exact, NameEquivalence.KnownKey(facts));
                string left = Directory.CreateDirectory(Path.Combine(folder, "L")).FullName, right = Directory.CreateDirectory(Path.Combine(folder, "R")).FullName;
                Put(left, "A.txt");
                Put(left, "a.txt");
                Put(right, "a.txt");
                var counting = new Counting(LocalFolderNameFacts.Instance);
                var result = Compare(Providers(), Location.FileSystem(left), Location.FileSystem(right), counting);
                Assert.Equal(2, result.Entries.Count);
                Assert.All(result.Entries, e => Assert.Null(e.IntoRight));
                Assert.Equal(0, counting.Lookups);
            }
            finally { Directory.Delete(folder, recursive: true); }
        }
        Assert.SkipWhen(checkedRoots == 0, "Neither the temporary folder nor /dev/shm is on ext4 or tmpfs here.");
    }

    /// <summary>A folder on a root-prepared mount, named by an environment variable, or a skip.</summary>
    private static string Mounted(string variable, string what)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        string? root = Environment.GetEnvironmentVariable(variable);
        Assert.SkipWhen(string.IsNullOrEmpty(root) || !Directory.Exists(root), $"Set {variable} to a writable folder on {what}.");
        return Directory.CreateDirectory(Path.Combine(root!, "filecat-c02-" + Guid.NewGuid().ToString("N")[..8])).FullName;
    }

    [Fact]
    public void An_ext4_casefold_folder_takes_the_wide_key_and_pairs_what_its_lookups_find()
    {
        string folder = Mounted("FILECAT_C02_CASEFOLD_DIR", "an ext4 file system made with -O casefold, in a folder with chattr +F");
        try
        {
            var facts = LocalFolderNameFacts.Instance.Describe(Location.FileSystem(folder), TestContext.Current.CancellationToken);
            Assert.Equal((FolderClass.Ext, true), (facts.Class, facts.CaseFold));
            Assert.Equal(NameKey.Wide, NameEquivalence.KnownKey(facts));
            string source = Directory.CreateDirectory(Path.Combine(_dir.Path, "L")).FullName;
            string[] sourceNames = ["Makefile", (char)0x390 + ".txt", "stra" + (char)0xDF + "e.txt", (char)0xFB01 + "le.txt", (char)0x130 + ".txt"];
            string[] targetNames = ["MAKEFILE", "" + (char)0x3AA + (char)0x301 + ".txt", "STRASSE.TXT", "FILE.TXT", "i" + (char)0x307 + ".txt"];
            using (var lookups = LocalFolderNameFacts.Instance.OpenLookups(Location.FileSystem(folder), TestContext.Current.CancellationToken))
            {
                foreach (var name in targetNames) Put(folder, name);
                foreach (var name in sourceNames) Put(source, name);
                var counting = new Counting(LocalFolderNameFacts.Instance);
                var result = Compare(Providers(), Location.FileSystem(source), Location.FileSystem(folder), counting);
                for (int i = 0; i < sourceNames.Length; i++)
                {
                    // Paired only where the target's own lookup finds one file; otherwise held back, never copied and removed.
                    bool found = lookups.Lookup(sourceNames[i], TestContext.Current.CancellationToken).Outcome == NameLookupOutcome.Found;
                    var by = ByPath(result);
                    if (found) Assert.Equal(targetNames[i], by[sourceNames[i]].RightName);
                    else Assert.Equal(NameVerdictKind.Unconfirmed, by[sourceNames[i]].IntoRight?.Kind);
                    TestContext.Current.TestOutputHelper?.WriteLine($"{sourceNames[i]} against {targetNames[i]}: {(found ? "one file" : "two files")}");
                }
                Assert.Equal(targetNames[0], ByPath(result)["Makefile"].RightName);
            }
            // A link whose name is a case variant is looked up as itself.
            File.CreateSymbolicLink(Path.Combine(folder, "LINK"), "MAKEFILE");
            using var again = LocalFolderNameFacts.Instance.OpenLookups(Location.FileSystem(folder), TestContext.Current.CancellationToken);
            var link = again.Lookup("link", TestContext.Current.CancellationToken);
            Assert.Equal((NameLookupOutcome.Found, true), (link.Outcome, link.IsLink));
            Assert.NotEqual(again.Lookup("MAKEFILE", TestContext.Current.CancellationToken).FileId, link.FileId);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void A_vfat_folder_pairs_case_variants_and_holds_back_a_short_name_with_its_file()
    {
        string folder = Mounted("FILECAT_C02_VFAT_DIR", "a vfat file system");
        try
        {
            var facts = LocalFolderNameFacts.Instance.Describe(Location.FileSystem(folder), TestContext.Current.CancellationToken);
            Assert.Equal(FolderClass.Fat, facts.Class);
            string source = Directory.CreateDirectory(Path.Combine(_dir.Path, "L")).FullName;
            Put(folder, "readme.md", "same", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            Put(source, "README.MD", "same", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            Put(folder, "Report for 2026.txt", "the report");
            Put(source, "REPORT~1.TXT", "a different file");
            Put(folder, "Other.txt", "other");
            var counting = new Counting(LocalFolderNameFacts.Instance);
            var result = Compare(Providers(), Location.FileSystem(source), Location.FileSystem(folder), counting);
            var by = ByPath(result);
            Assert.Equal("readme.md", by["README.MD"].RightName);
            Assert.Equal(NameVerdictKind.HeldBack, by["REPORT~1.TXT"].IntoRight?.Kind);
            Assert.Equal(NameVerdictKind.HeldBack, by["Report for 2026.txt"].IntoRight?.Kind);
            Assert.Null(by["Other.txt"].IntoRight);
            var plan = Plan(result);
            Assert.Equal((SyncAction.None, SyncAction.None), (plan["REPORT~1.TXT"].Action, plan["Report for 2026.txt"].Action));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
