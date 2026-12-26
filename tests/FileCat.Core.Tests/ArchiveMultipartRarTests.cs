using System.Security.Cryptography;
using FileCat.Archives;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;
using FileCat.Core.Search;
using FileCat.Core.Selection;

namespace FileCat.Core.Tests;

public sealed class ArchiveMultipartRarTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly ProviderRegistry _providers = new();
    private readonly ArchiveProvider _archives;
    private readonly string _scratch;
    private readonly List<string> _files = [];
    // Independently extracted and hashed with 7-Zip 24.01, rather than another FileCat reader.
    private static readonly Dictionary<string, (int Bytes, string SHA256)> Expected = new(StringComparer.Ordinal)
    {
        ["exe/test.exe"] = (45056, "8557928804f57ecc340b3bb38b095a3607474ec8deb0076f316fcfe02b562106"),
        ["jpg/test.jpg"] = (40372, "b251c7501fb0f55dd4a92feabe0a6f5733bc40a02679498155fae9b30138fc53"),
        ["тест.txt"] = (15498, "4d581d93d369f6e1c9b295ff38d82dabd577f927dfaf0c35818c015c85e322d9")
    };

    public ArchiveMultipartRarTests()
    {
        _scratch = Path.Combine(_dir.Path, "scratch");
        _archives = new ArchiveProvider(_scratch, _providers);
        var zip = new ZipProvider(_scratch) { OtherArchives = _archives };
        _providers.Register(_archives);
        _providers.Register(zip);
        _providers.Register(new LocalFileSystemProvider { ContainerDetector = new ContainerDetectors(zip, _archives) });
    }

    public void Dispose()
    {
        foreach (string path in _files) _archives.Release(path);
        _dir.Dispose();
    }

    private string Fixture(int start, params int[] omitted)
    {
        for (int part = 1; part <= 6; part++)
        {
            if (omitted.Contains(part)) continue;
            string name = $"Rar5.multi.part{part:00}.rar";
            string path = Path.Combine(_dir.Path, name);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Archives", name), path);
            _files.Add(path);
        }
        return PathUtil.WithDiskCase(Path.Combine(_dir.Path, $"Rar5.multi.part{start:00}.rar"));
    }

    private static string MemberPath(ItemRef item) => (item.Parent.Path.TrimEnd('/') + "/" + item.Name).TrimStart('/');
    private Dictionary<string, string> InputHashes() => _files.ToDictionary(p => p, p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));
    private void CheckInputs(Dictionary<string, string> before)
    {
        Assert.All(before, p => Assert.Equal(p.Value, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p.Key)))));
        Assert.False(Directory.Exists(_scratch));
    }

    private void CheckContent(ItemRef item)
    {
        var expected = Expected[MemberPath(item)];
        Assert.Equal(expected.Bytes, item.Size);
        using var content = _archives.OpenContent(item);
        Assert.NotNull(content);
        Assert.Equal(expected.Bytes, content.Length);
        byte[] bytes = new byte[expected.Bytes + 1];
        int total = 0, n;
        while ((n = content.Read(total, bytes.AsSpan(total))) > 0) total += n;
        Assert.Equal(expected.Bytes, total);
        Assert.Equal(expected.SHA256, Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0, total))).ToLowerInvariant());
    }

    [Fact]
    public void Unidentified_secondary_volume_disables_catalog_reuse()
    {
        string archive = Fixture(1);
        var before = InputHashes();
        var files = new IdentityAwareTestFiles();
        string selectedIdentity = Assert.IsType<string>(files.GetFileIdentity(archive));
        int opened = 0;
        _archives.GetSourceIdentity = path => PathUtil.SafetyComparer.Equals(path, archive) ? selectedIdentity : null;
        _archives.GetOpenedSourceIdentity = handle =>
        {
            Interlocked.Increment(ref opened);
            return files.GetHandleIdentity(handle) == selectedIdentity ? selectedIdentity : null;
        };
        var members = new ProviderArchiveMembers(_providers);
        var firstWarnings = new List<string>();
        var first = members.List(archive, text => firstWarnings.Add(text.ToString()), TestContext.Current.CancellationToken)
            .Where(item => !item.IsContainer).ToList();
        Assert.Empty(firstWarnings);
        Assert.Equal(Expected.Keys.Order(), first.Select(MemberPath).Order());
        int firstOpens = Volatile.Read(ref opened);
        Assert.True(firstOpens >= 6);

        var nextWarnings = new List<string>();
        var next = members.List(archive, text => nextWarnings.Add(text.ToString()), TestContext.Current.CancellationToken)
            .Where(item => !item.IsContainer).ToList();
        Assert.Empty(nextWarnings);
        Assert.Equal(first.Select(MemberPath).Order(), next.Select(MemberPath).Order());
        Assert.True(Volatile.Read(ref opened) > firstOpens,
            "A secondary volume has no opened identity, but the cached multipart catalog was reused.");
        foreach (var item in next) CheckContent(item);
        CheckInputs(before);
    }

    [Fact]
    public void In_place_secondary_volume_rewrite_does_not_reuse_the_old_catalog()
    {
        string archive = Fixture(1);
        string secondary = Path.Combine(_dir.Path, "Rar5.multi.part03.rar");
        _archives.GetSourceIdentity = _ => "owned-stable-identity";
        int opened = 0;
        _archives.GetOpenedSourceIdentity = _ =>
        {
            Interlocked.Increment(ref opened);
            return "owned-stable-identity";
        };
        var members = new ProviderArchiveMembers(_providers);
        var warnings = new List<string>();
        var first = members.List(archive, text => warnings.Add(text.ToString()), TestContext.Current.CancellationToken).Where(i => !i.IsContainer).ToList();
        Assert.Equal(Expected.Keys.Order(), first.Select(MemberPath).Order());
        Assert.Empty(warnings);
        int firstOpens = Volatile.Read(ref opened);
        Assert.True(firstOpens >= 6);
        Assert.Equal(3, members.List(archive, text => warnings.Add(text.ToString()), TestContext.Current.CancellationToken).Count(i => !i.IsContainer));
        Assert.Equal(firstOpens, Volatile.Read(ref opened));

        byte[] original = File.ReadAllBytes(secondary);
        byte[] changed = (byte[])original.Clone();
        changed[changed.Length / 2] ^= 0x5A;
        DateTime stamp = File.GetLastWriteTimeUtc(secondary);
        string? token = SourceChangeToken.FromPath(secondary);
        Assert.NotNull(token);
        // Without a change journal (Windows Sandbox's freshly formatted test volume) the token is the change time, which
        // moves with the clock's tick (15.6 ms there; Linux's coarse clock too): a rewrite in the tick the volume was written
        // in, its write time restored, would leave the token as it was. The rewrite is made two ticks later, as one by
        // another program would be.
        Thread.Sleep(40);
        File.WriteAllBytes(secondary, changed);
        File.SetLastWriteTimeUtc(secondary, stamp);
        Assert.Equal(original.Length, new FileInfo(secondary).Length);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(secondary));
        Assert.NotEqual(token, SourceChangeToken.FromPath(secondary));

        warnings.Clear();
        var error = Record.Exception(() => members.List(archive, text => warnings.Add(text.ToString()), TestContext.Current.CancellationToken).ToList());
        Assert.True(error is null or IOException or InvalidDataException, error?.ToString());
        Assert.True(Volatile.Read(ref opened) > firstOpens,
            "The secondary source changed in place, but the cached RAR catalog was reused without reopening its volumes.");
        Assert.Equal(changed, File.ReadAllBytes(secondary));
    }

    [Fact]
    public void Replaced_secondary_volume_does_not_reuse_the_old_catalog()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The Windows test host blocks renaming the held volume; Unix uses the owned rename control.");
        string archive = Fixture(1);
        string secondary = Path.Combine(_dir.Path, "Rar5.multi.part03.rar");
        _archives.GetSourceIdentity = _ => "owned-stable-identity";
        int opened = 0;
        _archives.GetOpenedSourceIdentity = _ =>
        {
            Interlocked.Increment(ref opened);
            return "owned-stable-identity";
        };
        var members = new ProviderArchiveMembers(_providers);
        Assert.Equal(3, members.List(archive, _ => { }, TestContext.Current.CancellationToken).Count(i => !i.IsContainer));
        int firstOpens = Volatile.Read(ref opened);

        string retired = Path.Combine(_dir.Path, "retired-part03");
        string replacement = Path.Combine(_dir.Path, "replacement-part03");
        // The replacement's change time must fall in a later tick of the coarse clock than the volume's (see above).
        Thread.Sleep(40);
        File.Copy(secondary, replacement);
        File.SetLastWriteTimeUtc(replacement, File.GetLastWriteTimeUtc(secondary));
        string? originalToken = SourceChangeToken.FromPath(secondary);
        Assert.NotNull(originalToken);
        File.Move(secondary, retired);
        File.Move(replacement, secondary);
        Assert.NotEqual(originalToken, SourceChangeToken.FromPath(secondary));

        var error = Record.Exception(() => members.List(archive, _ => { }, TestContext.Current.CancellationToken).ToList());
        Assert.True(error is null or IOException or InvalidDataException, error?.ToString());
        Assert.True(Volatile.Read(ref opened) > firstOpens,
            "The selected RAR path was unchanged, but its replaced secondary volume reused the old catalog.");
    }

    [Fact]
    public void Newly_available_middle_volume_refreshes_the_incomplete_catalog()
    {
        string archive = Fixture(1, 3);
        _archives.GetSourceIdentity = _ => "owned-stable-identity";
        int opened = 0;
        _archives.GetOpenedSourceIdentity = _ =>
        {
            Interlocked.Increment(ref opened);
            return "owned-stable-identity";
        };
        var members = new ProviderArchiveMembers(_providers);
        var warnings = new List<string>();
        Assert.Equal(3, members.List(archive, text => warnings.Add(text.ToString()), TestContext.Current.CancellationToken).Count(i => !i.IsContainer));
        Assert.Contains(warnings, w => w.Contains("Some volumes", StringComparison.Ordinal));
        int firstOpens = Volatile.Read(ref opened);

        string restored = Path.Combine(_dir.Path, "Rar5.multi.part03.rar");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Archives", "Rar5.multi.part03.rar"), restored);
        _files.Add(restored);
        warnings.Clear();
        Assert.Equal(3, members.List(archive, text => warnings.Add(text.ToString()), TestContext.Current.CancellationToken).Count(i => !i.IsContainer));
        Assert.Empty(warnings);
        Assert.True(Volatile.Read(ref opened) > firstOpens);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void Every_part_of_a_complete_set_has_the_same_members_and_independent_bytes(int start)
    {
        string archive = Fixture(start);
        var before = InputHashes();
        var warnings = new List<string>();
        var items = new ProviderArchiveMembers(_providers).List(archive, text => warnings.Add(text.ToString()), TestContext.Current.CancellationToken)
            .Where(i => !i.IsContainer).ToList();
        Assert.Empty(warnings);
        Assert.Equal(Expected.Keys.Order(), items.Select(MemberPath).Order());
        Assert.All(items, i => { Assert.Equal(archive, i.Parent.Container!.Path); Assert.Equal(0, i.Ordinal); });
        Assert.False(Directory.Exists(_scratch));
        foreach (var item in items.AsEnumerable().Reverse().Concat(items)) CheckContent(item);
        CheckInputs(before);
    }

    [Fact]
    public void A_missing_middle_part_is_reported_before_content_and_in_initial_and_narrowed_searches()
    {
        string archive = Fixture(1, 3);
        var before = InputHashes();
        var members = new ProviderArchiveMembers(_providers);
        var warnings = new List<string>();
        var items = members.List(archive, text => warnings.Add(text.ToString()), TestContext.Current.CancellationToken).Where(i => !i.IsContainer).ToList();
        Assert.Equal(3, items.Count);
        Assert.Contains(warnings, w => w.Contains("Some volumes", StringComparison.Ordinal));
        var subset = items.Where(i => MemberPath(i) != "exe/test.exe").Select(i => (Item: i, Relative: "frozen " + MemberPath(i))).ToList();
        foreach (bool narrow in new[] { false, true })
        foreach ((long? min, long? max) in new (long?, long?)[] { (null, null), (100, null), (null, 1) })
        {
            var query = new SearchQuery { Roots = [_dir.Path], Recursive = false, Names = Mask.Parse("*"), IncludeDirectories = false,
                Archives = narrow ? null : members, ResultArchives = members, WithinResults = narrow ? subset : null, MinSize = min, MaxSize = max };
            var results = new ResultSet("owned", "owned", "incomplete numbered RAR control");
            var session = new SearchSession(query, results);
            session.Run(TestContext.Current.CancellationToken);
            Assert.True(session.Finished);
            Assert.Contains(session.Log, e => e.Kind == SearchLogKind.Warning && e.Detail!.ToString().Contains("Some volumes", StringComparison.Ordinal));
            Assert.Contains(results.Issues, w => w.Contains("Some volumes", StringComparison.Ordinal));
            var eligible = narrow ? subset.Select(i => i.Item) : items;
            var expected = eligible.Where(i => (min is null || i.Size >= min) && (max is null || i.Size <= max)).Select(MemberPath).Order();
            var actual = results.Snapshot().Where(r => r.Item.Parent.Container?.Path == archive).ToList();
            Assert.Equal(expected, actual.Select(r => MemberPath(r.Item)).Order());
            if (narrow) Assert.All(actual, r => Assert.Equal(subset.Single(s => s.Item.Equals(r.Item)).Relative, r.Relative));
        }
        Assert.False(Directory.Exists(_scratch));
        foreach (var item in items)
        {
            if (MemberPath(item) != "jpg/test.jpg") CheckContent(item);
            else Assert.Throws<InvalidDataException>(() => CheckContent(item));
        }
        CheckInputs(before);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(1)]
    [InlineData(0)]
    public void Missing_last_first_or_all_later_parts_retain_an_explicit_warning_or_refusal(int missing)
    {
        string archive = missing == 0 ? Fixture(1, 2, 3, 4, 5, 6) : Fixture(missing == 1 ? 3 : 1, missing);
        var before = InputHashes();
        var warnings = new List<string>();
        var error = Record.Exception(() => new ProviderArchiveMembers(_providers).List(archive, text => warnings.Add(text.ToString()), TestContext.Current.CancellationToken).ToList());
        Assert.True(error is InvalidDataException || warnings.Any(w => w.Contains("damaged", StringComparison.Ordinal) || w.Contains("Some volumes", StringComparison.Ordinal)));
        CheckInputs(before);
    }
}
