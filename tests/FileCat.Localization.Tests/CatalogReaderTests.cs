extern alias tool;

using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;
using CompiledState = tool::FileCat.Core.Localization.SlotState;

namespace FileCat.Localization.Tests;

/// <summary>The reader of compiled catalogs (<c>docs/design/localization/CATALOG_FORMAT.md</c> §10), over catalogs that the tool compiled.</summary>
public sealed class CatalogReaderTests : IDisposable
{
    private const string Messages = """
        "Plain": { "text": "Nothing to show", "role": "status" },
        "Items": { "text": { "one": "{count} item", "other": "{count} items" }, "args": { "count": "count" }, "plural": "count", "role": "status" },
        "Bin": { "text": { "recycleBin": "In the Recycle Bin", "trash": "In the Trash" }, "select": "bin", "role": "status",
                 "args": { "bin": { "type": "enum", "of": "FileCat.Core.Jobs.BinKind", "members": ["recycleBin", "trash"] } } },
        "Row": { "fit": ["{name} is ready", "{name}"], "args": { "name": "name" }, "role": "status" }
        """;

    private const int MessagesAt = 40;
    private const int SlotsAt = 44;
    private const int Buffers = 10_000;
    private readonly FixtureRepository _repository = new();
    private readonly FixtureCatalogs _catalogs;

    public CatalogReaderTests()
    {
        _repository.WriteMessages(Messages);
        _catalogs = new FixtureCatalogs(_repository, translations: _ => Czech);
    }

    private static string First => $"{CompiledText.Placeholder}{CompiledText.FirstPosition}";

    public void Dispose() => _repository.Dispose();

    [Fact]
    public void Reads_a_compiled_catalog()
    {
        Assert.True(_catalogs.TryOpen("cs", _catalogs.Catalogs["cs"], out var catalog, out string? problem), problem);

        Assert.Equal(("cs", CatalogFlags.None, _catalogs.Index.Messages.Count), (catalog!.Language, catalog.Flags, catalog.Messages));
        Assert.Equal([("Nothing to show", SlotState.Missing)], Slots(catalog, "Plain"));
        Assert.Equal([($"{First} položka", SlotState.Reviewed), ($"{First} položky", SlotState.Draft), ($"{First} items", SlotState.Missing)], Slots(catalog, "Items"));
        Assert.Equal([("V Koši", SlotState.NeedsReview), ("In the Trash", SlotState.Missing)], Slots(catalog, "Bin"));
        Assert.Equal([($"{First} je hotovo", SlotState.Reviewed), (First, SlotState.Missing)], Slots(catalog, "Row"));
    }

    [Fact]
    public void Header_says_what_the_language_is()
    {
        Assert.True(_catalogs.TryOpen("en", _catalogs.Catalogs["en"], out var english, out _));
        Assert.True(_catalogs.TryOpen("he", _catalogs.Catalogs["he"], out var hebrew, out _));
        Assert.True(_catalogs.TryOpen("qps-plocm", _catalogs.Catalogs["qps-plocm"], out var mirrored, out _));

        Assert.Equal([CatalogFlags.None, CatalogFlags.RightToLeft, CatalogFlags.RightToLeft | CatalogFlags.Test], [english!.Flags, hebrew!.Flags, mirrored!.Flags]);
        Assert.All(Enumerable.Range(0, english.Slots), slot => Assert.Equal(SlotState.Reviewed, english.State(slot)));
    }

    [Fact]
    public void Rejects_wrong_magic() => Rejects(With(0, (byte)'f'), "it is no catalog");

    [Fact]
    public void Rejects_unknown_version() => Rejects(With(4, 2), "its format has the version 2, not 1");

    [Fact]
    public void Rejects_foreign_shape_hash() => Rejects(With(8, (byte)~Good[8]), "it was compiled for other messages");

    [Theory]
    [InlineData(MessagesAt, 1)]
    [InlineData(MessagesAt, -1)]
    [InlineData(MessagesAt, int.MaxValue)]
    [InlineData(MessagesAt, int.MinValue)]
    [InlineData(SlotsAt, 1)]
    [InlineData(SlotsAt, -1)]
    [InlineData(SlotsAt, int.MaxValue)]
    [InlineData(SlotsAt, int.MinValue)]
    public void Rejects_count_mismatch(int at, int difference) => Rejects(With(at, Bytes(unchecked(Int(at) + difference))));

    [Fact]
    public void Rejects_a_language_with_another_number_of_plural_categories() =>
        Assert.False(_catalogs.TryOpen("de", Good, out _, out _));

    [Fact]
    public void Rejects_descending_offsets() =>
        Rejects(With(Offsets + sizeof(int), Bytes(Int(Offsets + 2 * sizeof(int)) + 1)), "the offset of slot 2 is wrong");

