using System.Globalization;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Diagnostics;
using FileCat.Tests;
using static FileCat.Tests.ProcessAuthorityScopes;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Core.Tests;

/// <summary>
/// TESTS.md §5.5: the operation refusals of the planner, and the order of plan §4.5 in which it reports them. Every
/// refusal is checked by <see cref="Refuses"/>. Texts are the complete strings of UI_TEXT.md §2.2, filled through
/// <see cref="CabUiText"/>; a <c>{size}</c> is written as UI_TEXT.md §1 words it, a <c>{name}</c> as
/// <see cref="Shown"/> shortens it.
/// </summary>
public sealed partial class ArchiveCabTransformPlanTests
{
    private const long MaxFolder = CabFormat.MaxFolderBytes, OverFolder = CabFormat.MaxFolderBytes + 1L;

    /// <summary>
    /// One refused planning request with the checks of TESTS.md §5.5: the reason; the complete text as
    /// <see cref="ArchiveWriteMessages.Attached"/>; the text ID under <see cref="CabTexts.RefusalIdKey"/>; and no log
    /// line, because the worker runs the planner too and only the parent logs a refusal (plan §4.5). The planner runs in
    /// the test process and has no means to start a worker, so a refusal it throws comes before any worker.
    /// </summary>
    private static ArchiveWriteException Refuses(string id, ArchiveWriteReason reason, string text, Func<ArchiveCabTransformPlan> plan)
    {
        var error = WithoutLogLine(() => Assert.Throws<ArchiveWriteException>(() => plan()));
        Assert.Equal(reason, error.Reason);
        Assert.Equal(id, error.Data[CabTexts.RefusalIdKey]);
        Assert.Equal(text, ArchiveWriteMessages.Attached(error));
        return error;
    }

    /// <summary>
    /// Runs <paramref name="call"/> with the process-wide log in an empty folder and a probe line written first, then
    /// requires the probe to be the log's only line: the log was live and the call wrote nothing. The class runs in the
    /// collection whose cases run on their own, so no other test writes meanwhile.
    /// </summary>
    private static T WithoutLogLine<T>(Func<T> call)
    {
        const string Probe = "CAB planner log probe";
        using var log = new TempDir();
        string file;
        T result;
        using (Ordinary()) AppLog.Initialize(log.Path);
        try
        {
            file = AppLog.CurrentLogFile;
            AppLog.Info(Probe);
            result = call();
        }
        finally
        {
            using (ElevatedOrRoot(assumed: true)) AppLog.Initialize(log.Path);
        }
        Assert.StartsWith(log.Path, file, StringComparison.Ordinal);
        string line = Assert.Single(File.ReadAllLines(file));
        Assert.EndsWith(Probe, line, StringComparison.Ordinal);
        return result;
    }

    private static string Text(string id, params (string Name, object Value)[] values) => values.Length == 0
        ? CabUiText.Text(id)
        : CabUiText.Fill(id, values.Select(value => KeyValuePair.Create(value.Name, value.Value)));

    /// <summary>
    /// A name as a CAB text shows it (UI_TEXT.md §1, C-UI-NAME): up to 80 displayed units unchanged, else its first 39
    /// and its last 40 units around U+2026. Each character of the names used here is one unit that needs no escape.
    /// </summary>
    private static string Shown(string name)
    {
        Assert.All(name, c => Assert.True(c is (>= ' ' and <= '~') or 'é', "A name of these tests needs no escape."));
        return name.Length <= 80 ? name : name[..39] + (char)0x2026 + name[^40..];
    }

    private static string TooLong(string name, int bytes) => Text("CAB-OP-02", ("name", Shown(name)), ("count", bytes));
    private static string TooLarge(string name) => Text("CAB-OP-03", ("name", Shown(name)));
    private static string FolderTooLarge(string name) => Text("CAB-OP-11", ("name", Shown(name)));
    private static string WorstCase(string size) => Text("CAB-OP-04", ("size", size));

    /// <summary>The processor allowance of plan §7.2 for a plan: 30 + 2 × MiB read + ExtraCpu + 0.005 × (members + edits).</summary>
    private static double ProcessorSeconds(ArchiveCabTransformPlan plan) =>
        30 + 2d * ((plan.Source?.SourceLength ?? 0) + plan.Inputs.Values.Sum(input => input.Length)) / (1 << 20) +
        plan.ExtraCpu.TotalSeconds + 0.005 * (plan.Expected.Members.Count + plan.Edits.Count);

