using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>
/// The PE inspector's certificate-table loop after the signature reader moved (EMBEDDED_AND_SIGNATURES §3.1): its
/// limit of 8 signatures and its output are those of before the move, and a separate bound of
/// <see cref="PeInspector.MaxCertificateEntries"/> entries ends a table of many small entries.
/// </summary>
public sealed class PeSignatureTableTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const ushort X509 = 1, SignedData = 2;

    [Fact]
    public void A_signature_after_eight_other_entries_is_still_read()
    {
        byte[] signature = CabSignedFixture.Build(CabFixtures.B0().Build());
        var report = Inspect(Table([.. Enumerable.Repeat(Entry(X509, new byte[8]), 8), Entry(SignedData, signature)]));
        var fields = Fields(report);
        Assert.Contains(fields, field => field.Name == "Signed by");
        Assert.DoesNotContain(fields, field => field.Name == "Signatures");
        Assert.DoesNotContain(report.Warnings, Unreadable);
    }

    [Fact]
    public void Eight_signatures_in_the_first_entry_end_the_table()
    {
        byte[] cabinet = CabFixtures.B0().Build();
        var report = Inspect(Table([Entry(SignedData, CabSignedFixture.BuildWithNestedSignatures(cabinet, 7)),
            Entry(SignedData, CabSignedFixture.Build(cabinet))]));
        Assert.Equal("8 (the others nested in the first)", Assert.Single(Fields(report), field => field.Name == "Signatures").Value);
    }

    [Fact]
    public void A_table_of_many_small_entries_stops_at_the_entry_bound()
    {
        var report = Inspect(Table([.. Enumerable.Repeat(Entry(SignedData, []), 1000)]));
        Assert.Equal(PeInspector.MaxCertificateEntries, report.Warnings.Count(Unreadable));
        Assert.Equal(64, PeInspector.MaxCertificateEntries);
    }

    private static bool Unreadable(LocalizedText warning) => warning.ToString().StartsWith("The signature could not be read: ", StringComparison.Ordinal);

    private static IReadOnlyList<InspectionField> Fields(InspectionReport report) =>
        report.Sections.Single(section => section.Title == "Signature").Fields;

    /// <summary>A minimal PE whose security directory (data directory 4) names the table, appended as its overlay.</summary>
    private static InspectionReport Inspect(byte[] table)
    {
        var image = PeTestBuilder.Build(overlay: table);
        int securityDirectory = image.OptionalAt + 112 + 4 * 8;
        PeTestBuilder.U32(image.Bytes, securityDirectory, (uint)image.OverlayAt);
        PeTestBuilder.U32(image.Bytes, securityDirectory + 4, (uint)table.Length);
        return Assert.IsType<InspectionReport>(PeInspector.Inspect(new MemoryContentSource("signed.exe", image.Bytes), Ct));
    }

    /// <summary>WIN_CERTIFICATE: dwLength (with the 8-byte header), wRevision 0x0200, wCertificateType, the data,
    /// padded to 8 bytes.</summary>
    private static byte[] Entry(ushort type, byte[] data)
    {
        byte[] entry = new byte[(8 + data.Length + 7) & ~7];
        PeTestBuilder.U32(entry, 0, (uint)(8 + data.Length));
        PeTestBuilder.U16(entry, 4, 0x0200);
        PeTestBuilder.U16(entry, 6, type);
        data.CopyTo(entry, 8);
        return entry;
    }

    private static byte[] Table(byte[][] entries) => [.. entries.SelectMany(entry => entry)];
}
