using System.Text;
using FileCat.App.Views;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.App.Tests;

public sealed class ChecksumManifestOutputTests
{
    [Fact]
    public async Task Windows_new_manifest_is_atomic_and_an_unapproved_existing_name_is_preserved()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("The native clear-file output route is Windows-only."); return; }
        var cancellation = TestContext.Current.CancellationToken;
        string root = Directory.CreateTempSubdirectory("filecat-checksum-win-").FullName;
        try
        {
            var jobs = new JobManager(new PortableFileOperations(), new ProviderRegistry(), root);
            string target = Path.Join(root, "checksums.sha256");
            string content = "aabbcc  žluťoučký.txt\n";
            await OperationDialogs.SaveManifestContentAsync(target, content, jobs, replaceApproved: false,
                cancellation: cancellation);
            Assert.Equal(Encoding.UTF8.GetBytes(content), File.ReadAllBytes(target));
            await Assert.ThrowsAsync<IOException>(() => OperationDialogs.SaveManifestContentAsync(
                target, "replacement\n", jobs, replaceApproved: false, cancellation: cancellation));
            Assert.Equal(Encoding.UTF8.GetBytes(content), File.ReadAllBytes(target));
            await OperationDialogs.SaveManifestContentAsync(target, "approved replacement\n", jobs,
                replaceApproved: true, cancellation: cancellation);
            Assert.Equal(Encoding.UTF8.GetBytes("approved replacement\n"), File.ReadAllBytes(target));
            Assert.Equal([target], Directory.GetFiles(root));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Linux_manifest_claims_only_a_free_name_under_the_account_owner()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The held-directory manifest route is Linux-only."); return; }
        var cancellation = TestContext.Current.CancellationToken;
        string root = Path.Join("/tmp", "filecat-checksum-manifest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string coordination = Path.Join(root, "coordination");
            Directory.CreateDirectory(coordination, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            string journals = Path.Join(root, "journals");
            Directory.CreateDirectory(journals);
            using var owner = new AccountMutationCoordinator(coordination);
            using var peer = new AccountMutationCoordinator(coordination);
            var providers = new ProviderRegistry();
            providers.Register(new LocalFileSystemProvider());
            var jobs = JobManager.WithMutationOwner(new UnixFileOperations(), providers, journals, owner);
            string target = Path.Join(root, "checksums.sha256");
            string content = "aabbcc  žluťoučký.txt\n";
            await OperationDialogs.SaveManifestContentAsync(target, content, jobs, replaceApproved: false,
                cancellation: cancellation);
            Assert.Equal(Encoding.UTF8.GetBytes(content), File.ReadAllBytes(target));

            await Assert.ThrowsAsync<IOException>(() => OperationDialogs.SaveManifestContentAsync(
                target, "replacement\n", jobs, replaceApproved: true, cancellation: cancellation));
            Assert.Equal(Encoding.UTF8.GetBytes(content), File.ReadAllBytes(target));
            Assert.Equal([target], Directory.GetFiles(root));

            string blocked = Path.Join(root, "blocked.sha256");
            using (var held = peer.TryAcquire())
            {
                Assert.NotNull(held);
                await Assert.ThrowsAsync<IOException>(() => OperationDialogs.SaveManifestContentAsync(
                    blocked, content, jobs, replaceApproved: false, cancellation: cancellation));
                Assert.False(File.Exists(blocked));
            }
            string linked = Path.Join(root, "linked.sha256");
            File.CreateSymbolicLink(linked, target);
            await Assert.ThrowsAsync<IOException>(() => OperationDialogs.SaveManifestContentAsync(
                linked, "replacement\n", jobs, replaceApproved: false, cancellation: cancellation));
            Assert.Equal(Encoding.UTF8.GetBytes(content), File.ReadAllBytes(target));
            Assert.Equal([target], Directory.GetFiles(root).Where(file => file != linked));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
