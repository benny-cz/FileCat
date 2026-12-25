using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Security.Cryptography;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Inspect;
using FileCat.Core.Resources;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Core.Tests;

public sealed class CabInspectorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_report_has_the_format_line_and_the_three_sections_in_order()
    {
        var report = Inspect(File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Lzx18.cab")));
        Assert.Equal("Microsoft cabinet (CAB), version 1.3", report.Format);
        Assert.Equal(new[] { "Cabinet", "CAB folders", "Signature" }, report.Sections.Select(s => s.Title).Shown());
        Assert.Equal("0x0000", Field(report, "Cabinet", "Header flags"));
        Assert.Contains("stated in the header; the file has", Field(report, "Cabinet", "Size"));
        Assert.Contains("LZX 256 KiB", report.Sections[1].Lines[0]);
        var empty = Inspect(new CabTestBuilder().AddFolder(0).AddFile("empty", 0, 0, 0).Build());
        Assert.StartsWith("1 file in 1 CAB folder ", Field(empty, "Cabinet", "Contents"));
    }

    [Fact]
    public void Set_fields_flags_reserved_fields_and_reserves_have_their_fields()
    {
        var builder = CabFixtures.B0().Set(42, 2, "part2.cab", "disk 2", "part4.cab", "disk 4")
            .Reserve(100, 2, 2, Enumerable.Range(0, 100).Select(value => (byte)value).ToArray())
            .Field("flags", 15).Field("reserved1", 1);
        var report = Inspect(builder.Build());
        Assert.Equal("cabinet number 3 of a set (set ID 42); previous: “part2.cab” on the disk “disk 2”; next: “part4.cab” on the disk “disk 4”",
            Field(report, "Cabinet", "Set"));
        Assert.Equal("0x000F; unknown flags: 0x0008", Field(report, "Cabinet", "Header flags"));
        Assert.Equal("0x00000001, 0x00000000, 0x00000000", Field(report, "Cabinet", "Reserved header fields in use"));
        Assert.Equal("header 100 bytes, each CAB folder 2 bytes, each data block 2 bytes", Field(report, "Cabinet", "Reserved space"));
        Assert.EndsWith("3C 3D 3E 3F", Field(report, "Cabinet", "Header reserve (first 64 bytes)"));
        Assert.EndsWith("; reserve: 00 00", report.Sections[1].Lines[0]);
        Assert.Null(Field(Inspect(CabFixtures.Signed()), "Cabinet", "Header reserve (first 64 bytes)"));
    }

    [Theory]
    [InlineData(64)]
    [InlineData(70)]
    public void Sixty_four_CAB_folders_are_listed_and_the_rest_counted(int folders)
    {
        var builder = new CabTestBuilder();
        for (int i = 0; i < folders; i++) builder.AddFolder(0);
        var lines = Inspect(builder.Build()).Sections[1].Lines;
        Assert.StartsWith("CAB folder 64: ", lines[63]);
        Assert.Equal(folders == 64 ? 64 : 65, lines.Count);
        if (folders > 64) Assert.Equal("… and 6 more CAB folders", lines[64]);
    }

    [Fact]
    public void Names_attributes_trailing_data_and_list_damage_have_their_fields()
    {
        var report = Inspect(new CabTestBuilder().AddFolder(0, Block.Stored([1, 2]))
            .AddFile("café", 0, 0, 1, attrs: CabFormat.Utf8Name | 0x004f)
            .AddFile(new CabTestBuilder.Entry(System.Text.Encoding.Latin1.GetBytes("café"), 0, 1, 1, 0x0020, 0, 0))
            .Field("cFiles", 3).Trailing([3, 4, 5]).Build());
        Assert.StartsWith("3 files in 1 CAB folder ", Field(report, "Cabinet", "Contents"));
        Assert.Equal("1 marked as UTF-8, 1 with bytes outside ASCII and no mark (shown as Western European text)", Field(report, "Cabinet", "Names"));
        Assert.Contains("read-only, hidden, system, archive", Field(report, "Cabinet", "Attributes used"));
        Assert.EndsWith("run after extraction; reserved attribute bits: 0x0008", Field(report, "Cabinet", "Attributes used"));
        Assert.Equal("3 bytes", Field(report, "Cabinet", "Data after the cabinet"));
        Assert.StartsWith("damaged after 2 files", Field(report, "Cabinet", "File list"));
    }

    [Fact]
    public void Data_blocks_are_never_decoded()
    {
        byte[] bytes = CabFixtures.B0().Build();
        var header = CabHeader.Read(new CabTestSource(bytes), 0, bytes.Length, Ct);
        using var source = new BoundedCab(bytes, header.Folders.Min(folder => folder.CoffCabStart));
        string expected = Inspect(bytes).ToText();
        Assert.Equal(expected, CabInspector.Inspect(source, Ct)?.ToText());
        bytes.AsSpan((int)header.Folders[0].CoffCabStart).Fill(255);
        Assert.Equal(expected, CabInspector.Inspect(source, Ct)?.ToText());
    }

    [Fact]
    public void A_header_that_cannot_be_read_gives_a_warning_and_no_sections()
    {
        byte[] bytes = CabFixtures.B0().Field("coffFiles", uint.MaxValue).Build();
        var report = Inspect(bytes);
        Assert.Empty(report.Sections);
        Assert.StartsWith("This file is not a readable cabinet:", Assert.Single(report.Warnings));
        using var small = new MemoryContentSource("not-a-header.cab", bytes[..25]);
        Assert.Null(CabInspector.Inspect(small, Ct));
    }

    [Fact]
    public void A_signed_cabinet_shows_what_the_file_says()
    {
        byte[] bytes = CabFixtures.Signed();
        var report = Inspect(bytes);
        var signature = report.Sections[^1];
        Assert.Empty(report.Warnings);
        Assert.Equal(new[] { "Status", "Kind", "Size", "Signed by", "Issued by", "Certificate valid", "Hash", "Signed hash matches the file" },
            signature.Fields.Select(field => field.Name).Shown());
        Assert.Equal("FileCat CAB test signature (untrusted)", Field(report, "Signature", "Signed by"));
        Assert.Equal("yes, the recorded digest matches the bytes FileCat covers", Field(report, "Signature", "Signed hash matches the file"));
        Assert.Equal("Certificates (1)", Assert.Single(signature.Children).Title);
        Assert.Equal(2, signature.Lines.Count);
        Assert.Equal(CabUiText.Text(OperatingSystem.IsWindows() ? "CAB-S-33" : "CAB-S-30"), signature.Fields[0].Value);
    }

    [Fact]
    public void A_changed_signed_cabinet_shows_that_its_content_changed()
    {
        byte[] bytes = CabFixtures.Signed();
        var header = CabHeader.Read(new CabTestSource(bytes), 0, bytes.Length, Ct);
        bytes[header.CbCabinet - 1] ^= 1;
        Assert.Equal("no, the recorded digest differs from the bytes FileCat covers", Field(Inspect(bytes), "Signature", "Signed hash matches the file"));
    }

    [Fact]
    public void A_signature_that_cannot_be_read_adds_the_PE_inspector_s_warning()
    {
        byte[] bytes = CabFixtures.B0().Sign(_ => new byte[64]).Build();
        var report = Inspect(bytes);
        Assert.StartsWith("The signature could not be read: ", Assert.Single(report.Warnings));
        Assert.Equal("Authenticode (PKCS #7)", Field(report, "Signature", "Kind"));
        Assert.Null(Field(report, "Signature", "Signed hash matches the file"));
    }

    [Fact]
    public void A_broken_reference_has_a_status_and_no_signature_area_fields()
    {
        byte[] bytes = CabFixtures.Signed();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(44), 17);
        var signature = Inspect(bytes).Sections[^1];
        Assert.Equal(("Status", "The header refers to a signature that is not where it says. FileCat reads no signature from this file."),
            Assert.Single(signature.Fields).Shown());
    }

    [Fact]
    public void Two_signatures_add_the_Signatures_field_and_the_nested_prefix()
    {
        byte[] cabinet = CabFixtures.B0().Sign(bytes => CabSignedFixture.BuildWithNestedSignatures(bytes, 1)).Build();
        var report = Inspect(cabinet);
        Assert.Equal("2 (the others nested in the first)", Field(report, "Signature", "Signatures"));
        Assert.Equal("FileCat CAB test signature (untrusted)", Field(report, "Signature", "Nested signature: Signed by"));
        Assert.Equal("Certificates (2)", Assert.Single(report.Sections[^1].Children).Title);
    }

    [Theory]
    [InlineData(SignatureTrustOutcome.TimedOut, "Windows did not answer in time.")]
    [InlineData(SignatureTrustOutcome.FileChanged, "the file changed during the check, or another program was writing it.")]
    [InlineData(SignatureTrustOutcome.Unavailable, "FileCat's helper for this check is not available.")]
    [InlineData(SignatureTrustOutcome.NotACabinet, "Windows does not treat this file as a cabinet.")]
    public void An_unfinished_Windows_check_reports_its_outcome(SignatureTrustOutcome outcome, string reason)
    {
        Assert.Equal("Present, not checked: " + reason, CabInspector.TrustStatus(CabTrustSituation.Asked, new(outcome, 0, null), true, false));
        Assert.Equal("No signature in the file. Whether a catalog on this computer lists it was not checked: " + reason,
            CabInspector.TrustStatus(CabTrustSituation.Asked, new(outcome, 0, null), false, false));
    }

    [Fact]
    public void Content_shorter_than_its_length_gives_the_catalog_detail()
    {
        // CABR R-07: content that delivers fewer bytes than its Length (a damaged nested member, or a file shortened
        // while it is read) ends the header's read early; the Info view says CAB-E-NOTCAB with the catalog's detail.
        using var source = new ShortContent(CabFixtures.B0().Build(), available: 40);
        var report = Assert.IsType<InspectionReport>(CabInspector.Inspect(source, Ct));
        Assert.Empty(report.Sections);
        Assert.Equal([CabTestReportText.NotCabinet("its header points outside the file")], report.Warnings.Shown());
    }

    [Fact]
    public void Every_method_has_its_form()
    {
        // The {method} of each CAB-D-09 line follows the rule of UI_TEXT.md §4; the forms are written out here.
        // B1: MSZIP, LZX with window 16 and stored, each with its data.
        byte[] b1 = CabFixtures.B1().Build();
        Assert.Equal(ExpectedLines(b1, "MSZIP", "LZX 64 KiB", "stored"), Inspect(b1).Sections[1].Lines.Shown());
        var forms = new (ushort TypeCompress, string Form)[]
        {
            (0x0000, "stored"), (0x0001, "MSZIP"),
            (0x0f03, "LZX 32 KiB"), (0x1003, "LZX 64 KiB"), (0x1103, "LZX 128 KiB"), (0x1203, "LZX 256 KiB"),
            (0x1303, "LZX 512 KiB"), (0x1403, "LZX 1 MiB"), (0x1503, "LZX 2 MiB"),
            (0x0004, "unknown method 4"), (0x000f, "unknown method 15"),
            // R:ro08: reserved bits of typeCompress are appended; windows and memory outside their range are numbers.
            (0x8000, "stored, reserved bits 0x8000"), (0x0100, "stored, reserved bits 0x0100"),
            (0x0101, "MSZIP, reserved bits 0x0100"), (0x0e03, "LZX, window exponent 14"),
            (0x1603, "LZX, window exponent 22"), (0x1513, "LZX 2 MiB, reserved bits 0x0010"),
            (0x3503, "LZX 2 MiB, reserved bits 0x2000"),
        };
        foreach (var (typeCompress, form) in forms)
        {
            byte[] bytes = CabFixtures.B0().Field("typeCompress[0]", typeCompress).Build();
            Assert.Equal(ExpectedLines(bytes, form), Inspect(bytes).Sections[1].Lines.Shown());
        }
        // B:method-4 (with its zero-length entry) and the method-15 variant.
        foreach (ushort method in new ushort[] { 4, 15 })
        {
            byte[] bytes = CabFixtures.UnsupportedMethod(method);
            Assert.Equal(ExpectedLines(bytes, $"unknown method {method}"), Inspect(bytes).Sections[1].Lines.Shown());
        }
        // The R:ro08 rows as TESTS.md §3.2 builds them give the same forms.
        var ro08 = CabRefusalFixtures.All()
            .Where(row => row.Name.StartsWith("R:ro08 ", StringComparison.Ordinal)).ToArray();
        Assert.Equal(11, ro08.Length);
        var quantumForms = new Dictionary<ushort, string>
        {
            [0x0a02] = "Quantum, level 0, memory 1 KiB", [0x0a82] = "Quantum, level 8, memory 1 KiB",
            [0x0972] = "Quantum, level 7, memory exponent 9", [0x1672] = "Quantum, level 7, memory exponent 22",
        };
        foreach (var row in ro08)
        {
            string[] methods = [.. CabTestParser.Parse(row.Bytes).Folders.Select(folder =>
                forms.Where(item => item.TypeCompress == folder.Method).Select(item => item.Form).SingleOrDefault()
                    ?? quantumForms[folder.Method])];
            Assert.Equal(ExpectedLines(row.Bytes, methods), Inspect(row.Bytes).Sections[1].Lines.Shown());
        }
        // B:quantum-q: the Quantum form with level and memory is read from typeCompress alone (the Info view decodes
        // no data block); FileCat does not decode Quantum, so the member itself is refused (CAB-E-QTM-NONE).
        byte[] quantum = CabFixtures.QuantumUnavailable();
        Assert.Equal(ExpectedLines(quantum, "Quantum, level 7, memory 1 KiB", "stored"),
            Inspect(quantum).Sections[1].Lines.Shown());
        using var reader = FileCat.Archives.Cab.CabReader.Open("quantum.cab", new CabMemoryFiles(quantum), Ct);
        Assert.Equal(2, reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Count());
        Assert.Equal(CabUiText.Text("CAB-E-QTM-NONE"),
            Assert.Throws<InvalidDataException>(() => reader.Open(0, Ct)).Message);
    }

    /// <summary>
    /// The CAB-D-09 lines of a cabinet without a CAB folder reserve, one per CAB folder with the given method forms,
    /// from the text of <c>UI_TEXT.md</c>: the reserve part is left out (<c>cbCFFolder</c> is 0) and one data block is
    /// written in the singular (§1).
    /// </summary>
    private static string[] ExpectedLines(byte[] bytes, params string[] methods)
    {
        var folders = CabTestParser.Parse(bytes).Folders;
        Assert.Equal(methods.Length, folders.Length);
        const string reservePart = "; reserve: {bytes}";
        string template = CabUiText.Text("CAB-D-09");
        Assert.EndsWith(reservePart, template, StringComparison.Ordinal);
        template = template[..^reservePart.Length];
        string singular = template.Replace("{count} data blocks", "{count} data block", StringComparison.Ordinal);
        return [.. folders.Select((folder, i) => (folder.Blocks.Length == 1 ? singular : template)
            .Replace("{n}", Number(i + 1), StringComparison.Ordinal)
            .Replace("{method}", methods[i], StringComparison.Ordinal)
            .Replace("{count}", Number(folder.Blocks.Length), StringComparison.Ordinal)
            .Replace("{m}", Number(folder.Start), StringComparison.Ordinal))];

        static string Number(long value) => value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public void It_applies_to_cabinet_content_under_any_name_and_to_nothing_else()
    {
        string format = CabUiText.Fill("CAB-D-01", [new("major", 1), new("minor", 3)]);
        byte[] cabinet = CabFixtures.B0().Build();
        // Cabinet content under any name, "x.bin" among them, is the cabinet inspector's.
        foreach (string name in new[] { "x.bin", "x.cab", "setup.exe", "notes.txt", "x" })
        {
            using var source = new MemoryContentSource(name, cabinet);
            Assert.Equal(format, Assert.IsType<InspectionReport>(Inspectors.Inspect(source, Ct)).Format);
        }
        // Nothing else: fewer than 26 bytes, an InstallShield cabinet (ISc(), a ZIP.
        byte[] zip = MoreInspectorTests.Zip(("a.txt", "alpha"u8.ToArray()));
        foreach (byte[] other in new[] { cabinet[..25], CabFixtures.InstallShield(), zip })
        {
            Assert.False(other.Length >= 26 && CabHeader.LooksLikeCabinet(other.AsSpan(0, 26)));
            using var source = new MemoryContentSource("x.cab", other);
            Assert.Null(CabInspector.Inspect(source, Ct));
            Assert.NotEqual(format, Inspectors.Inspect(source, Ct)?.Format);
        }
        Assert.StartsWith("ISc(", System.Text.Encoding.ASCII.GetString(CabFixtures.InstallShield(), 0, 4));
        // An APK keeps the APK inspector, a media file the media inspector.
        foreach (var (content, expected) in new (byte[], string)[]
                 {
                     (MoreInspectorTests.Zip(("AndroidManifest.xml", MoreInspectorTests.BinaryManifest())),
                         "Android package (APK)"),
                     (MoreInspectorTests.Wav(), "WAV audio"),
                 })
        {
            using var source = new MemoryContentSource("x.cab", content);
            Assert.Null(CabInspector.Inspect(source, Ct));
            Assert.Equal(expected, Assert.IsType<InspectionReport>(Inspectors.Inspect(source, Ct)).Format);
        }
    }

    [Fact]
    public void Damaged_cabinets_give_a_report_with_warnings()
    {
        // 200 damaged copies of M:Mszip, by the damage function of InspectorFuzzTests: never an exception. A copy that
        // still looks like a cabinet gives a report that renders; one whose header cannot be read gives warnings and no
        // section.
        byte[] original = File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Mszip.cab"));
        int reports = 0, withWarnings = 0, headerless = 0;
        for (int round = 0; round < 200; round++)
        {
            byte[] damaged = InspectorFuzzTests.Damage("cab", original, round);
            using var source = new MemoryContentSource("damaged.cab", damaged);
            var report = CabInspector.Inspect(source, Ct);
            if (report is null)
            {
                Assert.False(damaged.Length >= 26 && CabHeader.LooksLikeCabinet(damaged.AsSpan(0, 26)),
                    $"round {round}");
                continue;
            }
            reports++;
            Assert.False(string.IsNullOrEmpty(report.ToText()));
            if (report.Warnings.Count != 0) withWarnings++;
            if (report.Sections.Count == 0)
            {
                headerless++;
                Assert.Single(report.Warnings);
            }
            else
            {
                Assert.Equal("Cabinet", report.Sections[0].Title);
                Assert.Equal("Signature", report.Sections[^1].Title);
            }
        }
        Assert.True(reports > 100, $"{reports} reports");
        Assert.True(withWarnings > 0 && headerless > 0, $"{withWarnings} with warnings, {headerless} without sections");
    }

    [Fact]
    public void The_status_without_a_Windows_result_follows_the_table()
    {
        byte[] signed = CabFixtures.Signed(), unsigned = CabFixtures.B0().Build(); // S:structural, B0
        // Every platform: a broken signature reference (R:ro20) gives CAB-S-32, with no "Kind", no "Size" and no
        // field of the reader.
        var broken = CabRefusalFixtures.All()
            .Where(row => row.Name.StartsWith("R:ro20 ", StringComparison.Ordinal)).ToArray();
        Assert.Equal(4, broken.Length);
        foreach (var row in broken)
            Assert.Equal(("Status", CabUiText.Text("CAB-S-32")), Assert.Single(Inspect(row.Bytes).Sections[^1].Fields).Shown());

        string folder = Path.Combine(Path.GetTempPath(), "filecat-cab-status-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string signedPath = Path.Combine(folder, "signed.cab"), unsignedPath = Path.Combine(folder, "unsigned.cab");
            File.WriteAllBytes(signedPath, signed);
            File.WriteAllBytes(unsignedPath, unsigned);
            if (!OperatingSystem.IsWindows())
            {
                // Linux and macOS: CAB-S-30 signed and CAB-S-34 unsigned, for content and for a local file alike.
                Assert.Equal(CabUiText.Text("CAB-S-30"), Field(Inspect(signed), "Signature", "Status"));
                Assert.Equal(CabUiText.Text("CAB-S-34"), Field(Inspect(unsigned), "Signature", "Status"));
                Assert.Equal(CabUiText.Text("CAB-S-30"), Field(InspectFile(signedPath), "Signature", "Status"));
                Assert.Equal(CabUiText.Text("CAB-S-34"), Field(InspectFile(unsignedPath), "Signature", "Status"));
                return;
            }
            // Windows, a nested cabinet: content inside a ZIP is no local file.
            string zipPath = Path.Combine(folder, "outer.zip");
            using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var entry = zip.CreateEntry("signed.cab").Open()) entry.Write(signed);
                using (var entry = zip.CreateEntry("unsigned.cab").Open()) entry.Write(unsigned);
            }
            var zips = new FileCat.Core.Archives.ZipProvider(Path.Combine(folder, "spool"));
            var root = FileCat.Core.Archives.ZipProvider.ForFile(zipPath);
            foreach (var (name, id) in new[] { ("signed.cab", "CAB-S-33"), ("unsigned.cab", "CAB-S-34") })
            {
                using var content = zips.OpenContent(new ItemRef(root, name, EntryKind.File))
                    ?? throw new InvalidDataException("No member.");
                Assert.Null(content.LocalPath);
                var report = Assert.IsType<InspectionReport>(Inspectors.Inspect(content, Ct));
                Assert.Equal(CabUiText.Text(id), Field(report, "Signature", "Status"));
            }
            // Windows, a UNC path string: the path decides, before any verifier is asked; the status is that of a
            // cabinet that is no local file.
            string slash = ((char)92).ToString();
            string unc = slash + slash + "server" + slash + "share" + slash + "signed.cab";
            var neverAsked = new NeverAskedVerifier();
            Assert.Equal(CabTrustSituation.NotALocalFile, CabInspector.Situation(unc, neverAsked));
            var noResult = new SignatureTrustResult(SignatureTrustOutcome.Unavailable, 0, null);
            Assert.Equal(CabUiText.Text("CAB-S-33"),
                CabInspector.TrustStatus(CabTrustSituation.NotALocalFile, noResult, true, false));
            Assert.Equal(CabUiText.Text("CAB-S-34"),
                CabInspector.TrustStatus(CabTrustSituation.NotALocalFile, noResult, false, false));
            // Windows, a local file while Inspectors.TrustVerifier is null: CAB-S-35 signed, CAB-S-36 unsigned.
            Assert.Null(Inspectors.TrustVerifier);
            Assert.Equal(CabTrustSituation.NoVerifier, CabInspector.Situation(signedPath, null));
            Assert.Equal(CabUiText.Text("CAB-S-35"), Field(InspectFile(signedPath), "Signature", "Status"));
            Assert.Equal(CabUiText.Text("CAB-S-36"), Field(InspectFile(unsignedPath), "Signature", "Status"));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void The_signature_area_is_read_up_to_4_MiB()
    {
        // B0 signed with S:structural's signature and an attribute that the reader skips, so that the area is 4 MiB.
        byte[] bytes = SignedWithArea(CabSignatureLocator.MaxBytes);
        var header = CabHeader.Read(new CabTestSource(bytes), 0, bytes.Length, Ct);
        var area = Assert.IsType<CabSignatureArea>(CabSignatureLocator.Find(header, bytes.Length, out bool broken));
        Assert.False(broken);
        Assert.Equal(CabSignatureLocator.MaxBytes, area.Length);
        using (var source = new RecordedContent(bytes))
        {
            // The whole area is read and given to the reader: its fields and the digest it carries are shown.
            var report = Assert.IsType<InspectionReport>(CabInspector.Inspect(source, Ct));
            Assert.Empty(report.Warnings);
            Assert.Equal("Authenticode (PKCS #7)", Field(report, "Signature", "Kind"));
            Assert.Equal("4,194,304 bytes", Field(report, "Signature", "Size"));
            Assert.Equal("FileCat CAB test signature (untrusted)", Field(report, "Signature", "Signed by"));
            Assert.Equal(CabUiText.Text("CAB-S-20"), Field(report, "Signature", "Signed hash matches the file"));
            Assert.Equal(area.Length, source.BytesReadIn(area.Offset, area.Offset + area.Length));
        }
        // An area 8 bytes larger is not one FileCat reads: CAB-S-32, and no byte after cbCabinet is read.
        byte[] over = SignedWithArea(CabSignatureLocator.MaxBytes + 8);
        var overHeader = CabHeader.Read(new CabTestSource(over), 0, over.Length, Ct);
        using (var source = new RecordedContent(over))
        {
            var report = Assert.IsType<InspectionReport>(CabInspector.Inspect(source, Ct));
            Assert.Equal(("Status", CabUiText.Text("CAB-S-32")), Assert.Single(report.Sections[^1].Fields).Shown());
            Assert.Equal(0, source.BytesReadIn(overHeader.CbCabinet, over.Length));
        }
        if (!OperatingSystem.IsWindows()) return; // only Windows asks a verifier (EMBEDDED_AND_SIGNATURES.md §3.3)
        // The SHA-256 of the area's bytes is the value that goes to the Windows verifier (WP-S1).
        string path = Path.Combine(Path.GetTempPath(), "filecat-cab-area-" + Guid.NewGuid().ToString("N") + ".cab");
        File.WriteAllBytes(path, bytes);
        try
        {
            var verifier = new AreaRecordingVerifier();
            using var file = new FileContentSource(path);
            Assert.IsType<InspectionReport>(CabInspector.Inspect(file, Ct, verifierOverride: verifier));
            Assert.Equal(SHA256.HashData(bytes.AsSpan((int)area.Offset, area.Length)), verifier.AreaHash);
        }
        finally { File.Delete(path); }
    }

    /// <summary><c>B0</c> signed so that its signature area (padded to 8 bytes) is <paramref name="size"/> bytes.</summary>
    private static byte[] SignedWithArea(int size)
    {
        int filler = size - 4096;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            byte[] bytes = CabFixtures.B0().Sign(cabinet => CabSignedFixture.BuildWithFiller(cabinet, filler)).Build();
            int area = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(48));
            if (area == size) return bytes;
            filler += size - area;
        }
        throw new InvalidOperationException("The signature area did not reach its size.");
    }

    private static InspectionReport InspectFile(string path)
    {
        using var source = new FileContentSource(path);
        return Assert.IsType<InspectionReport>(Inspectors.Inspect(source, Ct));
    }

    /// <summary>Content in memory that records which of its bytes were read.</summary>
    private sealed class RecordedContent(byte[] bytes) : IContentSource
    {
        private readonly bool[] read = new bool[bytes.Length];
        public string DisplayName => "recorded.cab";
        public long Length => bytes.Length;
        public bool CanSeek => true;
        public string? LocalPath => null;
        public ContentRevision? GetRevision() => null;
        public int Read(long offset, Span<byte> buffer)
        {
            int count = (int)Math.Clamp(bytes.Length - offset, 0, buffer.Length);
            bytes.AsSpan((int)offset, count).CopyTo(buffer);
            read.AsSpan((int)offset, count).Fill(true);
            return count;
        }
        internal int BytesReadIn(long start, long end) => read.AsSpan((int)start, (int)(end - start)).Count(true);
        public void Dispose() { }
    }

    private sealed class NeverAskedVerifier : ISignatureTrustVerifier
    {
        public ICabTrustLease? TryAcquire(FileContentSource source, CancellationToken ct,
            out SignatureTrustOutcome failure) => throw new InvalidOperationException("The verifier was asked.");
    }

    private sealed class AreaRecordingVerifier : ISignatureTrustVerifier
    {
        internal byte[]? AreaHash { get; private set; }
        public ICabTrustLease? TryAcquire(FileContentSource source, CancellationToken ct,
            out SignatureTrustOutcome failure)
        {
            failure = SignatureTrustOutcome.Checked;
            return new Lease(this);
        }

        private sealed class Lease(AreaRecordingVerifier owner) : ICabTrustLease
        {
            public SignatureTrustResult Verify(ReadOnlyMemory<byte> signatureAreaSha256, CancellationToken ct)
            {
                owner.AreaHash = signatureAreaSha256.ToArray();
                return new(SignatureTrustOutcome.Checked, 0, null);
            }
            public void Dispose() { }
        }
    }

    private sealed class ShortContent(byte[] bytes, int available) : IContentSource
    {
        public string DisplayName => "short.cab";
        public long Length => bytes.Length;
        public bool CanSeek => true;
        public string? LocalPath => null;
        public ContentRevision? GetRevision() => null;
        public int Read(long offset, Span<byte> buffer)
        {
            int count = (int)Math.Clamp(available - offset, 0, buffer.Length);
            bytes.AsSpan((int)offset, count).CopyTo(buffer);
            return count;
        }
        public void Dispose() { }
    }

    private static InspectionReport Inspect(byte[] bytes)
    {
        using var source = new MemoryContentSource("cabinet.bin", bytes);
        return Assert.IsType<InspectionReport>(Inspectors.Inspect(source, Ct));
    }

    private static string? Field(InspectionReport report, string section, string field) =>
        report.Sections.Single(s => s.Title == section).Fields.FirstOrDefault(f => f.Name == field).Value;

    private sealed class BoundedCab(byte[] bytes, long end) : IContentSource
    {
        public string DisplayName => "owned.cab";
        public long Length => bytes.Length;
        public bool CanSeek => true;
        public string? LocalPath => null;
        public ContentRevision? GetRevision() => null;
        public int Read(long offset, Span<byte> buffer)
        {
            Assert.True(offset + buffer.Length <= end, "The Info report read a cabinet data block.");
            bytes.AsSpan((int)offset, buffer.Length).CopyTo(buffer);
            return buffer.Length;
        }
        public void Dispose() { }
    }
}

