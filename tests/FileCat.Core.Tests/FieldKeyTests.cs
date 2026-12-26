using System.Buffers.Binary;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Records;
using FileCat.Core.Resources;
using FileCat.Tests;
using Keys = FileCat.Core.Inspect.InspectionSection.Keys;

namespace FileCat.Core.Tests;

/// <summary>
/// What code looks up in a report it finds by a key and not by the label that people read (rules T-22, T-23, T-38 and T-54
/// of <c>CONVERSION_RULES.md</c> §5).
/// </summary>
public sealed class FieldKeyTests
{
    /// <summary>The labels by which code found the fields before they had keys.</summary>
    private static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
    {
        ["Build ID"] = Keys.BuildId,
        ["Dimensions"] = Keys.Dimensions,
        ["Encoding"] = Keys.Encoding,
        ["Language of the strings"] = Keys.LanguageOfTheStrings,
        ["Minimum SDK"] = Keys.MinimumSdk,
        ["Orientation"] = Keys.Orientation,
        ["Resolution"] = Keys.Resolution,
        ["Safe exception handlers"] = Keys.SafeExceptionHandlers,
        ["Shadow stack (CET)"] = Keys.ShadowStackCet,
        ["Signed"] = Keys.Signed,
        ["Target SDK"] = Keys.TargetSdk,
        ["Video"] = Keys.Video,
    };

