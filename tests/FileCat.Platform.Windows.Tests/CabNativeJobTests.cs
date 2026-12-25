using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Archives;
using FileCat.Platform.Windows.Shell;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Platform.Windows.Tests;

public sealed class CabNativeJobTests
{
    [Theory, MemberData(nameof(CabNativeJobCases.CreationProfiles), MemberType = typeof(CabNativeJobCases))]
    public async Task Native_jobs_create_a_cabinet_of_each_method_and_publish_it(ArchiveWriteProfile profile)
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("FILECAT_ARCHIVE_TXF_NATIVE") != "1")
            Assert.Skip("Explicit Windows native CAB job lane.");
        string? assets = Environment.GetEnvironmentVariable("FILECAT_ARCHIVE_APP_ASSETS");
        Assert.True(assets is not null && Path.IsPathFullyQualified(assets));
        ArchiveAppContainer.ProvisionRuntimeReadAccess(assets!);
        string executable = Path.Combine(assets!, "FileCat.exe");
        string root = Directory.CreateTempSubdirectory("filecat-cab-native-").FullName;
        var ct = TestContext.Current.CancellationToken;
        try
        {
            string source = Path.Combine(root, "source.bin");
            byte[] payload = CabNativeJobCases.CreationPayload();
            File.WriteAllBytes(source, payload);
            File.SetLastWriteTimeUtc(source, DateTime.UnixEpoch.AddSeconds(1700000000));
            string target = Path.Combine(root, "created.cab");
            var backend = WindowsArchiveJobBackend.Create(ArchiveWriteFormat.Cab, executable);
            var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(),
                Path.Combine(root, "journals"), new([backend]));
            manager.DecisionRequested += pending => Assert.Fail("Creation should need no review: " + pending.Request.Message);
            var job = manager.SubmitArchive(new(target, null,
                [new(ArchiveChangeKind.AddFile, "source.bin", source)], Profile: profile), null);
            await ArchiveNativeJobCases.Completed(job);
            Assert.Contains("CAB folder", job.Summary, StringComparison.Ordinal);
            byte[] output = File.ReadAllBytes(target);
            var assessor = new ArchiveAssessmentClient(
                (nonce, cpu) => ArchiveAppContainer.StartAssessment(executable, nonce, cpu, 2), protocolVersion: 2);
            var fresh = await assessor.AssessAsync(new(profile, output.Length,
                Convert.ToHexString(SHA256.HashData(output))), () => new MemoryStream(output, false), ct);
            var member = Assert.Single(fresh.Manifest.Members);
            Assert.Equal("source.bin", member.Name);
            Assert.Equal(payload.Length, member.Length);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(payload)), member.Sha256);
            Assert.Equal(new[] { "created.cab", "source.bin" },
                Directory.GetFiles(root).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        }
        finally { TestCleanup.DeleteTree(root); }
    }

    [Theory]
    [InlineData("add")]
    [InlineData("replace")]
    [InlineData("rename")]
    [InlineData("delete")]
    public async Task Native_jobs_add_replace_rename_and_delete_in_a_cabinet(string operation)
    {
        string executable = NativeExecutable();
        string root = Directory.CreateTempSubdirectory("filecat-cab-update-").FullName;
        var ct = TestContext.Current.CancellationToken;
        try
        {
            string target = Path.Combine(root, "mixed.cab");
            File.WriteAllBytes(target, CabNativeJobCases.MixedCabinet());
            string source = Path.Combine(root, "update.bin");
            File.WriteAllBytes(source, CabNativeJobCases.UpdatePayload());
            File.SetLastWriteTimeUtc(source, DateTime.UnixEpoch.AddSeconds(1700000000));
            var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
            var backend = WindowsArchiveJobBackend.Create(ArchiveWriteFormat.Cab, executable);
            var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(),
                Path.Combine(root, "journals"), new([backend]));
            manager.DecisionRequested += pending => Assert.Fail("This update should need no review: " + pending.Request.Message);
            var reviewed = await manager.ReviewArchiveUpdateAsync(target, profile, null, ct);
            var originalWitnesses = reviewed.Assessment.FolderWitnesses!;
            var plan = reviewed.CreatePlan([CabNativeJobCases.UpdateChange(operation, source)]);
            var job = manager.SubmitArchive(plan, null);
            await ArchiveNativeJobCases.Completed(job);
            Assert.Contains("CAB folder", job.Summary, StringComparison.Ordinal);
            byte[] output = File.ReadAllBytes(target);
            var assessor = new ArchiveAssessmentClient(
                (nonce, cpu) => ArchiveAppContainer.StartAssessment(executable, nonce, cpu, 2), protocolVersion: 2);
            var fresh = await assessor.AssessAsync(new(profile, output.Length, Hash(output)),
                () => new MemoryStream(output, false), ct);
            var expected = CabNativeJobCases.ExpectedUpdate(operation);
            var files = fresh.Manifest.Members.Where(member => member.Type == ArchiveMemberType.File).ToArray();
            Assert.Equal(expected.Count, files.Length);
            foreach (var item in expected)
                Assert.Contains(files, file => file.Name == item.Key && file.Sha256 == Hash(item.Value));
            for (int folder = 0; folder < 3; folder++)
            {
                bool reencoded = operation == "replace" && folder == 0 || operation == "delete" && folder == 2;
                if (reencoded) Assert.NotEqual(originalWitnesses[folder].Sha256, fresh.FolderWitnesses![folder].Sha256);
                else Assert.Equal(originalWitnesses[folder].Sha256, fresh.FolderWitnesses![folder].Sha256);
            }
        }
        finally { TestCleanup.DeleteTree(root); }
    }

    [Fact]
    public async Task A_move_without_omitted_directories_keeps_the_existing_move_summary()
    {
        string executable = NativeExecutable();
        string root = Directory.CreateTempSubdirectory("filecat-cab-move-").FullName;
        var ct = TestContext.Current.CancellationToken;
        try
        {
            string first = Path.Combine(root, "first.txt"), second = Path.Combine(root, "second.txt");
            string folder = Path.Combine(root, "folder"), third = Path.Combine(folder, "third.txt");
            Directory.CreateDirectory(folder);
            foreach (string path in new[] { first, second, third })
            {
                File.WriteAllText(path, Path.GetFileName(path));
                File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch.AddSeconds(1700000000));
            }
            var backend = WindowsArchiveJobBackend.Create(ArchiveWriteFormat.Cab, executable);
            var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(),
                Path.Combine(root, "journals"), new([backend]));
            manager.DecisionRequested += pending => Assert.Fail("A complete move should need no review: " + pending.Request.Message);
            string target = Path.Combine(root, "moved.cab");
            var job = manager.SubmitArchive(new(target, null,
                [new(ArchiveChangeKind.AddFile, "first.txt", first),
                 new(ArchiveChangeKind.AddFile, "second.txt", second),
                 new(ArchiveChangeKind.AddFolder, "folder", folder)],
                Profile: ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored)) { MoveSources = true }, null);
            await ArchiveNativeJobCases.Completed(job);
            Assert.Equal([0, 1, 2], job.CompletedRootIndices);
            Assert.False(File.Exists(first));
            Assert.False(File.Exists(second));
            Assert.False(File.Exists(third));
            Assert.False(Directory.Exists(folder));
            Assert.StartsWith("Archive saved; moved: 3 original files and 1 folder. Cabinet: ",
                job.Summary, StringComparison.Ordinal);
            Assert.Contains("CAB folder", job.Summary, StringComparison.Ordinal);
            Assert.DoesNotContain("left where", job.Summary, StringComparison.Ordinal);
            Assert.Empty(job.Issues);
        }
        finally { TestCleanup.DeleteTree(root); }
    }

    [Fact]
    public async Task Packed_files_carry_their_attributes()
    {
        string executable = NativeExecutable();
        string root = Directory.CreateTempSubdirectory("filecat-cab-attributes-").FullName;
        try
        {
            (string Name, FileAttributes Attributes, ushort Cab)[] rows =
            [
                ("readonly.txt", FileAttributes.ReadOnly | FileAttributes.Archive, 0x21),
                ("hidden.txt", FileAttributes.Hidden | FileAttributes.Archive, 0x22),
                ("system.txt", FileAttributes.System | FileAttributes.Archive, 0x24),
                ("archive.txt", FileAttributes.Archive, 0x20),
                ("all.txt", FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive, 0x27),
                ("normal.txt", FileAttributes.Normal, 0x00),
            ];
            var changes = new List<ArchiveChange>();
            foreach (var row in rows)
            {
                string source = Path.Combine(root, row.Name);
                File.WriteAllText(source, row.Name);
                File.SetLastWriteTimeUtc(source, DateTime.UnixEpoch.AddSeconds(1700000000));
                File.SetAttributes(source, row.Attributes);
                changes.Add(new(ArchiveChangeKind.AddFile, row.Name, source));
            }
            var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(),
                Path.Combine(root, "journals"), new([WindowsArchiveJobBackend.Create(ArchiveWriteFormat.Cab, executable)]));
            manager.DecisionRequested += pending => Assert.Fail("Ordinary source attributes need no review: " + pending.Request.Message);
            string target = Path.Combine(root, "attributes.cab");
            var job = manager.SubmitArchive(new(target, null, changes,
                Profile: ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored)), null);
            await ArchiveNativeJobCases.Completed(job);
            var attributes = CabNativeJobCases.CabFileAttributes(File.ReadAllBytes(target));
            Assert.Equal(rows.Length, attributes.Count);
            foreach (var row in rows) Assert.Equal(row.Cab, attributes[row.Name]);
        }
        finally
        {
            foreach (string path in Directory.EnumerateFiles(root)) File.SetAttributes(path, FileAttributes.Normal);
            TestCleanup.DeleteTree(root);
        }
    }

    [Fact]
    public async Task A_job_whose_incoming_files_were_all_skipped_adds_nothing()
    {
        string executable = NativeExecutable();
        string root = Directory.CreateTempSubdirectory("filecat-cab-skip-").FullName;
        var ct = TestContext.Current.CancellationToken;
        try
        {
            string target = Path.Combine(root, "original.cab");
            byte[] original = CabNativeJobCases.MixedCabinet();
            File.WriteAllBytes(target, original);
            string incoming = Path.Combine(root, "incoming.txt");
            File.WriteAllText(incoming, "skipped source");
            File.SetLastWriteTimeUtc(incoming, DateTime.UnixEpoch.AddSeconds(1700000000));
            string empty = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName;
            var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
            var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(),
                Path.Combine(root, "journals"), new([WindowsArchiveJobBackend.Create(ArchiveWriteFormat.Cab, executable)]));
            manager.DecisionRequested += pending => Assert.Fail("An all-skipped CAB job should ask no question: " + pending.Request.Message);
            var reviewed = await manager.ReviewArchiveUpdateAsync(target, profile, null, ct);
            var plan = reviewed.CreatePlan([new(ArchiveChangeKind.AddFile, "m/one.bin", incoming),
                new(ArchiveChangeKind.AddFolder, "empty", empty)]) with
            { AddConflictPolicy = ArchiveAddConflictPolicy.Skip };
            var job = manager.SubmitArchive(plan, null);
            await Wait(job, ct);
            Assert.Equal("Nothing was added; 1 incoming entry skipped. The cabinet and originals were kept.", job.Summary);
            Assert.Equal(original, File.ReadAllBytes(target));
            Assert.True(File.Exists(incoming));
            Assert.True(Directory.Exists(empty));
            Assert.Empty(Directory.GetDirectories(root, ArchiveExchangeUpdateFacts.PrivateDirectoryPrefix + "*"));
        }
        finally { TestCleanup.DeleteTree(root); }
    }

    [Theory]
    [InlineData("add")]
    [InlineData("replace")]
    [InlineData("rename")]
    [InlineData("delete")]
    public async Task A_signed_update_asks_before_publishing_an_unsigned_cabinet(string operation)
    {
        string executable = NativeExecutable();
        string root = Directory.CreateTempSubdirectory("filecat-cab-signed-").FullName;
        var ct = TestContext.Current.CancellationToken;
        try
        {
            string target = Path.Combine(root, "signed.cab");
            byte[] original = new CabTestBuilder().AddFolder(0, Block.Stored("hello"u8.ToArray()))
                .AddFile("a.txt", 0, 0, 5).Sign(CabSignedFixture.Build).Build();
            File.WriteAllBytes(target, original);
            string source = Path.Combine(root, "new.txt");
            File.WriteAllText(source, "added after consent");
            File.SetLastWriteTimeUtc(source, DateTime.UnixEpoch.AddSeconds(1700000000));
            var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
            var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(),
                Path.Combine(root, "journals"), new([WindowsArchiveJobBackend.Create(ArchiveWriteFormat.Cab, executable)]));
            var requests = new List<ConfirmRequest>();
            bool proceed = false;
            manager.DecisionRequested += pending =>
            {
                requests.Add(Assert.IsType<ConfirmRequest>(pending.Request));
                pending.Resolve(new Decision(proceed ? DecisionAction.Proceed : DecisionAction.CancelJob));
            };
            var reviewed = await manager.ReviewArchiveUpdateAsync(target, profile, null, ct);
            ArchiveChange change = operation switch
            {
                "add" => new(ArchiveChangeKind.AddFile, "new.txt", source),
                "replace" => new(ArchiveChangeKind.Replace, "a.txt", source),
                "rename" => new(ArchiveChangeKind.Rename, "a.txt", NewMemberPath: "renamed.txt"),
                "delete" => new(ArchiveChangeKind.Delete, "a.txt"),
                _ => throw new ArgumentOutOfRangeException(nameof(operation)),
            };
            var plan = reviewed.CreatePlan([change]);
            var canceled = manager.SubmitArchive(plan, null);
            await Wait(canceled, ct);
            Assert.Equal(JobState.Canceled, canceled.State);
            Assert.Equal(original, File.ReadAllBytes(target));
            Assert.Single(requests);
            Assert.StartsWith("archive-cab-signature-", requests[0].ConfirmClass, StringComparison.Ordinal);
            Assert.Equal(DecisionAction.CancelJob, requests[0].InitialAction);

            proceed = true;
            requests.Clear();
            await ArchiveNativeJobCases.Completed(manager.SubmitArchive(plan, null));
            Assert.Single(requests);
            byte[] output = File.ReadAllBytes(target);
            Assert.NotEqual(original, output);
            Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(output.AsSpan(30)));
            var assessor = new ArchiveAssessmentClient(
                (nonce, cpu) => ArchiveAppContainer.StartAssessment(executable, nonce, cpu, 2), protocolVersion: 2);
            var fresh = await assessor.AssessAsync(new(profile, output.Length, Hash(output)),
                () => new MemoryStream(output, false), ct);
            string[] expectedNames = operation switch
            {
                "add" => ["a.txt", "new.txt"],
                "replace" => ["a.txt"],
                "rename" => ["renamed.txt"],
                "delete" => Array.Empty<string>(),
                _ => throw new ArgumentOutOfRangeException(nameof(operation)),
            };
            Assert.Equal(expectedNames, fresh.Manifest.Members.Select(member => member.Name).Order(StringComparer.Ordinal));
            if (operation is "add" or "replace")
                Assert.Contains(fresh.Manifest.Members, member => member.Name == (operation == "add" ? "new.txt" : "a.txt") &&
                    member.Sha256 == Hash("added after consent"u8));
        }
        finally { TestCleanup.DeleteTree(root); }
    }

    [Fact]
    public async Task A_refused_set_source_ends_the_job_with_CAB_wording()
    {
        string executable = NativeExecutable();
        string root = Directory.CreateTempSubdirectory("filecat-cab-refused-").FullName;
        var ct = TestContext.Current.CancellationToken;
        try
        {
            string target = Path.Combine(root, "part1.cab");
            byte[] original = new CabTestBuilder().AddFolder(0, Block.Stored([1]))
                .AddFile("a.txt", 0, 0, 1).Set(13, 0, null, "", "next.cab", "disk").Build();
            File.WriteAllBytes(target, original);
            var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
            var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(),
                Path.Combine(root, "journals"), new([WindowsArchiveJobBackend.Create(ArchiveWriteFormat.Cab, executable)]));
            var refusal = await Assert.ThrowsAsync<ArchiveWriteException>(() =>
                manager.ReviewArchiveUpdateAsync(target, profile, null, ct));
            Assert.Equal(CabUiText.Refusal("CAB-RO-01"), ArchiveWriteMessages.Attached(refusal));
            ArchiveFileObservation native;
            using (var directory = WindowsArchiveDirectory.Open(root))
            using (var file = directory.OpenSource(Path.GetFileName(target)))
                native = ((IArchiveRetainedFile)file).Observe(ct);
            var plan = new ArchivePlan(target, ArchiveBaseline.Of(target), [], Profile: profile) { NativeBaseline = native };
            var job = manager.SubmitArchive(plan, null);
            await Wait(job, ct);
            Assert.Equal(JobState.Failed, job.State);
        Assert.Contains(job.Issues, issue => issue.Message.ToString().Contains(CabUiText.Refusal("CAB-RO-01"), StringComparison.Ordinal));
            Assert.Equal(original, File.ReadAllBytes(target));
        }
        finally { TestCleanup.DeleteTree(root); }
    }

    private static string NativeExecutable()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("FILECAT_ARCHIVE_TXF_NATIVE") != "1")
            Assert.Skip("Explicit Windows native CAB job lane.");
        string? assets = Environment.GetEnvironmentVariable("FILECAT_ARCHIVE_APP_ASSETS");
        Assert.True(assets is not null && Path.IsPathFullyQualified(assets));
        ArchiveAppContainer.ProvisionRuntimeReadAccess(assets!);
        return Path.Combine(assets!, "FileCat.exe");
    }

    private static async Task Wait(Job job, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(120));
        while (!job.State.IsFinished()) await Task.Delay(10, deadline.Token);
    }

    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
