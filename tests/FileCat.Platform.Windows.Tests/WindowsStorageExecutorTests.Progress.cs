using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;

namespace FileCat.Platform.Windows.Tests;

public sealed partial class WindowsStorageExecutorTests
{
    /// <summary>
    /// The estimate's two sides agree on a real tree (plan §6.4.1, amended 2026-12-08): what the scope count expects
    /// before a job is exactly what the job's held walk then settles and rewrites, for each direction.
    /// </summary>
    [Fact]
    public void A_jobs_settled_items_and_rewritten_bytes_meet_its_scope_count()
    {
        bool qualifyNativeArm64 = WindowsStorageAbiTests.QualifyNativeArm64Jobs;
        RequireNormal(qualifyNativeArm64);
        string temp = Directory.CreateTempSubdirectory("filecat-storage-job-progress-").FullName;
        try
        {
            string tree = Directory.CreateDirectory(Path.Join(temp, "tree")).FullName;
            long items = 1, bytes = 0;
            for (int d = 0; d < 3; d++)
            {
                string folder = Directory.CreateDirectory(Path.Join(tree, "folder" + d)).FullName; items++;
                for (int f = 0; f < 10; f++)
                {
                    int length = 4096 * (f + 1) + d;
                    File.WriteAllBytes(Path.Join(folder, $"file{f}.bin"), new byte[length]);
                    items++; bytes += length;
                }
            }
            var manager = Manager(temp, qualifyNativeArm64: qualifyNativeArm64);
            var target = ItemRef.ForFileSystemPath(tree, EntryKind.Directory);
            foreach (var action in new[] { StorageAction.Compress, StorageAction.RemoveCompression })
            {
                Assert.Equal((items, bytes, true), StorageCountSink.Count(action, StorageScope.ExistingDescendants, (tree, true)));
                var job = RunAction(manager, action, StorageScope.ExistingDescendants, target);
                Assert.Equal(JobState.Completed, job.State);
                Assert.Equal(new StorageOutcomeCounts(Changed: items), job.StorageResult!.Counts);
                var progress = job.StorageProgress!.Snapshot();
                Assert.Equal(items, progress.ItemsDone); Assert.Equal(bytes, progress.BytesDone);
                // The job's own count ran beside its walk and had ended before it on a tree this size.
                Assert.Equal(StorageCountState.Counted, progress.Count);
                Assert.Equal(items, progress.ItemsTotal); Assert.Equal(bytes, progress.BytesTotal);
                Assert.Equal(action == StorageAction.Compress, Compressed(Path.Join(tree, "folder2", "file9.bin")));
            }
        }
        finally { Directory.Delete(temp, recursive: true); }
    }
}