    [Fact]
    public void More_than_65535_files_are_refused()
    {
        var inputs = Enumerable.Range(1, 65536).Select(id => Declared(id, 1)).ToArray();
        var additions = Enumerable.Range(1, 65536).Select(id => Add(FormattableString.Invariant($"f{id:D5}"), id)).ToArray();
        var planned = Plan(null, inputs[..65535], [], additions[..65535], Stored);
        Assert.Equal(65535, planned.Expected.Members.Count);
        Assert.Equal(65535, planned.Entries.Count);
        Refuses("CAB-OP-01", ArchiveWriteReason.InvalidRequest, Text("CAB-OP-01", ("count", 65536)), () =>
            Plan(null, inputs, [], additions, Stored));

        // One addition to B:files-65535; with one of its files deleted the addition fits.
        var full = Source(CabFixtures.Files65535().Build());
        Assert.Equal(65535, full.Manifest.Members.Count);
        Refuses("CAB-OP-01", ArchiveWriteReason.InvalidRequest, Text("CAB-OP-01", ("count", 65536)), () =>
            Plan(full, [Declared(1, 1)], [], [Add("added.bin", 1)]));
        Assert.Equal(65535, Plan(full, [Declared(1, 1)], [Delete(full, "00000.txt")], [Add("added.bin", 1)]).Expected.Members.Count);
    }

