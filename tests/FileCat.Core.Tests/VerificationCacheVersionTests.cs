using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Verification;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>
/// The cache of verification results holds texts in the form that another language reads, under keys of version 7. The files
/// of FileCat 1.2.0 hold finished English under version 6; neither program shows what the other wrote (rule R4 of the
/// plan's §4.12.2), and a result that is not found is computed again.
/// </summary>
public sealed class VerificationCacheVersionTests : IDisposable
{
    private const string Path1 = @"C:\Work\a.txt";
    private const long Size = 1024, Modified = 638700000000000000;
    private static readonly (string Name, long Size, long Modified)[] s_sidecars = [("a.txt.sha256", 74, Modified)];
    private static readonly string s_records = Path.Combine(AppContext.BaseDirectory, "Baseline", "records");

    private readonly TempDir _root = new();
    private readonly IDisposable _ordinary = ProcessAuthorityScopes.Ordinary();
    private readonly string _file;

    static VerificationCacheVersionTests() => Loc.AddCatalogsForTest(CoreCatalog.Table);

    public VerificationCacheVersionTests() => _file = Path.Combine(_root.Path, "verification-cache.jsonl");

    public void Dispose()
    {
        _ordinary.Dispose();
        _root.Dispose();
    }

    private static string BaselineKey => FileCat.Tests.Baseline.VerificationCache.KeyOf(Path1, Size, Modified, s_sidecars);

    private static string Key => VerificationCache.KeyOf(Path1, Size, Modified, s_sidecars);

    private static VerificationResult Result => new(VerificationState.Matches, VerificationMsg.AlgorithmMatchesNameLineLineText("SHA-256", "a.txt.sha256", 1),
        [VerificationMsg.AlgorithmMatchesNameLineLineText("SHA-256", "a.txt.sha256", 1)]) { CheckedUtc = new DateTime(2026, 12, 23, 20, 0, 0, DateTimeKind.Utc) };

    [Fact]
    public void Version_6_entries_are_not_used()
    {
        File.Copy(Path.Combine(s_records, "verification-cache.jsonl"), _file);

        Assert.Null(new VerificationCache(_file).Get(Key));
        // The frozen copy computes the key that FileCat 1.2.0 wrote.
        Assert.Equal(File.ReadAllText(Path.Combine(s_records, "verification-key.txt")).TrimEnd('\n'), BaselineKey);
    }

    [Fact]
    public void Baseline_key_does_not_find_a_new_entry()
    {
        var cache = new VerificationCache(_file);
        cache.Put(Key, Result);

        Assert.NotNull(cache.Get(Key));
        Assert.Null(cache.Get(BaselineKey));
        var entry = Assert.Single(File.ReadAllLines(_file), line => line.Length != 0);
        Assert.Equal(Key, (string?)System.Text.Json.Nodes.JsonNode.Parse(entry)!["Key"]);
        Assert.NotEqual(Key, BaselineKey);
    }

    [Fact]
    public void Cached_text_renders_in_the_current_language()
    {
        const string English = "SHA-256 matches a.txt.sha256, line 1.";
        string shown;
        using (Loc.UseForTest("qps-ploc"))
        {
            new VerificationCache(_file).Put(Key, Result);
            shown = Result.Text.ToString();
            Assert.Equal(shown, new VerificationCache(_file).Get(Key)!.Text.ToString());
        }
        Assert.NotEqual(English, shown);
        using (Loc.UseForTest("en"))
        {
            var read = new VerificationCache(_file).Get(Key)!;
            Assert.Equal(English, read.Text.ToString());
            Assert.Equal(English, Assert.Single(read.Details).ToString());
        }
        using (Loc.UseForTest("qps-plocm"))
        {
            string mirrored = new VerificationCache(_file).Get(Key)!.Text.ToString();
            Assert.Equal(Result.Text.ToString(), mirrored);
            Assert.NotEqual(shown, mirrored);
        }
    }
}
