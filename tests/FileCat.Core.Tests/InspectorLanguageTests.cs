using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>What an inspector finds out about a file does not depend on the language of the words it says it with.</summary>
public sealed class InspectorLanguageTests
{
    /// <summary>The linker's own entry says which release built a file, although the assembler's entry has a higher number.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void The_entry_of_the_linker_tells_what_built_the_file(string language)
    {
        using var scope = Loc.UseForTest(language);
        // 0x0103 with build 31000: the assembler of Visual Studio 2022. 0x0102 with build 27000: the linker of Visual Studio 2017.
        var report = Inspect(PeWithRichHeader((0x0103_7918, 12), (0x0102_6978, 1)));
        Assert.Equal([InspectMsg.RichToolNameText(RichTool.Assembler), InspectMsg.RichToolNameText(RichTool.Linker)], Section(report, InspectMsg.RichHeaderText).Table!.Rows.Select(row => row[0]));
        Assert.Equal(["Visual Studio 2022", "Visual Studio 2017"], Section(report, InspectMsg.RichHeaderText).Table!.Rows.Select(row => row[1].ToString()));
        Assert.Contains("Visual Studio 2017", Value(report.Sections[0], InspectMsg.BuiltWithText), StringComparison.Ordinal);
        Assert.Equal(InspectMsg.ChecksumAsLinkerWroteText.ToString(), Value(Section(report, InspectMsg.RichHeaderText), InspectMsg.ChecksumText));

        // Without an entry of a linker the newest tool tells it. 0x0101: the maker of import libraries.
        report = Inspect(PeWithRichHeader((0x0103_7918, 12), (0x0101_6978, 1)));
        Assert.Contains("Visual Studio 2022", Value(report.Sections[0], InspectMsg.BuiltWithText), StringComparison.Ordinal);
    }

    /// <summary>The resources of one type are counted together.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void Resources_of_one_type_have_one_line(string language)
    {
        using var scope = Loc.UseForTest(language);
        byte[] data = new byte[1000];
        var resources = Section(Inspect(PeTestBuilder.BuildResources(data, [(0, 1000), (0, 200), (100, 34)]).Bytes), Inspect2Msg.ResourcesText(3));
        string value = Assert.Single(resources.Fields).Value.ToString();
        Assert.Contains("3", value, StringComparison.Ordinal);
        Assert.Contains(language == "en" ? "1,234 bytes" : "1,234", value, StringComparison.Ordinal);
    }

    /// <summary>A library that the file passes on is no library that it needs.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void A_library_that_is_passed_on_is_listed_and_not_counted(string language)
    {
        using var scope = Loc.UseForTest(language);
        byte[] file = MoreInspectorTests.MachOSigned();
        var libraries = Section(Inspect(file), InspectMsg.LibrariesText(1));
        Assert.Equal(InspectMsg.LibraryLinkNameText(MachOLibraryLink.Load), Assert.Single(libraries.Table!.Rows)[0]);

        // The header has 32 bytes, the first command 152: the second one is the library's.
        Assert.Equal(0xCu, BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(32 + 152)));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(32 + 152), 0x8000001F);
        libraries = Section(Inspect(file), InspectMsg.LibrariesText(0));
        Assert.Equal(InspectMsg.LibraryLinkNameText(MachOLibraryLink.ReExport), Assert.Single(libraries.Table!.Rows)[0]);
    }

    /// <summary>A file may name very many things: their list is whole and in order, and does not nest as deep as it is long.</summary>
    [Fact]
    public void A_long_list_of_names_is_whole()
    {
        string[] names = [.. Enumerable.Range(0, 5_000).Select(i => "name" + i)];
        Assert.Equal(string.Join(", ", names), ReportValues.Names(names).ToString());
        Assert.Equal("one", ReportValues.Names(["one"]).ToString());
        Assert.Equal("one, two, three", ReportValues.Names(["one", "two", "three"]).ToString());
        Assert.True(ReportValues.Names([]).IsEmpty);
    }

    [Fact]
    public void Lines_of_a_manifest_keep_their_indentation()
    {
        byte[] manifest = Encoding.UTF8.GetBytes("<assembly><trustInfo><security/></trustInfo></assembly>");
        var section = Section(Inspect(PeTestBuilder.Build(manifest, resourceType: 24, resourceNameId: 1).Bytes), Inspect2Msg.ManifestText);
        Assert.Equal(["<assembly>", "  <trustInfo>", "    <security />", "  </trustInfo>", "</assembly>"], section.Lines.Shown()[1..]);
    }

    [Fact]
    public void A_file_that_is_too_large_to_compare_is_told_with_the_limit() =>
        Assert.Equal("not computed (the file is over 128 MB)", Inspect2Msg.HashNotComputedText(128L << 20).ToString());

    private static InspectionReport Inspect(byte[] file) =>
        Inspectors.Inspect(new MemoryContentSource("x", file), TestContext.Current.CancellationToken) ?? throw new InvalidDataException("No inspector knows the sample.");

    private static InspectionSection Section(InspectionReport report, LocalizedText title) => report.Sections.Single(section => section.Title == title);

    private static string Value(InspectionSection section, LocalizedText name) => section.Fields.Single(field => field.Name == name).Value.ToString();

    /// <summary>An image with what the linker writes between the DOS stub and the header: which tools made how many objects.</summary>
    private static byte[] PeWithRichHeader(params (uint Id, uint Count)[] entries)
    {
        const int at = 0x80, added = 0x80;
        byte[] plain = PeTestBuilder.Build().Bytes, file = [.. plain[..at], .. new byte[added], .. plain[at..]];
        PeTestBuilder.U32(file, 0x3C, at + added);
        // The header moved: so did the data of the one section, whose entry follows the optional header.
        int section = 0x98 + 240 + added;
        PeTestBuilder.U32(file, section + 20, BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(section + 20)) + added);
        uint key = at;
        for (int i = 0; i < at; i++)
            if (i is < 0x3C or >= 0x40) key += BitOperations.RotateLeft((uint)file[i], i);
        foreach (var (id, count) in entries) key += BitOperations.RotateLeft(id, (int)(count & 31));
        PeTestBuilder.U32(file, at, 0x536E6144 ^ key);
        for (int i = 1; i < 4; i++) PeTestBuilder.U32(file, at + 4 * i, key);
        int next = at + 16;
        foreach (var (id, count) in entries)
        {
            PeTestBuilder.U32(file, next, id ^ key);
            PeTestBuilder.U32(file, next + 4, count ^ key);
            next += 8;
        }
        PeTestBuilder.U32(file, next, 0x68636952);
        PeTestBuilder.U32(file, next + 4, key);
        return file;
    }
}
