using System.Security.Cryptography;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;

namespace FileCat.Platform.Windows.Tests;

public sealed class BoundReplacementTests
{
    [Fact]
    public void Reviewed_move_replace_restores_the_old_target_if_source_is_substituted_after_retirement()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows object-bound rename required.");
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "filecat-bound-move-replace-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var files = new WindowsFileOperations();
            string from = Directory.CreateDirectory(Path.Combine(root, "from")).FullName;
            string to = Directory.CreateDirectory(Path.Combine(root, "to")).FullName;
            string source = Path.Combine(from, "item.bin"), target = Path.Combine(to, "item.bin");
            string retiredSource = Path.Combine(from, "original.bin");
            byte[] incoming = [(byte)'I', 0, (byte)'i'];
            byte[] old = [(byte)'O', 0, (byte)'o'];
            byte[] substitute = [(byte)'S', 0, (byte)'s'];
            File.WriteAllBytes(source, incoming);
            File.WriteAllBytes(target, old);
            var binding = new ReviewedMoveBinding(files.GetFileIdentity(source)!, files.GetFileIdentity(from)!,
                files.GetFileIdentity(to)!);
            var result = files.ReplaceReviewedCore(source, target, files.GetFileIdentity(target),
                Convert.ToHexString(SHA256.HashData(old)), old.Length, TestContext.Current.CancellationToken,
                afterRetire: () =>
                {
                    File.Move(source, retiredSource);
                    File.WriteAllBytes(source, substitute);
                }, reviewedMove: binding);
            Assert.NotNull(result);
            Assert.False(result.Published);
            Assert.Null(result.RetainedPath);
            Assert.Equal(old, File.ReadAllBytes(target));
            Assert.Equal(substitute, File.ReadAllBytes(source));
            Assert.Equal(incoming, File.ReadAllBytes(retiredSource));
            Assert.Empty(Directory.GetFiles(to, ".filecat-replaced-*.bak"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Reviewed_move_replace_refuses_a_changed_destination_folder_before_retirement()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows object-bound rename required.");
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "filecat-bound-move-parent-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var files = new WindowsFileOperations();
            string from = Directory.CreateDirectory(Path.Combine(root, "from")).FullName;
            string to = Directory.CreateDirectory(Path.Combine(root, "to")).FullName;
            string source = Path.Combine(from, "item.bin"), target = Path.Combine(to, "item.bin");
            byte[] incoming = [(byte)'I', 0, (byte)'i'];
            byte[] old = [(byte)'O', 0, (byte)'o'];
            File.WriteAllBytes(source, incoming);
            File.WriteAllBytes(target, old);
            var binding = new ReviewedMoveBinding(files.GetFileIdentity(source)!, files.GetFileIdentity(from)!,
                files.GetFileIdentity(to)!);
            Directory.Move(to, to + ".reviewed");
            Directory.CreateDirectory(to);
            File.WriteAllBytes(target, old);
            var result = files.ReplaceReviewedMoveIdentified(source, target, files.GetFileIdentity(target),
                Convert.ToHexString(SHA256.HashData(old)), old.Length, binding, TestContext.Current.CancellationToken);
            Assert.NotNull(result);
            Assert.False(result.Published);
            Assert.Equal(old, File.ReadAllBytes(target));
            Assert.Equal(incoming, File.ReadAllBytes(source));
            Assert.Empty(Directory.GetFiles(to, ".filecat-replaced-*.bak"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Unchanged_target_is_replaced_and_same_metadata_substitute_survives()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows object-bound rename required.");
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "filecat-bound-replace-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var files = new WindowsFileOperations();
            string target = Path.Combine(root, "target.bin");
            string source = Path.Combine(root, "source.bin");
            byte[] a = Enumerable.Repeat((byte)'A', 4096).ToArray();
            byte[] b = Enumerable.Repeat((byte)'B', 4096).ToArray();
            byte[] incoming = Enumerable.Repeat((byte)'I', 4096).ToArray();
            File.WriteAllBytes(target, a);
            File.WriteAllBytes(source, incoming);
            string identity = Assert.IsType<string>(files.GetFileIdentity(target));
            string digest = Convert.ToHexString(SHA256.HashData(a));
            var accepted = files.ReplaceReviewed(source, target, identity, digest, a.Length, TestContext.Current.CancellationToken);
            Assert.NotNull(accepted);
            Assert.True(accepted.Published, accepted.Reason);
            Assert.Null(accepted.RetainedPath);
            Assert.Equal(incoming, File.ReadAllBytes(target));
            Assert.False(File.Exists(source));

            File.WriteAllBytes(target, a);
            File.WriteAllBytes(source, incoming);
            identity = Assert.IsType<string>(files.GetFileIdentity(target));
            DateTime stamp = File.GetLastWriteTimeUtc(target);
            string retired = Path.Combine(root, "retired-A.bin");
            File.Move(target, retired);
            File.WriteAllBytes(target, b);
            File.SetLastWriteTimeUtc(target, stamp);
            var refused = files.ReplaceReviewed(source, target, identity, digest, a.Length, TestContext.Current.CancellationToken);
            Assert.NotNull(refused);
            Assert.False(refused.Published);
            Assert.True(refused.Changed);
            Assert.Equal(b, File.ReadAllBytes(target));
            Assert.Equal(incoming, File.ReadAllBytes(source));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void A_new_destination_in_the_final_publication_window_survives()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows object-bound rename required.");
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "filecat-bound-publish-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var files = new WindowsFileOperations();
            string target = Path.Combine(root, "target.bin");
            string source = Path.Combine(root, "source.bin");
            byte[] a = Enumerable.Repeat((byte)'A', 4096).ToArray();
            byte[] b = Enumerable.Repeat((byte)'B', 4096).ToArray();
            byte[] incoming = Enumerable.Repeat((byte)'I', 4096).ToArray();
            File.WriteAllBytes(target, a);
            File.WriteAllBytes(source, incoming);
            string identity = Assert.IsType<string>(files.GetFileIdentity(target));
            var result = files.ReplaceReviewedCore(source, target, identity,
                Convert.ToHexString(SHA256.HashData(a)), a.Length, TestContext.Current.CancellationToken,
                afterRetire: () => File.WriteAllBytes(target, b));
            Assert.NotNull(result);
            Assert.False(result.Published);
            Assert.NotNull(result.RetainedPath);
            Assert.Equal(b, File.ReadAllBytes(target));
            Assert.Equal(a, File.ReadAllBytes(result.RetainedPath));
            Assert.Equal(incoming, File.ReadAllBytes(source));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void A_cancel_after_retirement_reports_the_original_at_its_recovery_name()
    {
        // Review finding W9 of f134ba37: canceled after the original was moved aside, and unable to return it to its name
        // (here a new file took it), the replacement was reported as refused before any change, and the original's
        // recovery name survived only in the message.
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows object-bound rename required.");
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "filecat-bound-cancel-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var files = new WindowsFileOperations();
            string target = Path.Combine(root, "target.bin"), source = Path.Combine(root, "source.bin");
            byte[] a = Enumerable.Repeat((byte)'A', 4096).ToArray(), b = Enumerable.Repeat((byte)'B', 4096).ToArray();
            File.WriteAllBytes(target, a);
            File.WriteAllBytes(source, Enumerable.Repeat((byte)'I', 4096).ToArray());
            string identity = Assert.IsType<string>(files.GetFileIdentity(target));
            var result = files.ReplaceReviewedCore(source, target, identity,
                Convert.ToHexString(SHA256.HashData(a)), a.Length, TestContext.Current.CancellationToken,
                afterRetire: () =>
                {
                    File.WriteAllBytes(target, b);
                    throw new OperationCanceledException();
                });
            Assert.NotNull(result);
            Assert.False(result.Published);
            Assert.False(result.Changed);
            Assert.Equal(a, File.ReadAllBytes(Assert.IsType<string>(result.RetainedPath)));
            Assert.Equal(b, File.ReadAllBytes(target));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Interrupted_retirement_keeps_the_old_bytes_at_the_durably_recorded_name()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows object-bound rename required.");
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "filecat-bound-replace-crash-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var files = new WindowsFileOperations();
            string target = Path.Combine(root, "target.bin");
            string source = Path.Combine(root, "source.bin");
            byte[] a = Enumerable.Repeat((byte)'A', 4096).ToArray();
            byte[] incoming = Enumerable.Repeat((byte)'I', 4096).ToArray();
            File.WriteAllBytes(target, a);
            File.WriteAllBytes(source, incoming);
            string identity = Assert.IsType<string>(files.GetFileIdentity(target));
            string recovery = Assert.IsType<string>(files.PrepareReviewedReplacement(source, target));
            var request = new JobRequest
            {
                Kind = JobKind.Move,
                Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
                Destination = Location.FileSystem(root),
            };
            string journals = Path.Combine(root, "journal");
            var providers = new ProviderRegistry();
            providers.Register(new LocalFileSystemProvider());
            var jobs = new JobManager(files, providers, journals) { MaxConcurrent = 0 };
            var job = jobs.Submit(request);
            using (var writer = JobJournal.Create(journals, job))
            {
                int step = writer.Intent("move-replace", source, target);
                writer.ReplacementRecovery(step, recovery);
                Assert.Throws<InvalidOperationException>(() => files.ReplaceReviewedCore(source, target, identity,
                    Convert.ToHexString(SHA256.HashData(a)), a.Length, TestContext.Current.CancellationToken,
                    afterRetire: () => throw new InvalidOperationException("owned crash after retirement"),
                    recoveryPath: recovery));
            }
            var interrupted = Assert.Single(JournalRecovery.Scan(journals));
            Assert.Equal(recovery, Assert.Single(interrupted.OpenIntents).RecoveryPath);
            Assert.Equal(a, File.ReadAllBytes(recovery));
            Assert.False(File.Exists(target));
            Assert.Equal(incoming, File.ReadAllBytes(source));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