    [Theory]
    [InlineData(1)]
    [InlineData(CatalogFormat.LargestText)]
    [InlineData(int.MaxValue)]
    public void Rejects_offset_past_end(int difference)
    {
        int last = Offsets + Int(SlotsAt) * sizeof(int);
        Rejects(With(last, Bytes(unchecked(Int(last) + difference))));
    }

    [Fact]
    public void Rejects_truncated_file()
    {
        for (int length = 0; length < Good.Length; length++) Rejects(Good[..length]);
        Rejects([.. Good, 0], "its texts do not end where the file does");
    }

    [Fact]
    public void Never_throws_on_random_bytes()
    {
        var random = new Random(20261222);
        int accepted = 0;
        for (int i = 0; i < Buffers; i++)
        {
            byte[] bytes;
            if (i % 2 == 0)
            {
                bytes = new byte[random.Next(400)];
                random.NextBytes(bytes);
                if (i % 4 == 0) CatalogFormat.Magic.CopyTo(bytes = [.. bytes, 0, 0, 0, 0]);
            }
            else
            {
                bytes = [.. Good];
                for (int changes = random.Next(1, 5); changes > 0; changes--) bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
            }
            if (!_catalogs.TryOpen("cs", bytes, out var catalog, out string? problem))
            {
                Assert.False(string.IsNullOrEmpty(problem));
                continue;
            }
            accepted++;
            for (int slot = 0; slot < catalog!.Slots; slot++)
            {
                CompiledText.Parse(catalog.Text(slot));
                catalog.State(slot);
            }
        }
        Assert.InRange(accepted, 1, Buffers / 2); // a changed letter makes no catalog invalid
    }

    /// <summary>
    /// The build put the compiled files into <c>FileCat.Core.dll</c>. With <c>FILECAT_BUILD_PROBE=1</c> the test runs in a copy of
    /// the repository that has one message more (<c>docs/design/localization/TESTS.md</c>, "L-A2 build qualification").
    /// </summary>
    [Fact]
    public void Build_probe_reads_the_embedded_English_accessor()
    {
        const string name = "BuildProbe";
        var core = typeof(Loc).Assembly;
        var probe = core.GetType("FileCat.Core.Messages.LocalizationMsg", throwOnError: true)!.GetProperty(name, BindingFlags.Static | BindingFlags.Public);

        Assert.Contains("FileCat.Languages", core.GetManifestResourceNames());
        Assert.Contains("FileCat.Catalog.en", core.GetManifestResourceNames());
        if (Environment.GetEnvironmentVariable("FILECAT_BUILD_PROBE") == "1") Assert.Equal("Catalog build probe", probe!.GetValue(null));
        else Assert.Null(probe);
    }

    private byte[] Good => _catalogs.Catalogs["cs"];

    // Where the table of the texts' offsets begins: after the slots' states, at a multiple of four.
    private int Offsets
    {
        get
        {
            int firstSlots = Aligned(CatalogFormat.HeaderLength + "cs".Length);
            return Aligned(firstSlots + (Int(MessagesAt) + 1) * sizeof(int) + Int(SlotsAt));
        }
    }

    private static int Aligned(int offset) => (offset + 3) / 4 * 4;

    private int Int(int at) => BinaryPrimitives.ReadInt32LittleEndian(Good.AsSpan(at));

    private static byte[] Bytes(int value)
    {
        byte[] bytes = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        return bytes;
    }

    private byte[] With(int at, params byte[] changed) => FixtureCatalogs.With(Good, at, changed);

    private void Rejects(byte[] bytes, string? reason = null)
    {
        Assert.False(_catalogs.TryOpen("cs", bytes, out var catalog, out string? problem));
        Assert.Null(catalog);
        Assert.False(string.IsNullOrEmpty(problem));
        if (reason is not null) Assert.Equal(reason, problem);
    }

    private List<(string, SlotState)> Slots(CatalogReader catalog, string message)
    {
        int first = catalog.FirstSlot(_catalogs.Message(message)), next = catalog.FirstSlot(_catalogs.Message(message) + 1);
        return [.. Enumerable.Range(first, next - first).Select(slot => (catalog.Text(slot), catalog.State(slot)))];
    }

    private static (MessageText, CompiledState)? Czech(SourceMessage message, string? member, string? category, int? step) => (message.Name, member ?? category, step) switch
    {
        ("Items", "one", _) => (MessageText.Parse("{count} položka"), CompiledState.Reviewed),
        ("Items", "few", _) => (MessageText.Parse("{count} položky"), CompiledState.Draft),
        ("Bin", "recycleBin", _) => (MessageText.Parse("V Koši"), CompiledState.NeedsReview),
        ("Row", _, 1) => (MessageText.Parse("{name} je hotovo"), CompiledState.Reviewed),
        _ => null,
    };
}
