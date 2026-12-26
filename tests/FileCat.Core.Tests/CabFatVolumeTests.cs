using System.Runtime.InteropServices;
using FileCat.Archives;
using FileCat.Archives.Cab;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>
/// CAB sets on a FAT32 or exFAT volume, which keeps no 128-bit file IDs and no change time (CABR-Q2). CI makes a FAT32
/// virtual disk and names its root in FILECAT_TEST_FAT_DRIVE, as for <c>FatDriveRecordTests</c>.
/// </summary>
public sealed class CabFatVolumeTests
{
    [Fact]
    public void A_set_on_a_FAT_volume_resolves_and_every_file_reads()
    {
        string? drive = Environment.GetEnvironmentVariable("FILECAT_TEST_FAT_DRIVE");
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(drive))
        {
            Assert.Skip("Set FILECAT_TEST_FAT_DRIVE to the root of a FAT32 or exFAT drive.");
            return;
        }
        string format = new DriveInfo(drive).DriveFormat;
        Assert.True(format is "FAT32" or "exFAT" or "FAT", $"FILECAT_TEST_FAT_DRIVE is on {format}.");
        string folder = Directory.CreateDirectory(Path.Combine(drive, "filecat-cab-sets", Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            for (int part = 1; part <= 4; part++)
                File.Copy(CabFixtures.Committed($"FileCat.CabSet.Mszip.{part}.cab"), Path.Combine(folder, $"FileCat.CabSet.Mszip.{part}.cab"));
            var ct = TestContext.Current.CancellationToken;
            using (var onNtfs = CabReader.Open(CabFixtures.Committed("FileCat.CabSet.Mszip.1.cab"), verifyOpened: null, ct, allowCabSiblings: true))
            using (var onFat = CabReader.Open(Path.Combine(folder, "FileCat.CabSet.Mszip.1.cab"), verifyOpened: null, ct, allowCabSiblings: true))
            {
                var warnings = new List<string>();
                var members = onFat.List(warning => warnings.Add(warning), ct).ToArray();
                Assert.Empty(warnings);
                Assert.Null(onFat.IncompleteReason);
                Assert.Equal(4, onFat.VolumePaths.Count);
                Assert.Equal(CabUiText.Fill("CAB-D-21", new Dictionary<string, object> { ["count"] = 4 }, 4), onFat.Format);
                var expected = onNtfs.List(_ => { }, ct).ToArray();
                Assert.Equal(expected.Select(member => member.Path), members.Select(member => member.Path));
                for (int i = 0; i < members.Length; i++)
                {
                    using var fat = onFat.Open(i, ct);
                    using var ntfs = onNtfs.Open(i, ct);
                    using var fatBytes = new MemoryStream();
                    using var ntfsBytes = new MemoryStream();
                    fat.CopyTo(fatBytes);
                    ntfs.CopyTo(ntfsBytes);
                    Assert.Equal(ntfsBytes.ToArray(), fatBytes.ToArray());
                }
            }
        }
        finally { Directory.Delete(Path.Combine(drive, "filecat-cab-sets"), recursive: true); }
    }

