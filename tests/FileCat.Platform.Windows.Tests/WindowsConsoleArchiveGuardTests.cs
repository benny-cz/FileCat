using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Archives;
using FileCat.Platform.Windows.Shell;
using FileCat.Tests;

namespace FileCat.Platform.Windows.Tests;

public sealed class WindowsConsoleArchiveGuardTests
{
    [Theory]
    [InlineData((ushort)2, true)]
    [InlineData((ushort)3, false)]
    public void Paired_worker_must_have_a_windowless_PE_apphost(ushort subsystem, bool admitted)
    {
        string image = Path.Join(Path.GetTempPath(), "filecat-worker-image-" + Guid.NewGuid().ToString("N") + ".exe");
        byte[] pe = new byte[0x200];
        pe[0] = (byte)'M'; pe[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(pe.AsSpan(0x3c), 0x80);
        pe[0x80] = (byte)'P'; pe[0x81] = (byte)'E';
        BinaryPrimitives.WriteUInt16LittleEndian(pe.AsSpan(0x80 + 20), 0xf0);
        BinaryPrimitives.WriteUInt16LittleEndian(pe.AsSpan(0x80 + 24), 0x20b);
        BinaryPrimitives.WriteUInt16LittleEndian(pe.AsSpan(0x80 + 24 + 68), subsystem);
        try
        {
            File.WriteAllBytes(image, pe);
            if (admitted) Assert.Null(WindowsConsoleArchiveGuard.Problem(image));
            else Assert.Contains("console executable", WindowsConsoleArchiveGuard.Problem(image));
        }
        finally { File.Delete(image); }
    }

    [Fact]
    public void Missing_or_malformed_worker_refuses_before_staging()
    {
        string image = Path.Join(Path.GetTempPath(), "filecat-worker-image-" + Guid.NewGuid().ToString("N") + ".exe");
        Assert.Contains("worker image", WindowsConsoleArchiveGuard.Problem(image));
        try
        {
            File.WriteAllBytes(image, [(byte)'M', (byte)'Z']);
            Assert.Contains("worker image", WindowsConsoleArchiveGuard.Problem(image));
        }
        finally { File.Delete(image); }
    }

    [Fact]
    public async Task Packaged_windowless_worker_assesses_real_TAR_inside_AppContainer()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows AppContainer lane.");
        string? folder = Environment.GetEnvironmentVariable("FILECAT_TERMINAL_WINDOWS_PACKAGE");
        if (string.IsNullOrEmpty(folder)) Assert.Skip("Supply an extracted terminal package for this qualification lane.");
        string image = Path.Join(folder!, "filecat-archive-worker.exe");
        Assert.Null(WindowsConsoleArchiveGuard.Problem(image));
        ArchiveAppContainer.ProvisionRuntimeReadAccess(folder!, "filecat-archive-worker.exe");

        byte[] payload = "terminal worker bytes"u8.ToArray();
        using var tar = new MemoryStream();
        using (var writer = new System.Formats.Tar.TarWriter(tar, leaveOpen: true))
        using (var data = new MemoryStream(payload))
            writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "owned.txt")
                { DataStream = data, ModificationTime = DateTimeOffset.UnixEpoch });
        byte[] bytes = tar.ToArray();
        ArchiveAppContainer? worker = null;
        var client = new ArchiveAssessmentClient((nonce, cpu) => worker =
            ArchiveAppContainer.StartAssessment(image, nonce, cpu, 2), protocolVersion: 2);
        try
        {
            var result = await client.AssessAsync(new(new(ArchiveWriteFormat.Tar), bytes.Length,
                Convert.ToHexString(SHA256.HashData(bytes))), () => new MemoryStream(bytes, writable: false),
                TestContext.Current.CancellationToken);
            Assert.Equal("owned.txt", Assert.Single(result.Manifest.Members).Name);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(payload)), result.Manifest.Members[0].Sha256);
            Assert.True(worker!.HasExited);
            Assert.Equal(0u, worker.ExitCode);
        }
        catch (Exception ex)
        {
            Assert.Fail($"{ex.GetType().Name}: {ex.Message}; exit={worker?.ExitCode:X8}; " +
                $"stderr={(worker is null ? "" : await worker.ErrorForQualification)}");
        }
    }

    [Fact]
    public async Task Packaged_windowless_worker_creates_and_verifies_a_real_archive_with_a_completed_journal()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows AppContainer lane.");
        if (Environment.IsPrivilegedProcess) Assert.Skip("The archive writer requires an unelevated Windows process.");
        string? folder = Environment.GetEnvironmentVariable("FILECAT_TERMINAL_WINDOWS_PACKAGE");
        if (string.IsNullOrEmpty(folder)) Assert.Skip("Supply an extracted terminal package for this qualification lane.");
        string image = Path.Join(folder!, "filecat-archive-worker.exe");
        Assert.Null(WindowsConsoleArchiveGuard.Problem(image));
        ArchiveAppContainer.ProvisionRuntimeReadAccess(folder!, "filecat-archive-worker.exe");
        string root = Path.Join(Path.GetDirectoryName(folder)!, "worker-job-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            byte[] payload = "FileCat terminal archive fixture\n"u8.ToArray();
            string source = Path.Join(root, "input.txt"), target = Path.Join(root, "out.tar"), journals = Path.Join(root, "journals");
            File.WriteAllBytes(source, payload);
            var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(), journals,
                new([WindowsArchiveJobBackend.Create(ArchiveWriteFormat.Tar, image)]));
            manager.DecisionRequested += pending => Assert.Fail("No conflict is expected: " + pending.Request.Message);
            await ArchiveNativeJobCases.Completed(manager.SubmitArchive(new(target, null,
                [new(ArchiveChangeKind.AddFile, "owned.txt", source)], Profile: new(ArchiveWriteFormat.Tar)), null));
            Assert.Equal(payload, File.ReadAllBytes(source));
            using (var stream = File.OpenRead(target))
            using (var reader = new System.Formats.Tar.TarReader(stream))
            {
                var member = reader.GetNextEntry();
                Assert.NotNull(member);
                Assert.Equal("owned.txt", member.Name);
                using var content = new MemoryStream();
                member.DataStream!.CopyTo(content);
                Assert.Equal(payload, content.ToArray());
                Assert.Null(reader.GetNextEntry());
            }
            string journal = Assert.Single(Directory.GetFiles(journals));
            Assert.Equal(ArchiveTransactionPhase.Committed,
                Assert.Single(JournalRecovery.ReadArchiveTransactions(journal).Transactions).Phase);
            Assert.Empty(JournalRecovery.Scan(journals));
            Assert.DoesNotContain(Directory.GetFileSystemEntries(root), path =>
                Path.GetFileName(path).StartsWith(".filecat-archive-", StringComparison.Ordinal));
        }
        finally { TestCleanup.DeleteTree(root); }
    }
}