    [Fact]
    public void A_new_name_longer_than_255_bytes_is_refused()
    {
        string ascii256 = new('n', 256), e128 = string.Concat(Enumerable.Repeat("é", 128));
        string ascii255 = new('n', 255), e127x = string.Concat(Enumerable.Repeat("é", 127)) + "x";
        var b1 = Source(CabFixtures.B1().Build());

        // Additions and renames to 256 bytes are refused, with the new name and its 256 bytes.
        foreach (string name in new[] { ascii256, e128 })
        {
            Refuses("CAB-OP-02", ArchiveWriteReason.InvalidRequest, TooLong(name, 256), () =>
                Plan(null, [Declared(1, 1)], [], [Add(name, 1)], Stored));
            Refuses("CAB-OP-02", ArchiveWriteReason.InvalidRequest, TooLong(name, 256), () =>
                Plan(b1, [Declared(1, 1)], [], [Add(name, 1)]));
            Refuses("CAB-OP-02", ArchiveWriteReason.InvalidRequest, TooLong(name, 256), () =>
                Plan(b1, [], [Rename(b1, "s/one.txt", name)], []));
        }
        // 255 bytes are planned.
        foreach (string name in new[] { ascii255, e127x })
        {
            Assert.Equal(255, Entry(Plan(null, [Declared(1, 1)], [], [Add(name, 1)], Stored), name).NameBytes.Length);
            Assert.Equal(255, Entry(Plan(b1, [], [Rename(b1, "s/one.txt", name)], []), name).NameBytes.Length);
        }

        // Two additions of 256 and 300 bytes: the text names the one that comes first among the output's file entries.
        string a300 = new('a', 300), z256 = new('z', 256), a256 = new('a', 256), z300 = new('z', 300);
        Refuses("CAB-OP-02", ArchiveWriteReason.InvalidRequest, TooLong(a300, 300), () =>
            Plan(null, [Declared(1, 1), Declared(2, 1)], [], [Add(z256, 1), Add(a300, 2)], Stored));
        Refuses("CAB-OP-02", ArchiveWriteReason.InvalidRequest, TooLong(a256, 256), () =>
            Plan(null, [Declared(1, 1), Declared(2, 1)], [], [Add(z300, 1), Add(a256, 2)], Stored));

        // A directory rename that makes one descendant 256 bytes long is refused as a whole, with that descendant.
        string leaf = new string('x', 249) + ".txt";
        var tree = Source(new CabTestBuilder().AddFolder(0, Block.Stored([1, 2]))
            .AddFile(@"d\a.txt", 0, 0, 1).AddFile(@"d\" + leaf, 0, 1, 1).Build());
        Assert.Equal(255, 2 + leaf.Length);
        Refuses("CAB-OP-02", ArchiveWriteReason.InvalidRequest, TooLong("dd/" + leaf, 256), () =>
            Plan(tree, [], [Rename(tree, "d/a.txt", "dd/a.txt"), Rename(tree, "d/" + leaf, "dd/" + leaf)], []));
        Assert.Equal(["e/a.txt", "e/" + leaf], Plan(tree, [], [Rename(tree, "d/a.txt", "e/a.txt"),
            Rename(tree, "d/" + leaf, "e/" + leaf)], []).Expected.Members.Select(member => member.Name));
    }

    [Fact]
    public void An_input_larger_than_a_CAB_folder_is_refused()
    {
        var b1 = Source(CabFixtures.B1().Build());
        // An input of 0x7FFF8001 bytes as an addition, in a creation and in a change, and as a replacement: {name} is the
        // name the file would get in the cabinet.
        Refuses("CAB-OP-03", ArchiveWriteReason.InvalidRequest, TooLarge("large.bin"), () =>
            Plan(null, [Declared(1, OverFolder)], [], [Add("large.bin", 1)], Stored));
        Refuses("CAB-OP-03", ArchiveWriteReason.InvalidRequest, TooLarge("big/large.bin"), () =>
            Plan(b1, [Declared(1, OverFolder)], [], [Add("big/large.bin", 1)]));
        Refuses("CAB-OP-03", ArchiveWriteReason.InvalidRequest, TooLarge("s/one.txt"), () =>
            Plan(b1, [Declared(1, OverFolder)], [Replace(b1, "s/one.txt", 1)], []));
        // 0x7FFF8000 bytes pass this limit, and the later rules decide: the worst case of a CAB folder that size passes
        // the format's limit (2,147,450,880 bytes are 2.0 GB), and in B1 the replacement makes CAB folder 2 too large.
        Refuses("CAB-OP-04", ArchiveWriteReason.InvalidRequest, WorstCase("2.0 GB"), () =>
            Plan(null, [Declared(1, MaxFolder)], [], [Add("large.bin", 1)], Stored));
        Refuses("CAB-OP-11", ArchiveWriteReason.InvalidRequest, FolderTooLarge("s/one.txt"), () =>
            Plan(b1, [Declared(1, MaxFolder)], [Replace(b1, "s/one.txt", 1)], []));
    }

    [Fact]
    public void A_replacement_that_makes_a_CAB_folder_too_large_is_refused()
    {
        var b1 = Source(CabFixtures.B1().Build());
        Refuses("CAB-OP-11", ArchiveWriteReason.InvalidRequest, FolderTooLarge("s/one.txt"), () =>
            Plan(b1, [Declared(1, MaxFolder)], [Replace(b1, "s/one.txt", 1)], []));
        // Both files of that CAB folder replaced, the later one requested first: the text names s/one.txt, the first
        // replaced file of the CAB folder in the output's order.
        Refuses("CAB-OP-11", ArchiveWriteReason.InvalidRequest, FolderTooLarge("s/one.txt"), () =>
            Plan(b1, [Declared(1, MaxFolder), Declared(2, MaxFolder)], [Replace(b1, "s/two.txt", 2), Replace(b1, "s/one.txt", 1)], []));
        Refuses("CAB-OP-11", ArchiveWriteReason.InvalidRequest, FolderTooLarge("s/two.txt"), () =>
            Plan(b1, [Declared(1, MaxFolder)], [Replace(b1, "s/two.txt", 1)], []));
    }

    [Fact]
    public void More_than_1024_CAB_folders_are_refused()
    {
        var folders = Source(CabFixtures.Folders1024().Build());
        Assert.Equal(1024, folders.FolderWitnesses!.Count);
        Refuses("CAB-OP-05", ArchiveWriteReason.InvalidRequest, Text("CAB-OP-05"), () =>
            Plan(folders, [Declared(1, 1)], [], [Add("new.bin", 1)]));

        // An empty file is attached to the last CAB folder by rule 7, and a CAB folder the change empties makes room.
        var empty = Plan(folders, [Declared(1, 0)], [], [Add("empty.txt", 1)]);
        Assert.Equal(1024, empty.Folders.Count);
        Assert.All(empty.Folders, folder => Assert.True(folder.Raw));
        Assert.Equal(["f1023", "empty.txt"], Names(empty, 1023));
        Assert.Equal([0u, 1u], Offsets(empty, 1023));
        var exchanged = Plan(folders, [Declared(1, 1)], [Delete(folders, "f0001")], [Add("new.bin", 1)]);
        Assert.Equal(1024, exchanged.Folders.Count);
        Assert.Equal(-1, exchanged.Folders[^1].SourceFolder);
    }

    [Fact]
    public void A_cabinet_whose_worst_case_passes_the_format_limit_is_refused()
    {
        var mszip = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, 0, 2);
        var lzx = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2);
        int[] none = [], lzxEmpties = Enumerable.Repeat(255, 78).ToArray();
        // The limits table: name lengths of the input with data and of the empty ones, the bytes of header and tables,
        // the planned length and its blocks of the largest written size, the bound where the table states it, the
        // refused length and its {size}: the sum of the inputs' lengths in the application's size wording.
        var rows = new (ArchiveWriteProfile Profile, int DataName, int[] EmptyNames, int Tables, long Planned, int Blocks,
            int BlockBytes, long? Bound, long Refused, string Size)[]
        {
            (Stored, 1, none, 62, 2146959360, 65520, 32776, 2147483582, 2146959361, "2.0 GB"),
            (Stored, 66, none, 127, 2146959360, 65520, 32776, 2147483647, 2146959361, "2.0 GB"),
            (Stored, 67, none, 128, 2146926592, 65519, 32776, 2147450872, 2146926593, "2.0 GB"),
            (mszip, 1, none, 62, 2146500608, 65506, 32783, 2147483260, 2146500609, "2.0 GB"),
            (mszip, 186, [185], 449, 2146500608, 65506, 32783, 2147483647, 2146500609, "2.0 GB"),
            (mszip, 186, [186], 450, 2146467840, 65505, 32783, null, 2146467841, "2.0 GB"),
            (lzx, 1, none, 62, 1908441088, 58241, 36872, 2147462214, 1908441089, "1.78 GB"),
            (lzx, 218, lzxEmpties, 21495, 1908441088, 58241, 36872, 2147483647, 1908441089, "1.78 GB"),
            (lzx, 219, lzxEmpties, 21496, 1908408320, 58240, 36872, null, 1908408321, "1.78 GB"),
        };
        foreach (var row in rows)
        {
            string[] emptyNames = row.EmptyNames.Select((length, i) =>
                i.ToString("D2", CultureInfo.InvariantCulture) + new string('e', length - 2)).ToArray();
            Assert.Equal(row.Tables, 36 + 8 + 17 + row.DataName + emptyNames.Sum(name => 17 + name.Length));
            ArchiveCabTransformPlan Packed(long length) => Plan(null,
                [Declared(1, length), .. emptyNames.Select((_, i) => Declared(i + 2, 0))], [],
                [Add(new string('a', row.DataName), 1), .. emptyNames.Select((name, i) => Add(name, i + 2))], row.Profile);

            var planned = Packed(row.Planned);
            Assert.Equal(row.Blocks, (row.Planned + 32767) / 32768);
            Assert.Equal(row.Tables + (long)row.Blocks * row.BlockBytes, ArchiveCabTransformPlan.OutputBound(planned));
            if (row.Bound is { } bound) Assert.Equal(bound, ArchiveCabTransformPlan.OutputBound(planned));
            Assert.True(ProcessorSeconds(planned) < 7200);
            Refuses("CAB-OP-04", ArchiveWriteReason.InvalidRequest, WorstCase(row.Size), () => Packed(row.Refused));
        }
        // The LZX level 2 row of one input: its processor sum is under 5,500 seconds.
        Assert.True(ProcessorSeconds(Plan(null, [Declared(1, 1908441088)], [], [Add("a", 1)], lzx)) < 5500);

        // Two stored inputs of 0x40000000 bytes, whose sum is above 0x7FFF8000: 2,147,483,648 bytes are 2.0 GB.
        Refuses("CAB-OP-04", ArchiveWriteReason.InvalidRequest, WorstCase("2.0 GB"), () =>
            Plan(null, [Declared(1, 0x40000000), Declared(2, 0x40000000)], [], [Add("a", 1), Add("b", 2)], Stored));

        // A Forged stored source of 1,500 MiB in one CAB folder (48,000 blocks, 1,573,248,000 run bytes) with 600 MiB
        // added: all data the result would hold is 2,100 MiB, 2.05 GB.
        const long existing = 1500L << 20, added = 600L << 20;
        var source = CabPlanFixtures.Forged(1_573_248_068, new CabPlanFixtures.Folder(0, (uint)existing, 1_573_248_000, 0,
            new CabPlanFixtures.File("big.bin", existing)));
        Assert.Equal(48000, FeatureFolders(source.Manifest)[0].Blocks);
        Refuses("CAB-OP-04", ArchiveWriteReason.InvalidRequest, WorstCase("2.05 GB"), () =>
            Plan(source, [Declared(1, added)], [], [Add("added.bin", 1)]));
    }

