using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Terminal.Tests;

public sealed class ArchiveMutationHostTests
{
    [Fact]
    public void A_runtime_without_archive_writers_gives_the_systems_reason_before_anything_is_written()
    {
        // Linux ARM64 and Windows ARM64 compose no archive writer. Pack's review is shown before anything is written: it
        // gave the job refusal's "... The archive was not changed." (O21 in filecat-tui, 19 December 2026).
        string root = Path.Join(Path.GetTempPath(), "filecat-archive-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var jobs = new JobManager(new PortableFileOperations(), new ProviderRegistry(), Path.Join(root, "journals"),
                ArchiveJobBackends.Empty);
            var plan = new ArchivePlan(Path.Join(root, "new.zip"), null, [], Profile: new ArchiveWriteProfile(ArchiveWriteFormat.Zip));
            string expected = ArchiveWriteRoutes.Reason(ArchiveWriteRouteRefusal.RuntimeNotQualified);
            foreach (bool fresh in new[] { false, true })
            {
                var (available, reason) = ArchiveMutationHost.Availability(jobs, plan, fresh);
                Assert.False(available);
                Assert.Equal(expected, reason);
                Assert.DoesNotContain("The archive was not changed", reason!, StringComparison.Ordinal);
            }
            Assert.False(File.Exists(plan.ArchivePath));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Installed_unix_composition_uses_release_route_and_refuses_an_unqualified_worker_before_mutation()
    {
        LinuxX64Lanes.Require("Archive writing");
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The Linux archive composition requires Linux."); return; }
        string root = Path.Join("/tmp", "filecat-archive-route-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            using var owner = new AccountMutationCoordinator(Path.Join(root, "owner"));
            var jobs = ArchiveMutationHost.CreateUnixJobs(new UnixFileOperations(), new ProviderRegistry(),
                Path.Join(root, "journals"), owner, null);
            string archive = Path.Join(root, "new.tar");
            var plan = new ArchivePlan(archive, null, [], Profile: new ArchiveWriteProfile(ArchiveWriteFormat.Tar));

            Assert.Equal("ext4", ArchiveHostRouteFacts.FileSystemOf(root));
            Assert.True(jobs.CoversArchive(plan));
            var state = jobs.ArchiveAvailability(plan);
            Assert.False(state.Available);
            Assert.False(string.IsNullOrWhiteSpace(state.Reason));
            Assert.False(File.Exists(archive));
            Assert.False(Directory.Exists(Path.Join(root, "journals")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