    /// <summary>In English a field has the key of its label, and a field with another label has none.</summary>
    [Fact]
    public void T22_T38_T54_Producer_sets_the_value()
    {
        var met = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, report) in Reports())
            foreach (var section in All(report.Sections))
            {
                Assert.True(section.Key == (section.Title == "EXIF" ? Keys.Exif : null), $"{name}: the section “{section.Title}” has the key {section.Key ?? "(none)"}.");
                if (section.Key is { } found) met.Add(found);
                foreach (var field in section.Fields)
                {
                    Assert.True(field.Key == Labels.GetValueOrDefault(field.Name), $"{name}: the field “{field.Name}” has the key {field.Key ?? "(none)"}.");
                    if (field.Key is { } key) met.Add(key);
                }
            }

        string[] every = [.. typeof(Keys).GetFields().Select(f => (string)f.GetRawConstantValue()!)];
        Assert.Equal(every.Order(StringComparer.Ordinal), met.Order(StringComparer.Ordinal));
        Assert.All(typeof(Keys).GetFields(), f => Assert.Equal(f.Name, f.GetRawConstantValue()));
    }

    /// <summary>A line of the report's text has the key of its field, where the line's text once told the field.</summary>
    [Fact]
    public void T38_Lines_have_the_key_of_their_field()
    {
        foreach (var (name, report) in Reports())
        {
            string?[] fields = [.. All(report.Sections).SelectMany(s => s.Fields).Select(f => f.Key)];
            Assert.Equal(fields, report.ToLines().Where(l => l.Kind == InspectionLineKind.Field).Select(l => l.Key));
            foreach (var line in report.ToLines())
            {
                string? label = Labels.Keys.SingleOrDefault(l => line.Text.TrimStart().StartsWith(l + "  ", StringComparison.Ordinal));
                Assert.True(line.Kind != InspectionLineKind.Field || line.Key == (label is null ? null : Labels[label]), $"{name}: {line.Text}");
                Assert.True(line.Kind == InspectionLineKind.Field || line.Key is null, $"{name}: {line.Text}");
            }
        }
    }

    /// <summary>What a report says because of another of its fields stays the same, whatever the language of the labels.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void T22_T54_Consumer_decides_by_the_value(string language)
    {
        using var scope = Loc.UseForTest(language);

        // The header repeats the build ID of the notes.
        var elf = Inspect(MoreInspectorTests.ElfWithSymbols());
        Assert.Equal(["deadbeef01020304", "deadbeef01020304"], Values(elf, Keys.BuildId));

        // The security section repeats what the debug directory says of the shadow stack, and says what the load configuration holds.
        string yes = InspectMsg.YesText.ToString(), no = InspectMsg.NoText.ToString();
        Assert.Equal([yes, yes], Values(Inspect(PeWithShadowStack(true)), Keys.ShadowStackCet));
        Assert.Equal([no, no], Values(Inspect(PeWithShadowStack(false)), Keys.ShadowStackCet));
        var handlers = Inspect(PeWithSafeHandlers());
        string count = Assert.Single(Values(handlers, Keys.SafeExceptionHandlers));
        Assert.Contains("(" + count + ")", All(handlers.Sections).Single(s => s.Title == InspectMsg.SecurityFeaturesText).Fields[^1].Value, StringComparison.Ordinal);

        // A language is named once, a signature is called signed once, and a picture's EXIF data has a section or a line.
        Assert.Single(Values(Inspect(File.ReadAllBytes(typeof(PeInspector).Assembly.Location)), Keys.LanguageOfTheStrings));
        Assert.Equal(InspectMsg.WithoutCertificateText.ToString(), Assert.Single(Values(Inspect(MoreInspectorTests.MachOSigned()), Keys.Signed)));
        Assert.Equal(InspectMsg.AdHocNoCertificateNoIdentityText.ToString(), Assert.Single(Values(Inspect(AdHocSigned()), Keys.Signed)));
        Assert.Equal((1, 0), Exif(InspectorTests.Jpeg()));
        Assert.Equal((0, 1), Exif(JpegWithoutKnownTags()));

        static (int Sections, int Lines) Exif(byte[] jpeg)
        {
            var sections = All(Inspect(jpeg).Sections).ToList();
            return (sections.Count(s => s.Key == Keys.Exif), sections.SelectMany(s => s.Fields).Count(f => f.Value == InspectMsg.PresentWithoutShownFieldsText));
        }
    }

    /// <summary>The four times of an item in a record of NTFS' log.</summary>
    [Fact]
    public void T23_Producer_sets_the_value()
    {
        long[] before = [100, 200, 300, 400], after = [101, 202, 303, 404];
        (string Key, string Label)[] times =
            [(NtfsLog.Keys.Created, "Created"), (NtfsLog.Keys.Modified, "Modified"), (NtfsLog.Keys.MftChanged, "MFT changed"), (NtfsLog.Keys.Accessed, "Accessed")];

        var all = NtfsLog.StandardInformationTimes(Change(0, before, after));
        Assert.Equal(times.Select((t, i) => (t.Key, t.Label, before[i], after[i])), all.Select(t => (t.Key, t.Field.ToString(), t.Before, t.After)));
        Assert.All(typeof(NtfsLog.Keys).GetFields(), f => Assert.Equal(f.Name, f.GetRawConstantValue()));

        for (int i = 0; i < times.Length; i++)
            Assert.Equal((times[i].Key, times[i].Label, before[i], after[i]), Assert.Single(NtfsLog.StandardInformationTimes(Change(i, before[i..(i + 1)], after[i..(i + 1)]))));

        static NtfsLogRecord Change(int first, long[] before, long[] after) => new(Lsn: 0, PreviousLsn: 0, UndoNextLsn: 0, TransactionId: 0,
            NtfsLog.UpdateResidentValue, NtfsLog.UpdateResidentValue, TargetAttribute: 1, RecordOffset: 0x38, AttributeOffset: (ushort)(0x18 + first * 8),
            ClusterBlockOffset: 0, TargetVcn: 0, Lcns: [], Redo: Images(after), Undo: Images(before));

        static byte[] Images(long[] times) => [.. times.SelectMany(BitConverter.GetBytes)];
    }

    // ---- Samples ------------------------------------------------------------------------------------------------------

    /// <summary>One report of each kind that holds a field with a key.</summary>
    private static IEnumerable<(string Name, InspectionReport Report)> Reports()
    {
        yield return ("PNG", Inspect(InspectorTests.Png()));
        yield return ("JPEG", Inspect(InspectorTests.Jpeg()));
        yield return ("JPEG without known tags", Inspect(JpegWithoutKnownTags()));
        yield return ("GIF", Inspect(InspectorTests.Gif()));
        yield return ("WebP", Inspect([.. "RIFF"u8, 30, 0, 0, 0, .. "WEBPVP8X"u8, 10, 0, 0, 0, 0x08, 0, 0, 0, 0x7F, 2, 0, 0xDF, 1, 0]));
        yield return ("WAV", Inspect(MoreInspectorTests.Wav()));
        yield return ("AVI", Inspect(Avi()));
        yield return ("MP4", Inspect(MoreInspectorTests.Mp4()));
        yield return ("WebM", Inspect(MoreInspectorTests.Webm()));
        yield return ("ELF", Inspect(MoreInspectorTests.ElfWithSymbols()));
        yield return ("Mach-O", Inspect(MoreInspectorTests.MachOSigned()));
        yield return ("Mach-O, ad hoc", Inspect(AdHocSigned()));
        yield return ("APK", Inspect(MoreInspectorTests.Zip(("AndroidManifest.xml", MoreInspectorTests.BinaryManifest()), ("classes.dex", [1]))));
        yield return (".NET assembly", Inspect(File.ReadAllBytes(typeof(PeInspector).Assembly.Location)));
        yield return ("PE with a shadow stack", Inspect(PeWithShadowStack(true)));
        yield return ("PE with safe handlers", Inspect(PeWithSafeHandlers()));
    }

    private static InspectionReport Inspect(byte[] file) =>
        Inspectors.Inspect(new MemoryContentSource("x", file), TestContext.Current.CancellationToken) ?? throw new InvalidDataException("No inspector knows the sample.");

    private static IEnumerable<InspectionSection> All(IReadOnlyList<InspectionSection> sections) =>
        sections.SelectMany(s => (IEnumerable<InspectionSection>)[s, .. All(s.Children)]);

    private static string[] Values(InspectionReport report, string key) =>
        [.. All(report.Sections).SelectMany(s => s.Fields).Where(f => f.Key == key).Select(f => f.Value)];

    /// <summary>An x64 image whose debug directory holds the extended characteristics.</summary>
    private static byte[] PeWithShadowStack(bool on)
    {
        var image = PeTestBuilder.Build();
        PeTestBuilder.U32(image.Bytes, image.OptionalAt + 112 + 6 * 8, 0x1000);
        PeTestBuilder.U32(image.Bytes, image.OptionalAt + 112 + 6 * 8 + 4, 28);
        PeTestBuilder.U32(image.Bytes, 0x200 + 12, 20);
        PeTestBuilder.U32(image.Bytes, 0x200 + 16, 4);
        PeTestBuilder.U32(image.Bytes, 0x200 + 24, 0x200 + 0x40);
        PeTestBuilder.U32(image.Bytes, 0x200 + 0x40, on ? 1u : 0);
        return image.Bytes;
    }

    /// <summary>An x86 image whose load configuration has a table of safe handlers.</summary>
    private static byte[] PeWithSafeHandlers()
    {
        var image = PeTestBuilder.Build(pe32: true);
        PeTestBuilder.U16(image.Bytes, 0x84, 0x14C);
        PeTestBuilder.U32(image.Bytes, image.OptionalAt + 96 + 10 * 8, 0x1000);
        PeTestBuilder.U32(image.Bytes, image.OptionalAt + 96 + 10 * 8 + 4, 72);
        PeTestBuilder.U32(image.Bytes, 0x200, 72);
        PeTestBuilder.U32(image.Bytes, 0x200 + 64, 0x401000);
        PeTestBuilder.U32(image.Bytes, 0x200 + 68, 3);
        return image.Bytes;
    }

    /// <summary>The signed sample with the flag of an ad hoc signature in its code directory.</summary>
    private static byte[] AdHocSigned()
    {
        byte[] file = MoreInspectorTests.MachOSigned();
        int directory = file.AsSpan().IndexOf(new byte[] { 0xFA, 0xDE, 0x0C, 0x02 });
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(directory + 12), 0x10002);
        return file;
    }

    /// <summary>EXIF data that holds one tag, which the report does not show.</summary>
    private static byte[] JpegWithoutKnownTags()
    {
        byte[] tags = [.. "Exif\0\0II"u8, 42, 0, 8, 0, 0, 0, 1, 0, 0x98, 0x82, 2, 0, 4, 0, 0, 0, .. "2026"u8, 0, 0, 0, 0];
        return [0xFF, 0xD8, 0xFF, 0xE1, 0, (byte)(tags.Length + 2), .. tags, 0xFF, 0xC0, 0, 17, 8, 1, 0xE0, 2, 0x80, 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1, 0xFF, 0xD9];
    }

    private static byte[] Avi()
    {
        byte[] file = new byte[96];
        "RIFF"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), file.Length - 8);
        "AVI LIST"u8.CopyTo(file.AsSpan(8));
        "hdrlavih"u8.CopyTo(file.AsSpan(20));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(32), 40_000);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(32 + 16), 250);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(32 + 32), 640);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(32 + 36), 480);
        return file;
    }
}
