using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class CabInteropReadTests
{
    [Fact]
    public void Corpus_R_holds_every_variant_gate_G_READ_names()
    {
        using var work = new TempDir();
        var cases = CabReadCorpus.Cases(CabFixtures.FixtureDirectory, work.Path).ToArray();
        string[] singles = ["Stored", "Mszip", "Lzx15", "Lzx16", "Lzx17", "Lzx18", "Lzx19", "Lzx20", "Lzx21",
            "Names", "Names1252", "EmptyFolder", "OnlyEmpty", "Reserve"];
        for (int index = 0; index < singles.Length; index++)
        {
            var entry = Assert.Single(cases, test => test.Id == $"R-{index + 1:00}");
            Assert.Equal($"FileCat.Cab.{singles[index]}.cab", Path.GetFileName(entry.Path));
        }
        foreach (string set in new[] { "Stored", "Mszip", "Lzx" })
            Assert.Contains(cases, test => test.Id is "R-15" or "R-16" or "R-17" &&
                Path.GetFileName(test.Path) == $"FileCat.CabSet.{set}.1.cab");
        Assert.Equal(new[] { "B0", "B1", "zero-csum", "zero-csum-2", "csum-computes-zero", "bad-csum-2", "mszip-bad-2", "lzx-bad-2",
            "stored-4-bad-2", "stored-4-zero-2", "table-cut", "name-256", "name-empty", "empty36", "isc",
            "bad-utf8", "control-names", "notes-all", "unsafe-names", "slash", "overlap-gap-overlap", "overlap-gap-gap",
            "overlap-gap-unknown-bits", "trailing-16", "cbcabinet-100", "cbcabinet--100", "cbcabinet--2147483648",
            "short-frames", "mszip-trailing", "oversized-mszip", "oversized-lzx", "lzx-odd-at-frame-end-sound",
            "lzx-odd-at-frame-end-early", "lzx-odd-at-frame-end-none", "block-40000", "block-zero",
            "reserve-garbage", "reserve-garbage-bad-csum", "cache-short", "cache-short-bad", "cache-claim",
            "single-file-folders-plain", "single-file-folders-zero-length", "single-file-folders-large-length",
            "single-file-folders-reserve", "cache-reverse", "cache-over", "cache-at", "cache-over-bad",
            "damaged-250", "run-overlap", "run-past-end", "run-overlap-reserved", "run-past-end-reserved",
            "run-shared", "method-4", "method-15",
            "lzx-w14", "lzx-w22", "range-past", "folder-index", "marker-no-flag", "quantum-q",
            "set-two-stored.1", "set-two-stored.2", "set-two-mszip.1", "set-two-mszip.2",
            "set-two-lzx.1", "set-two-lzx.2", "set-split-zero.1", "set-split-zero.2",
            "set-split-bad.1", "set-split-bad.2", "set-other-method.1", "set-other-method.2",
            "set-other-entry-name.1", "set-other-entry-name.2", "set-other-entry-size.1", "set-other-entry-size.2",
            "set-other-entry-offset.1", "set-other-entry-offset.2", "set-other-entry-date.1", "set-other-entry-date.2",
            "set-other-entry-time.1", "set-other-entry-time.2", "set-other-entry-attributes.1",
            "set-other-entry-attributes.2", "set-order.1", "set-order.2", "set-count.1", "set-count.2",
            "set-three.1", "set-three.2", "set-three.3", "set-other-id.1", "set-skip-index.1",
            "set-no-flag.1", "set-not-cabinet.1", "x", "y", "a", "b", "set-1025.1",
            "set-join-big.1", "set-join-big.2", "set-oversized-mszip-fragments.1",
            "set-oversized-mszip-fragments.2", "set-oversized-mszip-fragments.3", "set-notes.1", "set-notes.2",
            "set-many-blocks.1", "set-many-blocks.2", "set-length.1", "set-length.2" },
            cases.Where(test => test.Id == "R-19" &&
                !test.Path.Contains($"{Path.DirectorySeparatorChar}CabFragments{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                !Path.GetFileName(Path.GetDirectoryName(test.Path)!).StartsWith("set-fragments-", StringComparison.Ordinal) &&
                !Path.GetFileName(Path.GetDirectoryName(test.Path)!).StartsWith("set-names-", StringComparison.Ordinal))
                .Select(test => Path.GetFileNameWithoutExtension(test.Path)).ToArray());
        Assert.Equal(new[] { "Stored", "Mszip", "Lzx" }.SelectMany(method => Enumerable.Range(1, 5)
                .Select(index => Path.Combine("CabFragments", method, $"p{index}.cab"))),
            cases.Where(test => test.Id == "R-19" &&
                    test.Path.Contains($"{Path.DirectorySeparatorChar}CabFragments{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .Select(test => Path.GetRelativePath(CabFixtures.FixtureDirectory, test.Path)));
        Assert.Equal(new[] { "stored", "mszip", "lzx" }.SelectMany(method =>
                new[] { "zero", "bad", "missing" }.SelectMany(variant =>
                    Enumerable.Range(1, variant == "missing" ? 1 : 5)
                        .Select(index => $"set-fragments-{method}-{variant}/p{index}.cab"))),
            cases.Where(test => test.Id == "R-19" &&
                    Path.GetFileName(Path.GetDirectoryName(test.Path)!).StartsWith("set-fragments-", StringComparison.Ordinal))
                .Select(test => $"{Path.GetFileName(Path.GetDirectoryName(test.Path)!)}/{Path.GetFileName(test.Path)}"));
        string[] unsafeTokens = ["parent", "sub-backslash", "sub-slash", "drive", "stream", "dot", "dotdot",
            "device", "trailing-dot", "trailing-space", "byte-01", "byte-7f", "byte-81", "byte-8d",
            "byte-8f", "byte-90", "byte-9d"];
        Assert.Equal(new[] { "next", "previous" }.SelectMany(direction => unsafeTokens.Select(token =>
                $"set-names-{direction}-{token}")),
            cases.Where(test => test.Id == "R-19" &&
                Path.GetFileName(Path.GetDirectoryName(test.Path)!).StartsWith("set-names-", StringComparison.Ordinal))
                .Select(test => Path.GetFileName(Path.GetDirectoryName(test.Path)!)));
        Assert.Contains(cases, test => test.Id == "R-20" && Path.GetFileName(test.Path) == "structural.cab");
    }

    [Fact]
    public void Every_cabinet_of_corpus_R_reads_to_its_recorded_bytes()
    {
        using var work = new TempDir();
        var ct = TestContext.Current.CancellationToken;
        foreach (var test in CabReadCorpus.Cases(CabFixtures.FixtureDirectory, work.Path))
        {
            var result = CabReadCorpus.Read(test, work.Path, ct);
            Assert.True(result.Result == "passed", $"{test.Id} {test.Path}\nExpected: {string.Join(", ", test.Members)}\nRead: {string.Join(", ", result.Members.AsEnumerable())}\nOpen error: {result.OpenError}\nNotes: {string.Join(" ", result.Notes)}\nWarnings: {string.Join(" ", result.Warnings)}");
        }
    }
}