    [Fact]
    public void Reserves_in_CAB_folders_or_blocks_allow_only_what_keeps_every_CAB_folder()
    {
        string refusal = Text("CAB-OP-06");
        var reserve = Committed("FileCat.Cab.Reserve.cab");
        var reserveHeader = Plan(reserve, [], [], []).Header;
        Assert.Equal(((ushort)0x0004, (ushort)40, (byte)3, (byte)5, Hash(new byte[40])), (reserveHeader.Flags,
            reserveHeader.CbCFHeader, reserveHeader.CbCFFolder, reserveHeader.CbCFData, reserveHeader.HeaderReserveSha256));
        void Refused(ArchiveAssessment source, ArchiveTransformInput[] inputs, ArchiveTransformEdit[] edits,
            ArchiveTransformAddition[] additions) => Refuses("CAB-OP-06", ArchiveWriteReason.UnsupportedFeature, refusal,
                () => Plan(source, inputs, edits, additions));
        void KeepsEveryFolder(ArchiveAssessment source, ArchiveTransformInput[] inputs, ArchiveTransformEdit[] edits,
            ArchiveTransformAddition[] additions)
        {
            var plan = Plan(source, inputs, edits, additions);
            Assert.All(plan.Folders, folder => Assert.True(folder.Raw));
            Assert.Equal(source.FolderWitnesses!.Count, plan.Folders.Count);
            Assert.Empty(plan.EncodedFolders);
            // The writer copies each CAB folder's reserve from its source CAB folder.
            Assert.Equal(Enumerable.Range(0, plan.Folders.Count), plan.FolderEntries.Select(entry => entry.ReserveSourceFolder));
        }

        // M:Reserve: what re-encodes, removes or creates a CAB folder is refused.
        Refused(reserve, [], [Delete(reserve, "a.txt")], []);
        Refused(reserve, [], [Delete(reserve, "a.txt"), Delete(reserve, "b.txt")], []);
        Refused(reserve, [], reserve.Manifest.Members.Select(member => Delete(reserve, member.Name)).ToArray(), []);
        Refused(reserve, [Declared(1, 45)], [Replace(reserve, "one.txt", 1)], []);
        Refused(reserve, [Declared(1, 1)], [], [Add("new.bin", 1)]);
        // A rename of a file and of a directory, and the addition of an empty file, are planned. M:Reserve has no
        // directory: the directory rename is made in B1 given CAB folder and data block reserves of the same sizes.
        KeepsEveryFolder(reserve, [], [Rename(reserve, "one.txt", "uno.txt")], []);
        var tree = Source(CabFixtures.B1().Reserve(40, 3, 5).Build());
        KeepsEveryFolder(tree, [], [Rename(tree, "s/one.txt", "t/one.txt"), Rename(tree, "s/two.txt", "t/two.txt")], []);
        KeepsEveryFolder(reserve, [Declared(1, 0)], [], [Add("empty.txt", 1)]);
        Refused(tree, [], [Delete(tree, "s/one.txt")], []);

        // P:reserve-header, which reserves only header space: the same five requests are planned (B0 has no one.txt;
        // its b.txt, the small file beside a larger one, is replaced instead).
        var header = Source(CabFixtures.PlanReserveHeader().Build());
        var kept = new CabOutputHeader(0x0004, 0, 0, 40, 0, 0, Hash(CabFixtures.PlanHeaderReserve));
        foreach (var plan in new[]
        {
            Plan(header, [], [Delete(header, "a.txt")], []),
            Plan(header, [], [Delete(header, "a.txt"), Delete(header, "b.txt")], []),
            Plan(header, [], header.Manifest.Members.Select(member => Delete(header, member.Name)).ToArray(), []),
            Plan(header, [Declared(1, 45)], [Replace(header, "b.txt", 1)], []),
            Plan(header, [Declared(1, 1)], [], [Add("new.bin", 1)]),
        })
            Assert.Equal(kept, plan.Header);

        // Its place before every limit this source can reach (order table of §5.5): each request below also breaks the
        // limit named, as the same request on P:reserve-header shows where that is possible.
        string name256 = new('n', 256);
        Refused(reserve, [Declared(1, 1)], [], [Add(name256, 1)]);
        Refuses("CAB-OP-02", ArchiveWriteReason.InvalidRequest, TooLong(name256, 256), () =>
            Plan(header, [Declared(1, 1)], [], [Add(name256, 1)]));
        Refused(reserve, [Declared(1, OverFolder)], [Delete(reserve, "a.txt")], [Add("large.bin", 1)]);
        Refuses("CAB-OP-03", ArchiveWriteReason.InvalidRequest, TooLarge("large.bin"), () =>
            Plan(header, [Declared(1, OverFolder)], [Delete(header, "a.txt")], [Add("large.bin", 1)]));
        Refused(reserve, [Declared(1, MaxFolder)], [Replace(reserve, "one.txt", 1)], []);
        Refuses("CAB-OP-11", ArchiveWriteReason.InvalidRequest, FolderTooLarge("a.txt"), () =>
            Plan(header, [Declared(1, MaxFolder)], [Replace(header, "a.txt", 1)], []));
        Refused(reserve, [Declared(1, 0x40000000), Declared(2, 0x40000000)], [], [Add("x.bin", 1), Add("y.bin", 2)]);
        Refuses("CAB-OP-04", ArchiveWriteReason.InvalidRequest, WorstCase("2.0 GB"), () =>
            Plan(header, [Declared(1, 0x40000000), Declared(2, 0x40000000)], [], [Add("x.bin", 1), Add("y.bin", 2)]));
        var many = Enumerable.Range(1, 65532).Select(id => Declared(id, 1)).ToArray();
        var names = Enumerable.Range(1, 65532).Select(id => Add(FormattableString.Invariant($"f{id:D5}"), id)).ToArray();
        Assert.Equal(65536, reserve.Manifest.Members.Count + names.Length);
        Refused(reserve, many, [], names);
        // The two limits M:Reserve cannot reach, on built cabinets with CAB folder and data block reserves.
        var folders = Source(CabFixtures.Folders1024().Reserve(0, 3, 5).Build());
        Refused(folders, [Declared(1, 1)], [], [Add("new.bin", 1)]);
        CabTestBuilder Lzx() => new CabTestBuilder().AddFolder(0x1503, Block.LzxRaw(CabFixtureInputs.Lines(100)))
            .AddFile("text.txt", 0, 0, 100);
        var lzxReserve = Source(Lzx().Reserve(0, 3, 5).Build());
        Refused(lzxReserve, [Declared(1, 1195L << 20)], [], [Add("large.bin", 1)]);
        var lzxPlain = Source(Lzx().Build());
        Refuses("CAB-OP-10b", ArchiveWriteReason.BudgetExceeded, Text("CAB-OP-10b", ("size", "1.17 GB")), () =>
            Plan(lzxPlain, [Declared(1, 1195L << 20)], [], [Add("large.bin", 1)]));
    }

