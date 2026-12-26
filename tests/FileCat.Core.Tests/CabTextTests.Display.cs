using System.Globalization;
using System.Text;
using FileCat.Archives.Cab;
using FileCat.Core.Jobs;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Core.Tests;

/// <summary>
/// The WP-R1 rows of <c>CabTextTests</c> (TESTS.md §2.3) about names and numbers as the reader and the Test job show
/// them, each expected text filled from UI_TEXT.md through <see cref="CabUiText"/>.
/// </summary>
public sealed partial class CabTextTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_name_is_shortened_in_the_middle_to_80_characters()
    {
        // WP-R4: CAB-N-08 names the earliest cabinet of the set. A name of 80 units is shown whole; a longer one keeps
        // its first 39 and last 40 units around U+2026 (UI_TEXT.md §1, C-UI-NAME).
        foreach (int length in new[] { 80, 81, 200 })
        {
            string prefix = Letters(length - ".1.cab".Length);
            string first = prefix + ".1.cab", later = prefix + ".2.cab";
            Assert.Equal(length, first.Length);
            byte[][] parts = CabFixtures.SetTwo(1, prefix);
            using var reader = CabReader.Open(Path.Combine("set", later), new NamedCabinets((first, parts[0]), (later, parts[1])), Ct);
            Assert.Empty(reader.List(_ => Assert.Fail("Unexpected warning."), Ct));
            string shown = length <= 80 ? first : first[..39] + "…" + first[^40..];
            Assert.Equal(Math.Min(length, 80), shown.Length);
            Assert.Equal(CabUiText.Fill("CAB-N-08", [new("name", shown)]), Assert.Single(reader.Notes));
        }

        // WP-R5: U+0001 at both retained edges of a long member name. Escaped, the name has 112 units: the first 39 are
        // the six visible characters of the escape and 33 letters, the last 40 are 34 letters and the escape again.
        string body = Letters(100);
        string raw = (char)1 + body + (char)1;
        string escape = (char)92 + "u0001";
        string name = escape + body[..33] + "…" + body[^34..] + escape;
        Assert.Equal(80, name.Length);
        byte[] cabinet = new CabTestBuilder().AddFolder(0, Block.Stored([7]).Checksum(1))
            .AddFile(new CabTestBuilder.Entry([1, .. Encoding.ASCII.GetBytes(body), 1], 0, 0, 1)).Build();
        using var fixture = new CabProviderFixture(cabinet);
        var job = await CabTestJobs.Run(fixture, fixture.Path);
        var issue = Assert.Single(job.Issues, issue => issue.Severity == IssueSeverity.Error);
        // The actual issue: CAB-T-03 with the shortened, escaped name and the reading error of its block.
        string line = CabUiText.Fill("CAB-T-03",
            [new("name", name), new("detail", CabUiText.Fill("CAB-E-DATA", [new("block", 1), new("folder", 1)]))]);
        Assert.Equal(line, issue.Message);
        // The text spoken for the selected issue holds the same line and never the control character.
        Assert.Contains(line, issue.AccessibleSummary, StringComparison.Ordinal);
        Assert.DoesNotContain((char)1, issue.AccessibleSummary);
        // The member used for identity keeps the stored name, neither escaped nor shortened.
        Assert.Equal(raw, issue.ArchiveMemberPath);
        Assert.Equal(fixture.Path, issue.Path);
    }

    [Fact]
    public void Numbers_are_grouped_by_the_regional_format_and_count_from_1()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            // B0 with the checksum of its first block changed: data block 1 in CAB folder 1.
            byte[] first = CabFixtures.B0().Build();
            first[CabTestParser.Parse(first).Folders[0].Blocks[0].Start] ^= 1;
            Assert.Equal(CabUiText.Fill("CAB-E-DATA", [new("block", 1), new("folder", 1)]), ReadError(first));

            // 65,535 blocks of one byte, the last with a changed checksum: its number has the thousands separator of the
            // regional format, which is not that of the text's language.
            byte[] many = new CabTestBuilder()
                .AddFolder(0, Enumerable.Range(0, 65535).Select(i => Block.Stored([(byte)i])).ToArray())
                .AddFile("blocks.bin", 0, 0, 65535).Build();
            many[CabTestParser.Parse(many).Folders[0].Blocks[^1].Start] ^= 1;
            string message = ReadError(many);
            Assert.Equal(CabUiText.Fill("CAB-E-DATA", [new("block", 65535), new("folder", 1)]), message);
            Assert.Contains("data block 65.535 in CAB folder 1 ", message, StringComparison.Ordinal);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    /// <summary>The message with which reading the cabinet's first file fails.</summary>
    private static string ReadError(byte[] cabinet)
    {
        using var reader = CabReader.Open("numbers.cab", new CabMemoryFiles(cabinet), Ct);
        Assert.NotEmpty(reader.List(_ => Assert.Fail("Unexpected warning."), Ct));
        return Assert.Throws<InvalidDataException>(() =>
        {
            using var content = reader.Open(0, Ct);
            content.CopyTo(Stream.Null);
        }).Message;
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(i => (char)('a' + i % 26)));

    /// <summary>Cabinets of one directory, in memory, under their exact names.</summary>
    private sealed class NamedCabinets(params (string Name, byte[] Bytes)[] cabinets) : ICabFileAccess
    {
        private readonly Dictionary<string, byte[]> files = cabinets.ToDictionary(item => item.Name, item => item.Bytes, StringComparer.Ordinal);

        public Stream OpenRead(string path, bool followFinalLink) => files.TryGetValue(Path.GetFileName(path), out byte[]? bytes)
            ? new MemoryStream(bytes, writable: false) : throw new IOException("No such cabinet.");

        public IReadOnlyList<string> ListNames(string directory) => files.Keys.ToArray();

        public CabLeafState ObserveLeaf(string leaf) => files.TryGetValue(leaf, out byte[]? bytes)
            ? new(leaf, true, leaf, bytes.Length, "1") : new(null, false, null, 0, null);
    }
}
