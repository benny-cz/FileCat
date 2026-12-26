using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Linux;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class LinuxBtrfsArchiveWorkerTests
{
    [Fact]
    public async Task Actual_confined_ZIP_creation_is_verified_on_the_native_fixture()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("FILECAT_ARCHIVE_LINUX_NATIVE") != "1")
            Assert.Skip("Requires an ordinary Linux user in a delegated systemd service and an explicit archive bundle.");
        string? executable = Environment.GetEnvironmentVariable("FILECAT_ARCHIVE_LINUX_APP");
        Assert.True(!string.IsNullOrEmpty(executable) && Path.IsPathFullyQualified(executable) && File.Exists(executable));
        using var temp = new TempDir();
        string root = UnixFiles.RealPath(temp.Path) ?? throw new IOException("Native fixture path unavailable.");
        File.SetUnixFileMode(root, (UnixFileMode)0x1c0);
        var changes = ArchiveNativeJobCases.Fixture(root);
        var expected = ArchiveNativeJobCases.Payloads(root);
        var profile = new ArchiveWriteProfile(ArchiveWriteFormat.Zip);
        string target = Path.Combine(root, "native.zip"), journals = Path.Combine(root, "journals");
        var backend = LinuxArchiveJobBackend.Create(ArchiveWriteFormat.Zip, executable!);
        var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(), journals, new([backend]));
        manager.DecisionRequested += pending => Assert.Fail("Unexpected ZIP review: " + pending.Request.Message);
        var job = manager.SubmitArchive(new(target, null, changes, Profile: profile));
        await ArchiveNativeJobCases.Completed(job);
        var ct = TestContext.Current.CancellationToken;
        byte[] bytes = File.ReadAllBytes(target);
        var assessor = new ArchiveAssessmentClient((nonce, cpu) => LinuxArchiveProcess.Start(executable!, nonce, cpu,
            ["archive-assess-v2", nonce.ToString("D")]), protocolVersion: 2);
        var fresh = await assessor.AssessAsync(new(profile, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes))),
            () => new MemoryStream(bytes, writable: false), ct);
        ArchiveNativeJobCases.Check(fresh.Manifest, expected);
        Assert.Empty(JournalRecovery.Scan(journals));
        Assert.Empty(Directory.GetFileSystemEntries(root, ".filecat-archive-*"));
    }
}