    [Fact]
    public void Packing_beyond_the_processing_ceiling_is_refused_before_it_starts()
    {
        var lzx = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 3);

        // One input named a: 1,195 MiB less 1,024 bytes is planned at 7,199.999 seconds; 1,195 MiB, at 7,200.005
        // seconds, is refused, with {size} the LZX bytes: 1,253,048,320 bytes are 1.17 GB.
        var planned = Plan(null, [Declared(1, 1253047296)], [], [Add("a", 1)], lzx);
        Assert.Equal(7199.999, ProcessorSeconds(planned), 3);
        Assert.Equal(1253047296, planned.Facts.LzxEncodedBytes);
        Assert.Equal(7200.005, 30 + 6 * 1195 + 0.005 * 1, 3);
        Refuses("CAB-OP-10a", ArchiveWriteReason.BudgetExceeded, Text("CAB-OP-10a", ("size", "1.17 GB")), () =>
            Plan(null, [Declared(1, 1253048320)], [], [Add("a", 1)], lzx));

        // 65,535 inputs, one with data and 65,534 empty, with names of five ASCII bytes: 1,140 MiB is planned at
        // 7,197.675 seconds; 1,141 MiB, at 7,203.675 seconds, is refused (1,196,425,216 bytes are 1.11 GB).
        var empties = Enumerable.Range(2, 65534).Select(id => Declared(id, 0)).ToArray();
        var additions = Enumerable.Range(1, 65535).Select(id => Add(FormattableString.Invariant($"{id - 1:D5}"), id)).ToArray();
        var full = Plan(null, [Declared(1, 1140L << 20), .. empties], [], additions, lzx);
        Assert.Equal(65535, full.Expected.Members.Count);
        Assert.Equal(7197.675, ProcessorSeconds(full), 3);
        Assert.Equal(7203.675, 30 + 6 * 1141 + 0.005 * 65535, 3);
        Refuses("CAB-OP-10a", ArchiveWriteReason.BudgetExceeded, Text("CAB-OP-10a", ("size", "1.11 GB")), () =>
            Plan(null, [Declared(1, 1141L << 20), .. empties], [], additions, lzx));
    }

    [Fact]
    public void A_change_beyond_the_processing_ceiling_is_refused_before_it_starts()
    {
        // A Forged source of 104,857,600 bytes whose one LZX CAB folder (window 21) holds big.bin and small.bin; the
        // request deletes small.bin, so the CAB folder is encoded again: 2 × 100 + 4 × 1,750 is above 7,170.
        static ArchiveAssessment Lzx21(long big) => CabPlanFixtures.Forged(104857600, new CabPlanFixtures.Folder(0x1503,
            checked((uint)(big + 5)), 104857506, 0, new CabPlanFixtures.File("big.bin", big), new CabPlanFixtures.File("small.bin", 5)));
        var refused = Lzx21(1750L << 20);
        Refuses("CAB-OP-10b", ArchiveWriteReason.BudgetExceeded, Text("CAB-OP-10b", ("size", "1.71 GB")), () =>
            Plan(refused, [], [Delete(refused, "small.bin")], []));
        var accepted = Lzx21(1700L << 20);
        var planned = Plan(accepted, [], [Delete(accepted, "small.bin")], []);
        Assert.Equal(1700L << 20, planned.Facts.LzxEncodedBytes);
        Assert.Equal(4 * 1700, planned.ExtraCpu.TotalSeconds);
        Assert.True(ProcessorSeconds(planned) <= 7200);

        // One input added to M:Lzx16 forms a new LZX CAB folder: 1,195 MiB is refused, {size} the new CAB folder alone
        // (1.17 GB); 1,180 MiB is planned.
        var lzx16 = Committed("FileCat.Cab.Lzx16.cab");
        Refuses("CAB-OP-10b", ArchiveWriteReason.BudgetExceeded, Text("CAB-OP-10b", ("size", "1.17 GB")), () =>
            Plan(lzx16, [Declared(1, 1195L << 20)], [], [Add("added.bin", 1)]));
        var added = Plan(lzx16, [Declared(1, 1180L << 20)], [], [Add("added.bin", 1)]);
        Assert.Equal(1180L << 20, added.Facts.LzxEncodedBytes);
        Assert.Equal("R0 R1 R2 N", Shape(added));
    }

    [Fact]
    public void Refusals_are_reported_in_the_order_07_06_01_02_03_11_05_04_10()
    {
        // CAB-OP-07 left the order with Quantum decoding (OQ-1, 1 December 2026); the rest of plan §4.5's order stands.
        // Each request breaks two rules and gets the earlier one; the request beside it breaks the later rule alone.
        var reserve = Committed("FileCat.Cab.Reserve.cab");
        var header = Source(CabFixtures.PlanReserveHeader().Build());
        var b1 = Source(CabFixtures.B1().Build());
        var folders = Source(CabFixtures.Folders1024().Build());
        string name256 = new('n', 256);
        string reserveText = Text("CAB-OP-06");

        // On M:Reserve: a file of one byte whose name has 256 bytes. CAB-OP-06 before CAB-OP-02.
        Refuses("CAB-OP-06", ArchiveWriteReason.UnsupportedFeature, reserveText, () =>
            Plan(reserve, [Declared(1, 1)], [], [Add(name256, 1)]));
        Refuses("CAB-OP-02", ArchiveWriteReason.InvalidRequest, TooLong(name256, 256), () =>
            Plan(header, [Declared(1, 1)], [], [Add(name256, 1)]));

        // On M:Reserve: delete a.txt and add an input of 0x7FFF8001 bytes. CAB-OP-06 before CAB-OP-03 and CAB-OP-04.
        Refuses("CAB-OP-06", ArchiveWriteReason.UnsupportedFeature, reserveText, () =>
            Plan(reserve, [Declared(1, OverFolder)], [Delete(reserve, "a.txt")], [Add("large.bin", 1)]));
        Refuses("CAB-OP-03", ArchiveWriteReason.InvalidRequest, TooLarge("large.bin"), () =>
            Plan(header, [Declared(1, OverFolder)], [Delete(header, "a.txt")], [Add("large.bin", 1)]));

        // A creation of 65,536 inputs, one of them with a name of 256 bytes: CAB-OP-01.
        var inputs = Enumerable.Range(1, 65536).Select(id => Declared(id, 1)).ToArray();
        var additions = Enumerable.Range(1, 65536)
            .Select(id => Add(id == 65536 ? name256 : FormattableString.Invariant($"f{id:D5}"), id)).ToArray();
        Refuses("CAB-OP-01", ArchiveWriteReason.InvalidRequest, Text("CAB-OP-01", ("count", 65536)), () =>
            Plan(null, inputs, [], additions, Stored));
        Refuses("CAB-OP-02", ArchiveWriteReason.InvalidRequest, TooLong(name256, 256), () =>
            Plan(null, inputs[1..], [], additions[1..], Stored));

        // One input of 0x7FFF8001 bytes whose name has 256 bytes: CAB-OP-02.
        Refuses("CAB-OP-02", ArchiveWriteReason.InvalidRequest, TooLong(name256, 256), () =>
            Plan(null, [Declared(1, OverFolder)], [], [Add(name256, 1)], Stored));
        Refuses("CAB-OP-03", ArchiveWriteReason.InvalidRequest, TooLarge("large.bin"), () =>
            Plan(null, [Declared(1, OverFolder)], [], [Add("large.bin", 1)], Stored));

        // Replace s/one.txt of B1 with an input of 0x7FFF8001 bytes: CAB-OP-03 (its CAB folder would grow too large too).
        Refuses("CAB-OP-03", ArchiveWriteReason.InvalidRequest, TooLarge("s/one.txt"), () =>
            Plan(b1, [Declared(1, OverFolder)], [Replace(b1, "s/one.txt", 1)], []));
        Refuses("CAB-OP-11", ArchiveWriteReason.InvalidRequest, FolderTooLarge("s/one.txt"), () =>
            Plan(b1, [Declared(1, MaxFolder)], [Replace(b1, "s/one.txt", 1)], []));

        // On P:folders-1024: replace one of the two files of CAB folder 0 with an input of 0x7FFF8000 bytes and add a
        // file of one byte: CAB-OP-11 before CAB-OP-05.
        Refuses("CAB-OP-11", ArchiveWriteReason.InvalidRequest, FolderTooLarge("a0"), () =>
            Plan(folders, [Declared(1, MaxFolder), Declared(2, 1)], [Replace(folders, "a0", 1)], [Add("new.bin", 2)]));
        Refuses("CAB-OP-05", ArchiveWriteReason.InvalidRequest, Text("CAB-OP-05"), () =>
            Plan(folders, [Declared(2, 1)], [], [Add("new.bin", 2)]));

        // On P:folders-1024: add one input of 0x7FFF8000 bytes: CAB-OP-05 before CAB-OP-04. In B1 the same addition is
        // CAB-OP-04: 180,020 + 2,147,450,880 bytes are 2.0 GB.
        Refuses("CAB-OP-05", ArchiveWriteReason.InvalidRequest, Text("CAB-OP-05"), () =>
            Plan(folders, [Declared(1, MaxFolder)], [], [Add("large.bin", 1)]));
        Refuses("CAB-OP-04", ArchiveWriteReason.InvalidRequest, WorstCase("2.0 GB"), () =>
            Plan(b1, [Declared(1, MaxFolder)], [], [Add("large.bin", 1)]));

        // A creation with ForCab(Lzx, 21, 3) of one input of 0x7FF00000 bytes: CAB-OP-04 (2,146,435,072 bytes are
        // 2.0 GB), although its processor sum, 30 + 6 × 2,047 + 0.005 seconds, is far above 7,200.
        var lzx = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 3);
        Assert.True(30 + 6 * ((double)0x7FF00000 / (1 << 20)) + 0.005 > 7200);
        Refuses("CAB-OP-04", ArchiveWriteReason.InvalidRequest, WorstCase("2.0 GB"), () =>
            Plan(null, [Declared(1, 0x7FF00000)], [], [Add("a", 1)], lzx));
        Refuses("CAB-OP-10a", ArchiveWriteReason.BudgetExceeded, Text("CAB-OP-10a", ("size", "1.17 GB")), () =>
            Plan(null, [Declared(1, 1195L << 20)], [], [Add("a", 1)], lzx));
    }
}