public sealed class AuthenticodeSignatureTests
{
    [Fact]
    public void Read_fills_the_facts_the_PE_inspector_shows()
    {
        var bytes = CabFixtures.Signed();
        var source = new CabTestSource(bytes);
        var header = CabHeader.Read(source, 0, bytes.Length, TestContext.Current.CancellationToken);
        var blob = bytes.AsMemory((int)header.CbCabinet);
        var facts = new AuthenticodeSignatureFacts();
        AuthenticodeSignature.Read(blob, facts);
        Assert.Equal(new[] { "Signed by", "Issued by", "Certificate valid", "Hash" }, facts.Fields.Select(f => f.Name).Shown());
        Assert.Single(facts.Certificates);
        Assert.Equal(HashAlgorithmName.SHA256, facts.Algorithm);
        Assert.Equal(1, facts.Signatures);
        Assert.Equal(CabAuthenticodeDigestTests.Expected(bytes, header, HashAlgorithmName.SHA256), facts.SignedHash);
    }

    [Fact]
    public void A_CAB_signature_needs_one_bounded_SignedData_envelope_to_supply_a_digest()
    {
        byte[] bytes = CabFixtures.Signed();
        int start = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8));
        var encoded = new AsnReader(bytes.AsMemory(start), AsnEncodingRules.BER).ReadEncodedValue();
        for (int padding = 0; padding <= 7; padding++)
        {
            byte[] padded = new byte[encoded.Length + padding];
            encoded.Span.CopyTo(padded);
            var facts = new AuthenticodeSignatureFacts();
            AuthenticodeSignature.ReadCab(padded, facts);
            Assert.NotNull(facts.SignedHash);
        }
        byte[] invalid = [.. encoded.Span, 1];
        var rejected = new AuthenticodeSignatureFacts();
        Assert.Throws<AsnContentException>(() => AuthenticodeSignature.ReadCab(invalid, rejected));
        Assert.Null(rejected.SignedHash);
        AuthenticodeSignature.Read(invalid, rejected);
        Assert.NotNull(rejected.SignedHash);

        byte[] wrongContent = encoded.ToArray();
        int oid = wrongContent.AsSpan().IndexOf(Convert.FromHexString("060A2B060104018237020104"));
        Assert.True(oid >= 0);
        wrongContent[oid + 11] = 5;
        var irrelevant = new AuthenticodeSignatureFacts();
        AuthenticodeSignature.ReadCab(wrongContent, irrelevant);
        Assert.Null(irrelevant.SignedHash);
    }

    [Fact]
    public void It_reads_one_ContentInfo_and_ignores_what_follows()
    {
        var blob = Blob();
        var baseline = new AuthenticodeSignatureFacts();
        AuthenticodeSignature.Read(blob, baseline);
        for (int padding = 0; padding <= 7; padding++)
        {
            var facts = new AuthenticodeSignatureFacts();
            AuthenticodeSignature.Read((byte[])[.. blob.Span, .. new byte[padding]], facts);
            Assert.Equal(baseline.Fields, facts.Fields);
            Assert.Equal(baseline.Certificates.Select(row => string.Join("|", row)), facts.Certificates.Select(row => string.Join("|", row)));
            Assert.Equal(baseline.Algorithm, facts.Algorithm);
            Assert.Equal(baseline.SignedHash, facts.SignedHash);
            Assert.Equal(baseline.Signatures, facts.Signatures);
        }
    }

    [Fact]
    public void A_blob_that_is_not_PKCS_7_throws_and_keeps_what_was_appended()
    {
        // 64 random bytes: the reader's ASN.1 exception, and no field.
        byte[] random = new byte[64];
        new Random(4710).NextBytes(random);
        var none = new AuthenticodeSignatureFacts();
        Assert.Throws<AsnContentException>(() => AuthenticodeSignature.Read(random, none));
        Assert.Empty(none.Fields);

        // A valid blob made invalid inside its signer part, after the digest algorithm: the fields read before stay.
        byte[] cut = Blob().ToArray();
        cut[SignerPartAfterDigestAlgorithm(cut)] = 0x04;
        var partial = new AuthenticodeSignatureFacts();
        Assert.Throws<AsnContentException>(() => AuthenticodeSignature.Read(cut, partial));
        Assert.Equal(new[] { "Signed by", "Issued by", "Certificate valid", "Hash" }, partial.Fields.Select(field => field.Name).Shown());

        // A well-formed SignedData whose certificate holds bytes that are no certificate: the loader's exception, a
        // CryptographicException as the inspectors catch it (on macOS the platform's subclass of it).
        byte[] notCertificate = Blob().ToArray();
        var (start, length) = FirstCertificateContent(notCertificate);
        notCertificate.AsSpan(start, length).Fill(0x5A);
        Assert.ThrowsAny<CryptographicException>(() => AuthenticodeSignature.Read(notCertificate, new AuthenticodeSignatureFacts()));
    }

    /// <summary>The ContentInfo of <c>S:structural</c>, without the padding after it.</summary>
    private static ReadOnlyMemory<byte> Blob()
    {
        byte[] bytes = CabFixtures.Signed();
        int start = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8));
        return new AsnReader(bytes.AsMemory(start), AsnEncodingRules.BER).ReadEncodedValue().ToArray();
    }

    private static int OffsetIn(byte[] blob, ReadOnlyMemory<byte> slice) =>
        System.Runtime.InteropServices.MemoryMarshal.TryGetArray(slice, out var segment) && ReferenceEquals(segment.Array, blob)
            ? segment.Offset : throw new InvalidOperationException("The slice is not part of the blob.");

    /// <summary>The first byte of the element after the first signer's digest algorithm.</summary>
    private static int SignerPartAfterDigestAlgorithm(byte[] blob)
    {
        var signedData = new AsnReader(blob, AsnEncodingRules.BER).ReadSequence();
        signedData.ReadObjectIdentifier();
        var data = signedData.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadSequence();
        data.ReadInteger();
        data.ReadSetOf();
        data.ReadSequence();
        if (data.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0))) data.ReadEncodedValue();
        if (data.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 1))) data.ReadEncodedValue();
        var signer = data.ReadSetOf().ReadSequence();
        signer.ReadInteger();
        signer.ReadSequence();
        signer.ReadSequence();
        return OffsetIn(blob, signer.ReadEncodedValue());
    }

    /// <summary>The content octets of the first certificate in the SignedData's certificate set.</summary>
    private static (int Start, int Length) FirstCertificateContent(byte[] blob)
    {
        var signedData = new AsnReader(blob, AsnEncodingRules.BER).ReadSequence();
        signedData.ReadObjectIdentifier();
        var data = signedData.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadSequence();
        data.ReadInteger();
        data.ReadSetOf();
        data.ReadSequence();
        var certificate = data.ReadSetOf(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadEncodedValue();
        Asn1Tag.Decode(certificate.Span, out int tagLength);
        AsnDecoder.ReadEncodedValue(certificate.Span, AsnEncodingRules.BER, out int contentOffset, out int contentLength, out _);
        _ = tagLength;
        return (OffsetIn(blob, certificate) + contentOffset, contentLength);
    }

    [Fact]
    public void A_nested_signature_gets_the_prefix_and_raises_the_count()
    {
        // S:nested: B0 signed with one signature nested in the first; its blob is the ContentInfo at cbCabinet.
        byte[] bytes = CabFixtures.B0().Sign(cabinet => CabSignedFixture.BuildWithNestedSignatures(cabinet, 1)).Build();
        int start = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8));
        var blob = new AsnReader(bytes.AsMemory(start), AsnEncodingRules.BER).ReadEncodedValue();
        var single = new AuthenticodeSignatureFacts();
        AuthenticodeSignature.Read(Blob(), single);
        Assert.Equal(1, single.Signatures);
        string[] names = [.. single.Fields.Select(field => field.Name)];
        Assert.Equal(["Signed by", "Issued by", "Certificate valid", "Hash"], names);
        foreach (bool cabinet in new[] { false, true })
        {
            var facts = new AuthenticodeSignatureFacts();
            if (cabinet) AuthenticodeSignature.ReadCab(blob, facts);
            else AuthenticodeSignature.Read(blob, facts);
            Assert.Equal(2, facts.Signatures);
            // The first signer's fields, then the nested signer's with the prefix "Nested signature: ".
            Assert.Equal([.. names, .. names.Select(name => "Nested signature: " + name)],
                facts.Fields.Select(field => field.Name).Shown());
            Assert.Equal(single.Fields.Select(field => field.Value), facts.Fields.Take(4).Select(field => field.Value));
            Assert.Equal(single.Fields.Select(field => field.Value), facts.Fields.Skip(4).Select(field => field.Value));
            Assert.Equal(2, facts.Certificates.Count);
            // The digest is the first signature's.
            Assert.Equal(HashAlgorithmName.SHA256, facts.Algorithm);
            Assert.Equal(CabAuthenticodeDigestTests.Expected(bytes,
                CabHeader.Read(new CabTestSource(bytes), 0, bytes.Length, TestContext.Current.CancellationToken),
                HashAlgorithmName.SHA256), facts.SignedHash);
        }
    }

    [Fact]
    public void The_total_signature_limit_applies_to_CAB_and_preserves_the_PE_limit_behavior()
    {
        byte[] bytes = CabFixtures.B0().Sign(cabinet => CabSignedFixture.BuildWithNestedSignatures(cabinet, 8)).Build();
        int start = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8));
        var facts = new AuthenticodeSignatureFacts();
        Assert.Throws<AsnContentException>(() => AuthenticodeSignature.ReadCab(bytes.AsMemory(start), facts));
        Assert.Equal(8, facts.Signatures);
        Assert.Null(facts.SignedHash);

        facts = new();
        AuthenticodeSignature.Read(bytes.AsMemory(start), facts);
        Assert.Equal(9, facts.Signatures);
        Assert.NotNull(facts.SignedHash);
    }
}

public sealed class CabAuthenticodeDigestTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("SHA1")]
    [InlineData("SHA256")]
    [InlineData("SHA384")]
    [InlineData("SHA512")]
    public void The_digest_covers_the_four_ranges_of_FORMAT_A_9(string name)
    {
        byte[] bytes = CabFixtures.Signed();
        var source = new CabTestSource(bytes);
        var header = CabHeader.Read(source, 0, bytes.Length, Ct);
        var algorithm = new HashAlgorithmName(name);
        byte[] expected = Expected(bytes, header, algorithm);
        Assert.Equal(expected, CabAuthenticodeDigest.Compute(source, header, algorithm, Ct));
        bytes[4] ^= 1;
        bytes[44] ^= 1;
        bytes[^1] ^= 1;
        Assert.Equal(expected, CabAuthenticodeDigest.Compute(source, header, algorithm, Ct));
        bytes[header.CbCabinet - 1] ^= 1;
        Assert.NotEqual(expected, CabAuthenticodeDigest.Compute(source, header, algorithm, Ct));
        Assert.Throws<OperationCanceledException>(() => CabAuthenticodeDigest.Compute(source, header, algorithm, new(true)));
    }

    [Fact]
    public void Bytes_outside_the_ranges_do_not_change_it_and_bytes_inside_do()
    {
        byte[] original = CabFixtures.Signed();
        var header = CabHeader.Read(new CabTestSource(original), 0, original.Length, Ct);
        byte[] expected = CabAuthenticodeDigest.Compute(new CabTestSource(original), header, HashAlgorithmName.SHA256, Ct);
        byte[] After(int at)
        {
            byte[] changed = (byte[])original.Clone();
            changed[at] ^= 0x5A;
            return CabAuthenticodeDigest.Compute(new CabTestSource(changed), header, HashAlgorithmName.SHA256, Ct);
        }
        // Outside: bytes 4 to 7 (the cabinet's checksum field), reserve bytes 2 to 19 (the signature reference), and
        // the signature area after cbCabinet.
        int[] outside = [4, 5, 6, 7, .. Enumerable.Range(40 + 2, 18), (int)header.CbCabinet, original.Length - 1];
        foreach (int at in outside) Assert.Equal(expected, After(at));
        // Inside: one byte of each range of FORMAT.md A.9.
        int[] inside = [0, 3, 8, 35, 40, 41, 60, (int)header.CbCabinet - 1];
        foreach (int at in inside) Assert.NotEqual(expected, After(at));
    }

    [Fact]
    public void Cases_FileCat_does_not_compare_say_why()
    {
        byte[] bytes = CabFixtures.Signed();
        var header = CabHeader.Read(new CabTestSource(bytes), 0, bytes.Length, Ct);
        Assert.Equal("the cabinet is part of a set", CabAuthenticodeDigest.NotComparedReason(header with { ICabinet = 1 }, null));
        Assert.Equal("the header reserves other space as well", CabAuthenticodeDigest.NotComparedReason(header with { CbCFData = 1 }, null));
        Assert.Equal("the signature uses a hash FileCat does not compute", CabAuthenticodeDigest.NotComparedReason(header, HashAlgorithmName.MD5));
        Assert.Null(CabAuthenticodeDigest.NotComparedReason(header with { CbCabinet = CabAuthenticodeDigest.MaxBytes }, HashAlgorithmName.SHA256));
        Assert.Equal("the cabinet is larger than 128 MiB",
            CabAuthenticodeDigest.NotComparedReason(header with { CbCabinet = CabAuthenticodeDigest.MaxBytes + 1 }, HashAlgorithmName.SHA256));
    }

    [Fact]
    public void SHA_1_SHA_256_SHA_384_and_SHA_512_are_computed()
    {
        byte[] bytes = CabFixtures.Signed();
        var header = CabHeader.Read(new CabTestSource(bytes), 0, bytes.Length, Ct);
        // The test's own computation: the four ranges of FORMAT.md A.9, joined, hashed by each algorithm's own class.
        byte[] covered = [.. bytes[..4], .. bytes[8..36], .. bytes[40..42], .. bytes[60..(int)header.CbCabinet]];
        var digests = new (HashAlgorithmName Algorithm, byte[] Expected, int Length)[]
        {
            (HashAlgorithmName.SHA1, SHA1.HashData(covered), 20),
            (HashAlgorithmName.SHA256, SHA256.HashData(covered), 32),
            (HashAlgorithmName.SHA384, SHA384.HashData(covered), 48),
            (HashAlgorithmName.SHA512, SHA512.HashData(covered), 64),
        };
        foreach (var (algorithm, expected, length) in digests)
        {
            Assert.Null(CabAuthenticodeDigest.NotComparedReason(header, algorithm));
            byte[] digest = CabAuthenticodeDigest.Compute(new CabTestSource(bytes), header, algorithm, Ct);
            Assert.Equal(length, digest.Length);
            Assert.Equal(expected, digest);
        }
        Assert.Equal(4, digests.Select(item => Convert.ToHexString(item.Expected)).Distinct().Count());
    }

    [Fact]
    public void Cancellation_is_seen_while_hashing()
    {
        // M:Lzx21 with a signature added: the committed cabinet, rebuilt byte for byte with the signature reserve and
        // S:structural's signature area.
        byte[] bytes = WithSignature(File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Lzx21.cab")));
        var header = CabHeader.Read(new CabTestSource(bytes), 0, bytes.Length, Ct);
        Assert.Null(CabAuthenticodeDigest.NotComparedReason(header, HashAlgorithmName.SHA256));
        Assert.True(header.CbCabinet - 60 > 3 * 65536, "The digest range spans several 64 KiB reads.");
        Assert.Equal(Expected(bytes, header, HashAlgorithmName.SHA256),
            CabAuthenticodeDigest.Compute(new CabTestSource(bytes), header, HashAlgorithmName.SHA256, Ct));

        // A token cancelled before Compute: OperationCanceledException, and no byte is read.
        var before = new CabTestSource(bytes);
        Assert.Throws<OperationCanceledException>(() =>
            CabAuthenticodeDigest.Compute(before, header, HashAlgorithmName.SHA256, new CancellationToken(true)));
        Assert.Empty(before.Reads);

        // A token cancelled while hashing, once the first piece of the last range was read: the next piece is not read.
        using var cancellation = new CancellationTokenSource();
        var during = new CabTestSource(bytes) { OnRead = offset => { if (offset >= 60) cancellation.Cancel(); } };
        Assert.Throws<OperationCanceledException>(() =>
            CabAuthenticodeDigest.Compute(during, header, HashAlgorithmName.SHA256, cancellation.Token));
        Assert.Equal(1, during.Reads.Count(read => read.Start >= 60));
    }

    /// <summary>
    /// A cabinet without a reserve rebuilt by <c>CabTestBuilder</c> with the signature reserve of FORMAT.md A.9 and
    /// <c>S:structural</c>'s signature; the rebuild without the signature equals the input.
    /// </summary>
    private static byte[] WithSignature(byte[] cabinet)
    {
        var parsed = CabTestParser.Parse(cabinet);
        Assert.Equal(0, parsed.Header.Flags);
        CabTestBuilder Rebuild()
        {
            var builder = new CabTestBuilder();
            foreach (var folder in parsed.Folders)
                builder.AddFolder(folder.Method, [.. folder.Blocks.Select(block =>
                    CabTestBuilder.Block.Raw(block.Payload, block.Plain).Checksum(block.Checksum))]);
            foreach (var entry in parsed.Entries)
                builder.AddFile(new CabTestBuilder.Entry(entry.Name, entry.Folder, entry.Offset, entry.Length,
                    entry.Attributes, entry.Date, entry.Time));
            return builder.Field("setID", parsed.Header.SetId).Field("reserved1", parsed.Header.Reserved1)
                .Field("reserved2", parsed.Header.Reserved2).Field("reserved3", parsed.Header.Reserved3);
        }
        Assert.Equal(cabinet, Rebuild().Build());
        return Rebuild().Sign(CabSignedFixture.Build).Build();
    }

    [Fact]
    public void Windows_own_signed_cabinets_match_their_signed_digest()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("FILECAT_CAB_SYSTEM_SIGNED") != "1")
        {
            Assert.Skip("Requires the Windows system-cabinet test lane.");
            return;
        }
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string temp = Path.Combine(windows, "Temp") + Path.DirectorySeparatorChar;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        int compared = 0;
        foreach (string path in Directory.EnumerateFiles(windows, "*.cab", options))
        {
            Ct.ThrowIfCancellationRequested();
            if (path.StartsWith(temp, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var source = new FileContentSource(path);
                var report = CabInspector.Inspect(source, Ct);
                var signature = report?.Sections.FirstOrDefault(s => s.Title == "Signature");
                if (signature is null || !signature.Fields.Any(f => f.Name == "Kind")) continue;
                Assert.Equal("yes, the recorded digest matches the bytes FileCat covers",
                    signature.Fields.FirstOrDefault(f => f.Name == "Signed hash matches the file").Value);
                compared++;
            }
            catch (UnauthorizedAccessException) { }
        }
        Assert.True(compared > 0);
        TestContext.Current.TestOutputHelper?.WriteLine($"Compared {compared} Windows cabinet digests.");
    }

    internal static byte[] Expected(byte[] bytes, CabHeader header, HashAlgorithmName algorithm)
    {
        byte[] ranges = [.. bytes[..4], .. bytes[8..36], .. bytes[40..42], .. bytes[60..(int)header.CbCabinet]];
        return CryptographicOperations.HashData(algorithm, ranges);
    }
}
