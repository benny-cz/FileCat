using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Content;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.Core.Tests;

// Serial: one case installs the process-wide verifier, which an inspection elsewhere would otherwise reach.
[Collection(nameof(RootDiagnosticsCollection))]
public sealed class CabInspectorTrustTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "filecat-cab-inspector-trust", Guid.NewGuid().ToString("N"));

    public CabInspectorTrustTests() => Directory.CreateDirectory(_folder);

    private static SignatureTrustResult Checked(int embedded, int? catalog = null) =>
        new(SignatureTrustOutcome.Checked, embedded, catalog);

    private static string Status(CabTrustSituation situation, SignatureTrustResult result, bool signed = true, bool broken = false) =>
        CabInspector.TrustStatus(situation, result, signed, broken);

    [Fact]
    public void TrustStatus_is_the_pure_mapping_of_both_tables()
    {
        const int noSignature = unchecked((int)0x800B0100);
        var rows = new (int Embedded, int? Catalog, bool Signed, string Id)[]
        {
            (0, null, true, "CAB-S-01"), (0, unchecked((int)0x800B0109), true, "CAB-S-01"),
            (0, 0, true, "CAB-S-02"), (noSignature, 0, false, "CAB-S-03"),
            (noSignature, null, false, "CAB-S-04"), (unchecked((int)0x80096010), null, true, "CAB-S-05"),
            (unchecked((int)0x800B0109), null, true, "CAB-S-06"),
            (unchecked((int)0x800B010A), null, true, "CAB-S-07"),
        };
        foreach (var row in rows)
            Assert.Equal(CabUiText.Text(row.Id), Status(CabTrustSituation.Asked, Checked(row.Embedded, row.Catalog), row.Signed));

        foreach (var (code, id) in new[]
        {
            (unchecked((int)0x800B0101), "CAB-S-08a"),
            (unchecked((int)0x800B0111), "CAB-S-08c"),
            (unchecked((int)0x800B0004), "CAB-S-08d"),
        })
            Assert.Equal(CabUiText.Fill("CAB-S-08", [KeyValuePair.Create<string, object>("reason", CabUiText.Text(id))]),
                Status(CabTrustSituation.Asked, Checked(code)));

        foreach (int code in new[] { noSignature, unchecked((int)0x800B010C), unchecked((int)0x80092010) })
            Assert.Equal(CabUiText.Fill("CAB-S-09", [KeyValuePair.Create<string, object>("code", $"0x{code:X8}")]),
                Status(CabTrustSituation.Asked, Checked(code)));
        Assert.Equal(CabUiText.Fill("CAB-S-12", [KeyValuePair.Create<string, object>("code", "0x800B0109")]),
            Status(CabTrustSituation.Asked, Checked(unchecked((int)0x800B0109), 0)));

        Assert.Equal(CabUiText.Text("CAB-S-37").Replace("{reason}", "FileCat's helper for this check is not available.", StringComparison.Ordinal),
            Status(CabTrustSituation.Asked, Checked(0), signed: false));
        foreach (var (situation, signed, id) in new[]
        {
            (CabTrustSituation.NotWindows, true, "CAB-S-30"), (CabTrustSituation.NotWindows, false, "CAB-S-34"),
            (CabTrustSituation.NotALocalFile, true, "CAB-S-33"), (CabTrustSituation.NotALocalFile, false, "CAB-S-34"),
            (CabTrustSituation.NoVerifier, true, "CAB-S-35"), (CabTrustSituation.NoVerifier, false, "CAB-S-36"),
        })
        {
            Assert.Equal(CabUiText.Text(id), Status(situation, Checked(0), signed));
            Assert.Equal(CabUiText.Text(id), Status(situation, new(SignatureTrustOutcome.FileChanged, 123, 456), signed));
            Assert.Equal(CabUiText.Text("CAB-S-32"), Status(situation, Checked(0), signed, broken: true));
        }
    }

    [Fact]
    public void A_check_that_did_not_finish_gives_its_reason()
    {
        foreach (var (outcome, reason) in new[]
        {
            (SignatureTrustOutcome.TimedOut, "Windows did not answer in time."),
            (SignatureTrustOutcome.FileChanged, "the file changed during the check, or another program was writing it."),
            (SignatureTrustOutcome.Unavailable, "FileCat's helper for this check is not available."),
            (SignatureTrustOutcome.NotACabinet, "Windows does not treat this file as a cabinet."),
        })
        {
            var result = new SignatureTrustResult(outcome, 0, null);
            Assert.Equal(CabUiText.Text("CAB-S-31").Replace("{reason}", reason, StringComparison.Ordinal),
                Status(CabTrustSituation.Asked, result));
            Assert.Equal(CabUiText.Text("CAB-S-37").Replace("{reason}", reason, StringComparison.Ordinal),
                Status(CabTrustSituation.Asked, result, signed: false));
        }
    }

    [Fact]
    public void A_check_the_helper_declined_says_Windows_might_add_a_root()
    {
        // EMBEDDED_AND_SIGNATURES §3.3: the helper declines to ask Windows when a chain Windows would build needs a root it
        // might add and Windows' answer without it is not known. The embedded code is no answer of Windows: CAB-S-31 with
        // its own reason, with or without an accepted catalog; a declined catalog of a file without a signature area is
        // CAB-S-37 with the same reason.
        const string reason = "Windows might add a root certificate to this computer to check it.";
        foreach (int? catalog in new int?[] { null, 0, unchecked((int)0x800B0100) })
            Assert.Equal(CabUiText.Text("CAB-S-31").Replace("{reason}", reason, StringComparison.Ordinal),
                Status(CabTrustSituation.Asked, new(SignatureTrustOutcome.Checked, SignatureTrustAnswer.RootNotAdded, catalog)));
        Assert.Equal(CabUiText.Text("CAB-S-37").Replace("{reason}", reason, StringComparison.Ordinal),
            Status(CabTrustSituation.Asked, new(SignatureTrustOutcome.Checked, unchecked((int)0x800B0100), SignatureTrustAnswer.RootNotAdded),
                signed: false));
        Assert.Equal(unchecked((int)0xA0CA0001), SignatureTrustAnswer.RootNotAdded);
    }

    [Fact]
    public void A_check_the_helper_declined_for_a_distrusted_certificate_says_so()
    {
        // R-05 of the focused verification of the guard: where every chain that needs a root is distrusted, the helper's
        // decline (0xA0CA0002) says that a certificate is distrusted, not that Windows might add a root.
        foreach (int? catalog in new int?[] { null, 0, unchecked((int)0x800B0100) })
            Assert.Equal(CabUiText.Text("CAB-S-31").Replace("{reason}", "a certificate of the signature is distrusted on this computer.", StringComparison.Ordinal),
                Status(CabTrustSituation.Asked, new(SignatureTrustOutcome.Checked, SignatureTrustAnswer.DistrustedNotChecked, catalog)));
        Assert.Equal(CabUiText.Text("CAB-S-37").Replace("{reason}", "a certificate of its signature is distrusted on this computer.", StringComparison.Ordinal),
            Status(CabTrustSituation.Asked, new(SignatureTrustOutcome.Checked, unchecked((int)0x800B0100), SignatureTrustAnswer.DistrustedNotChecked),
                signed: false));
        Assert.Equal(unchecked((int)0xA0CA0002), SignatureTrustAnswer.DistrustedNotChecked);
    }

    [Fact]
    public void Each_row_of_the_table_after_a_Windows_check_gives_its_status()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        const int noSignature = unchecked((int)0x800B0100);
        const int badDigest = unchecked((int)0x80096010);
        var rows = new (bool Signed, int Embedded, int? Catalog)[]
        {
            (true, 0, null), (true, 0, unchecked((int)0x800B0109)), (true, 0, 0),
            (false, noSignature, 0), (false, noSignature, null), (false, noSignature, unchecked((int)0x800B0109)),
            (true, badDigest, null), (true, badDigest, 0), (true, badDigest, unchecked((int)0x800B0109)),
            (true, unchecked((int)0x800B0109), null), (true, unchecked((int)0x800B010A), null),
            (true, unchecked((int)0x800B0101), null), (true, unchecked((int)0x800B0111), null),
            (true, unchecked((int)0x800B0004), null), (true, unchecked((int)0x800B010C), null),
            (true, unchecked((int)0x80092010), null), (true, unchecked((int)0x800B0109), 0),
            (true, unchecked((int)0x800B0101), 0),
        };
        foreach (var row in rows)
        {
            var result = Checked(row.Embedded, row.Catalog);
            var verifier = new RecordingVerifier(result);
            var report = InspectFile(row.Signed ? CabFixtures.Signed() : CabFixtures.B0().Build(), verifier);
            Assert.Equal(Status(CabTrustSituation.Asked, result, row.Signed), Field(report, "Status"));
            Assert.Equal(1, verifier.Acquisitions);
            Assert.Equal(1, verifier.Checks);
        }
    }

    [Fact]
    public void Checked_without_a_lease_is_no_check_and_never_an_acceptance()
    {
        // S-04: only a lease carries Windows' answer, so "checked" with no lease reads as an unavailable helper.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        var verifier = new RecordingVerifier(Checked(0, 0), withoutLease: true);
        var report = InspectFile(CabFixtures.Signed(), verifier);
        Assert.Equal(CabUiText.Text("CAB-S-31").Replace("{reason}", "FileCat's helper for this check is not available.",
            StringComparison.Ordinal), Field(report, "Status"));
        Assert.Equal(1, verifier.Acquisitions);
        Assert.Equal(0, verifier.Checks);
        report = InspectFile(CabFixtures.B0().Build(), verifier);
        Assert.Equal(CabUiText.Text("CAB-S-37").Replace("{reason}", "FileCat's helper for this check is not available.",
            StringComparison.Ordinal), Field(report, "Status"));
        Assert.Equal(0, verifier.Checks);
    }

    [Fact]
    public void The_inspector_passes_the_hash_of_the_area_it_read()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        byte[] signed = CabFixtures.Signed();
        var header = CabHeader.Read(new CabTestSource(signed), 0, signed.Length, TestContext.Current.CancellationToken);
        var area = CabSignatureLocator.Find(header, signed.Length, out bool broken);
        Assert.False(broken);
        Assert.NotNull(area);
        var verifier = new RecordingVerifier(Checked(unchecked((int)0x800B0109)));
        InspectFile(signed, verifier);
        Assert.Equal(SHA256.HashData(signed.AsSpan((int)area!.Offset, area.Length)), verifier.AreaHash);
        Assert.Equal(1, verifier.Checks);

        verifier = new RecordingVerifier(Checked(unchecked((int)0x800B0100)));
        InspectFile(CabFixtures.B0().Build(), verifier);
        Assert.Empty(verifier.AreaHash!);
        Assert.Equal(1, verifier.Checks);
    }

    [Fact]
    public void The_lines_follow_what_is_shown()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        byte[] original = CabFixtures.Signed();
        var accepted = InspectFile(original, new RecordingVerifier(Checked(0)));
        Assert.Contains(accepted.Sections[^1].Lines, line => line.ToString().Contains("The signer, time stamp", StringComparison.Ordinal));
        Assert.Contains(accepted.Sections[^1].Lines, line => line.ToString().Contains("This compares only", StringComparison.Ordinal));
        Assert.DoesNotContain(accepted.Sections[^1].Lines, line => line.ToString().Contains("disagrees", StringComparison.Ordinal));

        byte[] changed = (byte[])original.Clone();
        var header = CabHeader.Read(new CabTestSource(changed), 0, changed.Length, TestContext.Current.CancellationToken);
        changed[header.CbCabinet - 1] ^= 1;
        var disagreement = InspectFile(changed, new RecordingVerifier(Checked(0)));
        Assert.Contains("FileCat's own comparison disagrees with Windows' result; rely on Windows' result.",
            disagreement.Sections[^1].Lines.Shown());
        disagreement = InspectFile(original, new RecordingVerifier(Checked(unchecked((int)0x80096010))));
        Assert.Contains("FileCat's own comparison disagrees with Windows' result; rely on Windows' result.",
            disagreement.Sections[^1].Lines.Shown());
        var unavailable = InspectFile(changed, new RecordingVerifier(new(SignatureTrustOutcome.Unavailable, 0, null)));
        Assert.DoesNotContain(unavailable.Sections[^1].Lines, line => line.ToString().Contains("disagrees", StringComparison.Ordinal));
    }

    [Fact]
    public void A_broken_reference_and_a_hex_overlay_do_not_start_a_check()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        byte[] broken = CabFixtures.Signed();
        BinaryPrimitives.WriteUInt32LittleEndian(broken.AsSpan(44), 17);
        var verifier = new RecordingVerifier(Checked(0));
        var report = InspectFile(broken, verifier);
        Assert.Equal(CabUiText.Text("CAB-S-32"), Field(report, "Status"));
        Assert.Equal(0, verifier.Checks);

        string path = Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".cab");
        File.WriteAllBytes(path, CabFixtures.Signed());
        using var source = new FileContentSource(path);
        using var overlay = new HexPatchOverlay(source);
        report = Assert.IsType<InspectionReport>(CabInspector.Inspect(overlay, TestContext.Current.CancellationToken,
            verifierOverride: verifier));
        Assert.Equal(CabUiText.Text("CAB-S-33"), Field(report, "Status"));
        Assert.Equal(0, verifier.Checks);
    }

    [Fact]
    public void A_broken_signature_reference_asks_nothing()
    {
        // R:ro20, four rows: a 20-byte reserve that begins 00 00 10 00, with 64 bytes after the cabinet and the offset
        // cbCabinet + 8; with offset + length 8 short of the file's end; with the length 1; with the length 4 MiB + 8 and
        // that many bytes after the cabinet.
        foreach (byte[] cabinet in new[]
        {
            BrokenReference(64, cabinetLength => (cabinetLength + 8, 56)),
            BrokenReference(64, cabinetLength => (cabinetLength, 56)),
            BrokenReference(64, cabinetLength => (cabinetLength, 1)),
            BrokenReference((4 << 20) + 8, cabinetLength => (cabinetLength, (4u << 20) + 8)),
        })
        {
            var verifier = new RecordingVerifier(Checked(0, 0));
            var report = InspectFile(cabinet, verifier);
            Assert.Equal(CabUiText.Text("CAB-S-32"), Field(report, "Status"));
            Assert.Equal(0, verifier.Checks);
            // The exact file is held before any report is built (WP-S1), so on Windows the lease is acquired before the
            // header shows the broken reference; it is released unused.
            Assert.Equal(OperatingSystem.IsWindows() ? 1 : 0, verifier.Acquisitions);
            Assert.Equal(verifier.Acquisitions, verifier.Releases);
        }

        static byte[] BrokenReference(int afterCabinet, Func<uint, (uint Offset, uint Length)> reference)
        {
            byte[] reserve = new byte[20];
            reserve[2] = 0x10;
            byte[] bytes = CabFixtures.B0().Reserve(20, 0, 0, reserve).Trailing(new byte[afterCabinet]).Build();
            var (offset, length) = reference(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)));
            // The reserve follows the 36-byte header and its three size fields: its offset and length are at 44 and 48.
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(44), offset);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(48), length);
            return bytes;
        }
    }

    [Fact]
    public void A_modified_hex_overlay_that_forwards_the_path_asks_nothing()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        var verifier = new RecordingVerifier(Checked(0, 0));
        foreach (var (bytes, signed) in new[] { (CabFixtures.Signed(), true), (CabFixtures.B0().Build(), false) })
        {
            string path = Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".cab");
            File.WriteAllBytes(path, bytes);
            using var overlay = new HexPatchOverlay(new FileContentSource(path));
            // The hex viewer's unsaved edit: the cabinet's last data byte is changed in the overlay, not in the file.
            var header = CabHeader.Read(new CabTestSource(bytes), 0, bytes.Length, TestContext.Current.CancellationToken);
            long last = header.CbCabinet - 1;
            overlay.Write(last, [(byte)(bytes[last] ^ 1)]);
            Assert.Equal(1, overlay.DirtyBytes);
            Assert.Equal(path, overlay.LocalPath);

            var report = Assert.IsType<InspectionReport>(CabInspector.Inspect(overlay, TestContext.Current.CancellationToken,
                verifierOverride: verifier));
            Assert.Equal(CabUiText.Text(signed ? "CAB-S-33" : "CAB-S-34"), Field(report, "Status"));
            // The report is about the edited bytes: FileCat's own comparison sees the change.
            if (signed) Assert.Equal(CabUiText.Text("CAB-S-21"), Field(report, "Signed hash matches the file"));

            // The same through the inspectors, as the viewer asks them for its edit source (which is no original file).
            var previous = Inspectors.TrustVerifier;
            Inspectors.TrustVerifier = verifier;
            try
            {
                report = Assert.IsType<InspectionReport>(Inspectors.Inspect(overlay, TestContext.Current.CancellationToken));
                Assert.Equal(CabUiText.Text(signed ? "CAB-S-33" : "CAB-S-34"), Field(report, "Status"));
            }
            finally { Inspectors.TrustVerifier = previous; }
        }
        Assert.Equal(0, verifier.Acquisitions);
        Assert.Equal(0, verifier.Checks);
    }

    [Fact]
    public async Task Nested_embedded_and_network_cabinets_ask_nothing()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        var verifier = new RecordingVerifier(Checked(0));
        byte[] signed = CabFixtures.Signed();

        // Inside a ZIP: the member's content is no local file.
        string zipPath = Path.Combine(_folder, "outer.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        using (var entry = zip.CreateEntry("s.cab").Open()) entry.Write(signed);
        var zipRoot = FileCat.Core.Archives.ZipProvider.ForFile(zipPath);
        var zips = new FileCat.Core.Archives.ZipProvider(Path.Combine(_folder, "spool"));
        using (var content = zips.OpenContent(new ItemRef(zipRoot, "s.cab", EntryKind.File)) ?? throw new InvalidDataException("No member."))
        {
            var report = Assert.IsType<InspectionReport>(CabInspector.Inspect(content, TestContext.Current.CancellationToken, verifierOverride: verifier));
            Assert.Equal(CabUiText.Text("CAB-S-33"), Field(report, "Status"));
        }

        // Inside a program (H:pe-overlay): the host listing's member is no local file either.
        string exe = Path.Combine(_folder, "host.exe");
        File.WriteAllBytes(exe, PeTestBuilder.Build(overlay: signed).Bytes);
        var host = FileCat.Archives.ArchiveProvider.ForFile(exe, FileCat.Archives.ArchiveKind.EmbeddedCabinets);
        var archives = new FileCat.Archives.ArchiveProvider(Path.Combine(_folder, "spool-2"), new ProviderRegistry());
        var sink = new ListingSink();
        await archives.EnumerateAsync(host, sink, TestContext.Current.CancellationToken);
        string member = Assert.Single(sink.Names);
        using (var content = archives.OpenContent(new ItemRef(host, member, EntryKind.File)) ?? throw new InvalidDataException("No member."))
        {
            var report = Assert.IsType<InspectionReport>(CabInspector.Inspect(content, TestContext.Current.CancellationToken, verifierOverride: verifier));
            Assert.Equal(CabUiText.Text("CAB-S-33"), Field(report, "Status"));
        }

        // Under a UNC path string: the decision is made on the path, before any lease is asked for.
        Assert.Equal(CabTrustSituation.NotALocalFile, CabInspector.Situation(@"\\server\share\s.cab", verifier));
        Assert.Equal(CabUiText.Text("CAB-S-33"), Status(CabTrustSituation.NotALocalFile, Checked(0)));
        Assert.Equal(CabUiText.Text("CAB-S-34"), Status(CabTrustSituation.NotALocalFile, Checked(0), signed: false));
        Assert.Equal(CabTrustSituation.Asked, CabInspector.Situation(Path.Combine(_folder, "s.cab"), verifier));
        Assert.Equal(0, verifier.Acquisitions);
        Assert.Equal(0, verifier.Checks);
    }

    [Fact]
    public void Listing_copying_and_testing_never_ask_the_verifier()
    {
        var verifier = new RecordingVerifier(Checked(0));
        var previous = Inspectors.TrustVerifier;
        Inspectors.TrustVerifier = verifier;
        try
        {
            using var holder = new CabProviderFixture(CabFixtures.Signed());
            Assert.NotEmpty(holder.List(holder.Root).Entries);
            Assert.Equal(0, verifier.Acquisitions);
            Assert.NotEmpty(holder.Read(holder.Root, "a.txt"));
            Assert.Equal(0, verifier.Acquisitions);
            var report = holder.Archives.Test(holder.Path, null, TestContext.Current.CancellationToken);
            Assert.Equal(2, report.Checked);
            Assert.Equal(0, verifier.Acquisitions);
            Assert.Equal(0, verifier.Checks);
        }
        finally { Inspectors.TrustVerifier = previous; }
    }

    private sealed class ListingSink : IEnumerationSink
    {
        internal List<string> Names { get; } = [];
        public void AddBatch(ReadOnlySpan<EntryData> entries) { foreach (var entry in entries) Names.Add(entry.Name); }
        public void ReportIssue(LocalizedText message) { }
    }

    [Fact]
    public void A_cabinet_the_helper_finds_on_no_local_volume_gives_the_state_of_one_that_is_not_local()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        // The verifier is asked and finds the cabinet on no local volume (behind a remote junction, for one): it gives no
        // lease and the outcome NotLocal, and the state is that of a cabinet that is no local file: CAB-S-33, or CAB-S-34
        // without a signature.
        var refused = new RecordingVerifier(Checked(0), refusal: SignatureTrustOutcome.NotLocal);
        Assert.Equal(CabUiText.Text("CAB-S-33"), Field(InspectFile(CabFixtures.Signed(), refused), "Status"));
        Assert.Equal(CabUiText.Text("CAB-S-34"), Field(InspectFile(CabFixtures.B0().Build(), refused), "Status"));
        Assert.Equal(2, refused.Acquisitions);
        Assert.Equal(0, refused.Checks);
        // The mapping gives the same for the outcome as a lease's answer.
        var notLocal = new SignatureTrustResult(SignatureTrustOutcome.NotLocal, 0, null);
        Assert.Equal(CabUiText.Text("CAB-S-33"), Status(CabTrustSituation.Asked, notLocal));
        Assert.Equal(CabUiText.Text("CAB-S-34"), Status(CabTrustSituation.Asked, notLocal, signed: false));
    }

    private InspectionReport InspectFile(byte[] bytes, RecordingVerifier verifier)
    {
        string path = Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".cab");
        File.WriteAllBytes(path, bytes);
        using var source = new FileContentSource(path);
        return Assert.IsType<InspectionReport>(CabInspector.Inspect(source, TestContext.Current.CancellationToken,
            verifierOverride: verifier));
    }

    private static string? Field(InspectionReport report, string name) =>
        report.Sections.Single(section => section.Title == "Signature").Fields.Single(field => field.Name == name).Value;

    private sealed class RecordingVerifier(SignatureTrustResult result, bool withoutLease = false,
        SignatureTrustOutcome? refusal = null) : ISignatureTrustVerifier
    {
        public int Acquisitions { get; private set; }
        public int Checks { get; private set; }
        public int Releases { get; private set; }
        public byte[]? AreaHash { get; private set; }

        public ICabTrustLease? TryAcquire(FileContentSource source, CancellationToken ct, out SignatureTrustOutcome failure)
        {
            Acquisitions++;
            if (refusal is { } outcome)
            {
                failure = outcome;
                return null;
            }
            failure = SignatureTrustOutcome.Checked;
            return withoutLease ? null : new Lease(this, result);
        }

        private sealed class Lease(RecordingVerifier owner, SignatureTrustResult result) : ICabTrustLease
        {
            public SignatureTrustResult Verify(ReadOnlyMemory<byte> signatureAreaSha256, CancellationToken ct)
            {
                owner.Checks++;
                owner.AreaHash = signatureAreaSha256.ToArray();
                return result;
            }
            public void Dispose() => owner.Releases++;
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
