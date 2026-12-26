using System.Formats.Tar;
using System.IO.Compression;
using FileCat.Archives;
using FileCat.Core.Archives;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class ArchiveKindCoverageTests
{
    private const string Unrecognized = "This file is not in an archive format FileCat reads.";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Every_kind_has_an_explicit_arm()
    {
        string[] descriptions = ["TAR", "TAR, gzip-compressed", "TAR, bzip2-compressed", "TAR, xz-compressed",
            "TAR, zstd-compressed", "gzip", "bzip2", "xz", "zstd", "7z", "RAR", "disc image",
            CabUiText.Text("CAB-D-20"), CabUiText.Text("CAB-D-22")];
        using var temp = new TempDir();
        string file = temp.File("zero.bin");
        File.WriteAllBytes(file, new byte[64]);
        var provider = new ArchiveProvider(temp.Path, new ProviderRegistry());
        foreach (ArchiveKind kind in Enum.GetValues<ArchiveKind>().Append((ArchiveKind)999))
        {
            var openError = Record.Exception(() => { using var reader = ArchiveFormats.Open(file, kind, "zero.bin", null, Ct); });
            Assert.Equal(kind is ArchiveKind.Rar or ArchiveKind.SevenZip, provider.HasPasswordPreparation(ArchiveProvider.ForFile(file, kind)));
            if (!Enum.IsDefined(kind))
            {
                Assert.Throws<ArgumentOutOfRangeException>("kind", () => ArchiveFormats.Describe(kind));
                Assert.Equal(Unrecognized, Assert.IsType<InvalidDataException>(openError).Message);
                Assert.Null(ArchiveFormats.KindOf("999", "zero.bin"));
                Assert.Equal(ArchiveKind.SevenZip, ArchiveFormats.KindOf("999", "zero.7z"));
                continue;
            }

            Assert.Equal(descriptions[(int)kind], ArchiveFormats.Describe(kind));
            Assert.Equal(kind, ArchiveFormats.KindOf(kind.ToString(), "zero.bin"));
            if (kind == ArchiveKind.EmbeddedCabinets)
                Assert.Equal("FileCat found no cabinet (CAB archive) inside “zero.bin”.",
                    Assert.IsType<InvalidDataException>(openError).Message);
            else if (kind == ArchiveKind.Cab)
                Assert.Equal(CabUiText.Fill("CAB-E-NOTCAB", new Dictionary<string, object>
                    { ["detail"] = "it does not start with the cabinet signature" }), Assert.IsType<InvalidDataException>(openError).Message);
            else if (kind == ArchiveKind.DiscImage)
                Assert.Equal("This is not an ISO 9660 or UDF disc image.", Assert.IsType<InvalidDataException>(openError).Message);
            else
                Assert.NotEqual(Unrecognized, openError?.Message);
        }
    }

    [Fact]
    public async Task A_session_names_a_kind_only_by_its_exact_defined_name()
    {
        using var temp = new TempDir();
        string tarPath = Path.Combine(temp.Path, "x.tar");
        using (var file = File.Create(tarPath)) WriteTar(file);
        string renamedPath = Path.Combine(temp.Path, "x.bin");
        File.Copy(tarPath, renamedPath);
        var provider = new ArchiveProvider(temp.Path, new ProviderRegistry());
        var tar = ArchiveProvider.ForFile(tarPath);
        var renamed = ArchiveProvider.ForFile(renamedPath);
        try
        {
            var reference = await Names(tar);
            Assert.Equal(["entry.txt"], reference);
            Assert.Equal(reference, await Names(ArchiveProvider.ForFile(renamedPath, ArchiveKind.Tar)));
            foreach (string? session in new[] { "tar", " TAR", "Tar ", "0", "12", "-1", "999", "Tar, SevenZip", "Zip", "", null })
            {
                Assert.Null(ArchiveFormats.KindOf(session, renamedPath));
                Assert.Equal(ArchiveKind.Tar, ArchiveFormats.KindOf(session, tarPath));
                var unknown = new Location(Schemes.Archive, "", renamed.Container, session);
                var fromName = new Location(Schemes.Archive, "", tar.Container, session);
                Assert.Equal(Unrecognized, (await Assert.ThrowsAsync<InvalidDataException>(async () => await Names(unknown))).Message);
                Assert.False(provider.TryGetWriteTarget(unknown, out _, out _));
                Assert.True(provider.TryGetWriteTarget(fromName, out string target, out var profile));
                Assert.Equal(tarPath, target);
                Assert.Equal(ArchiveWriteFormat.Tar, profile.Format);
                Assert.Equal(reference, await Names(fromName));
                Assert.False(provider.HasPasswordPreparation(unknown));
                Assert.True(provider.HasPasswordPreparation(new Location(Schemes.Archive, "", Location.FileSystem(Path.Combine(temp.Path, "x.7z")), session)));
            }
        }
        finally
        {
            provider.Release(tarPath);
            provider.Release(renamedPath);
        }

        async Task<string[]> Names(Location location)
        {
            var sink = new NamesSink();
            await provider.EnumerateAsync(location, sink, Ct);
            return sink.Names.ToArray();
        }
    }

    [Fact]
    public void The_persisted_names_keep_their_order_and_the_two_new_ones_come_last()
    {
        Assert.Equal(["Tar", "TarGzip", "TarBzip2", "TarXz", "TarZstd", "Gzip", "Bzip2", "Xz", "Zstd",
            "SevenZip", "Rar", "DiscImage", "Cab", "EmbeddedCabinets"], Enum.GetNames<ArchiveKind>());
        Assert.Equal(Enumerable.Range(0, 14), Enum.GetValues<ArchiveKind>().Select(kind => (int)kind));
    }

    [Fact]
    public void Open_takes_a_token_and_the_existing_arms_ignore_it()
    {
        using var temp = new TempDir();
        string tar = Path.Combine(temp.Path, "x.tar"), gz = tar + ".gz", bz2 = tar + ".bz2", iso = Path.Combine(temp.Path, "x.iso");
        using (var file = File.Create(tar)) WriteTar(file);
        using (var gzip = new GZipStream(File.Create(gz), CompressionLevel.Fastest)) WriteTar(gzip);
        using (var bzip = SharpCompress.Compressors.BZip2.BZip2Stream.Create(File.Create(bz2),
            SharpCompress.Compressors.CompressionMode.Compress, false, false, false)) WriteTar(bzip);
        var cd = new DiscUtils.Iso9660.CDBuilder { UseJoliet = true };
        cd.AddFile("entry.txt", "fixture"u8.ToArray());
        cd.Build(iso);
        string fixtures = Path.Combine(AppContext.BaseDirectory, "TestData", "Archives");
        string[] paths = [tar, gz, bz2, Path.Combine(fixtures, "Tar.tar.xz"), Path.Combine(fixtures, "Tar.tar.zst"),
            gz, bz2, Path.Combine(fixtures, "Tar.tar.xz"), Path.Combine(fixtures, "Tar.tar.zst"),
            Path.Combine(fixtures, "7Zip.LZMA2.7z"), Path.Combine(fixtures, "Rar5.rar"), iso];
        for (int i = 0; i < paths.Length; i++)
        {
            ArchiveKind kind = (ArchiveKind)i;
            string path = paths[i], name = Path.GetFileName(path);
            using var original = ArchiveFormats.Open(path, kind, name);
            using var cancelled = ArchiveFormats.Open(path, kind, name, null, new CancellationToken(canceled: true));
            Assert.Equal(original.Format, cancelled.Format);
            Assert.Equal(original.List(RejectWarning, Ct).ToArray(), cancelled.List(RejectWarning, Ct).ToArray());
        }
    }

    private static void WriteTar(Stream destination)
    {
        using var tar = new TarWriter(destination, TarEntryFormat.Pax, leaveOpen: true);
        tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "entry.txt") { DataStream = new MemoryStream("fixture"u8.ToArray()) });
    }

    private static void RejectWarning(LocalizedText warning) => Assert.Fail(warning);

    private sealed class NamesSink : IEnumerationSink
    {
        internal List<string> Names { get; } = [];
        public void ReportIssue(LocalizedText message) => RejectWarning(message);
        public void AddBatch(ReadOnlySpan<EntryData> entries)
        {
            foreach (var entry in entries) Names.Add(entry.Name);
        }
    }
}