    [Fact]
    public void Corpus_R_reads_from_a_FAT_volume_through_the_provider_as_FileCat_opens_it()
    {
        // The provider's listings and reads on a FAT32 or exFAT volume, with the source identity FileCat's Windows
        // services take (FILE_ID_INFO, none where the volume has no 128-bit file IDs) and the volume's own change token:
        // every cabinet and set of corpus R, its members read in one operation each (GN-5 of the guard review record).
        string? drive = Environment.GetEnvironmentVariable("FILECAT_TEST_FAT_DRIVE");
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(drive))
        {
            Assert.Skip("Set FILECAT_TEST_FAT_DRIVE to the root of a FAT32 or exFAT drive.");
            return;
        }
        string format = new DriveInfo(drive).DriveFormat;
        Assert.True(format is "FAT32" or "exFAT" or "FAT", $"FILECAT_TEST_FAT_DRIVE is on {format}.");
        string folder = Directory.CreateDirectory(Path.Combine(drive, "filecat-cab-corpus", Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            string fixtures = Directory.CreateDirectory(Path.Combine(folder, "fixtures")).FullName;
            foreach (string file in Directory.EnumerateFiles(CabFixtures.FixtureDirectory, "*", SearchOption.AllDirectories))
            {
                string copy = Path.Combine(fixtures, Path.GetRelativePath(CabFixtures.FixtureDirectory, file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy);
            }
            string probe = Path.Combine(folder, "probe.bin");
            File.WriteAllBytes(probe, [1]);
            using (var handle = File.OpenHandle(probe))
                TestContext.Current.TestOutputHelper?.WriteLine(
                    $"{format}: file identity {FileIdentity(handle) ?? "none"}, change token {SourceChangeToken.FromHandle(handle) ?? "none"}");
            string work = Directory.CreateDirectory(Path.Combine(folder, "work")).FullName;
            var ct = TestContext.Current.CancellationToken;
            foreach (var test in CabReadCorpus.Cases(fixtures, work))
            {
                var result = CabReadCorpus.Read(test, work, ct, archives =>
                {
                    archives.GetSourceIdentity = path =>
                    {
                        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        return FileIdentity(handle);
                    };
                    archives.GetOpenedSourceIdentity = FileIdentity;
                });
                Assert.True(result.Result == "passed", $"{test.Id} {test.Path}\nOpen error: {result.OpenError}\nNotes: " +
                    $"{string.Join(" ", result.Notes)}\nWarnings: {string.Join(" ", result.Warnings)}");
            }
        }
        finally { Directory.Delete(Path.Combine(drive, "filecat-cab-corpus"), recursive: true); }
    }

    [Fact]
    public void A_7z_and_a_single_and_multipart_RAR_read_from_a_FAT_volume_through_the_provider()
    {
        // V2-09 of the guard verification record: before GN-6 the volume-token rule refused on FAT32 and exFAT every reader
        // that reports its volumes, a 7z and a single RAR too, not only cabinets. Each is listed and its two files read
        // through ArchiveProvider in one operation, with FileCat's Windows identity (none on these volumes), and the bytes
        // equal those read from the test's own volume.
        string? drive = Environment.GetEnvironmentVariable("FILECAT_TEST_FAT_DRIVE");
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(drive))
        {
            Assert.Skip("Set FILECAT_TEST_FAT_DRIVE to the root of a FAT32 or exFAT drive.");
            return;
        }
        string format = new DriveInfo(drive).DriveFormat;
        Assert.True(format is "FAT32" or "exFAT" or "FAT", $"FILECAT_TEST_FAT_DRIVE is on {format}.");
        string fixtures = Path.Combine(AppContext.BaseDirectory, "TestData", "Archives");
        string folder = Directory.CreateDirectory(Path.Combine(drive, "filecat-archive-formats", Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            string[] multipart = Directory.GetFiles(fixtures, "Rar5.multi.part*.rar");
            Assert.True(multipart.Length > 1);
            foreach (string file in new[] { Path.Combine(fixtures, "7Zip.LZMA2.7z"), Path.Combine(fixtures, "Rar5.rar") }.Concat(multipart))
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            foreach (string name in new[] { "7Zip.LZMA2.7z", "Rar5.rar", "Rar5.multi.part01.rar" })
            {
                var onFat = ReadThroughProvider(Path.Combine(folder, name));
                var elsewhere = ReadThroughProvider(Path.Combine(fixtures, name));
                Assert.Equal((40372, 45056), (onFat["jpg/test.jpg"].Length, onFat["exe/test.exe"].Length));
                Assert.Equal(elsewhere["jpg/test.jpg"], onFat["jpg/test.jpg"]);
                Assert.Equal(elsewhere["exe/test.exe"], onFat["exe/test.exe"]);
            }
        }
        finally { Directory.Delete(Path.Combine(drive, "filecat-archive-formats"), recursive: true); }
    }

    /// <summary>An archive's jpg/test.jpg and exe/test.exe, listed and read through <see cref="ArchiveProvider"/> in one
    /// read operation, with FileCat's Windows file identity.</summary>
    private static Dictionary<string, byte[]> ReadThroughProvider(string archive)
    {
        var ct = TestContext.Current.CancellationToken;
        using var spool = new TempDir();
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var archives = new ArchiveProvider(Path.Combine(spool.Path, "spool"), providers)
        {
            GetSourceIdentity = path =>
            {
                using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return FileIdentity(handle);
            },
            GetOpenedSourceIdentity = FileIdentity,
        };
        providers.Register(archives);
        try
        {
            var root = archives.GetContainerLocation(archive) ?? throw new InvalidDataException($"{archive} is no archive.");
            var operation = new ArchiveReadOperation(ct);
            var files = new Dictionary<string, byte[]>();
            foreach (var (folder, name) in new[] { ("jpg", "test.jpg"), ("exe", "test.exe") })
            {
                var location = root.WithPath(folder);
                var listed = new ListedNames();
                archives.EnumerateAsync(location, listed, ct).GetAwaiter().GetResult();
                Assert.Contains(name, listed.Names);
                using var source = ProgressiveContent.Sequential(ArchiveReadOperation.OpenContent(archives,
                    new ItemRef(location, name, EntryKind.File), operation, null, out _)) ?? throw new InvalidDataException("No content.");
                using var bytes = new MemoryStream();
                var buffer = new byte[32768];
                long offset = 0;
                for (int count; (count = source.Read(offset, buffer)) > 0; offset += count) bytes.Write(buffer, 0, count);
                files[$"{folder}/{name}"] = bytes.ToArray();
            }
            return files;
        }
        finally { archives.Release(archive); }
    }

    private sealed class ListedNames : IEnumerationSink
    {
        internal List<string> Names { get; } = [];
        public void AddBatch(ReadOnlySpan<EntryData> entries)
        {
            foreach (var entry in entries) Names.Add(entry.Name);
        }
        public void ReportIssue(LocalizedText message) => throw new InvalidDataException(message);
    }

    // FileCat's Windows file identity (ProtectedHexFile.Identity): the volume serial number and 128-bit file ID of
    // FILE_ID_INFO; none where the volume does not give them.
    private static unsafe string? FileIdentity(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        FileIdInfo info;
        if (!GetFileInformationByHandleEx(handle, 18 /* FileIdInfo */, &info, (uint)sizeof(FileIdInfo))) return null;
        return $"{info.VolumeSerial:X16}:{Convert.ToHexString(new ReadOnlySpan<byte>(info.FileId, 16))}";
    }

    private unsafe struct FileIdInfo
    {
        public ulong VolumeSerial;
        public fixed byte FileId[16];
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle handle, int infoClass,
        void* info, uint size);
}
