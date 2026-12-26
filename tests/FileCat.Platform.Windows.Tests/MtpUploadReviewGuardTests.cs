using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Platform.Windows;
using FileCat.Platform.Windows.Mtp;

namespace FileCat.Platform.Windows.Tests;

public sealed class MtpUploadReviewGuardTests
{
    [Fact]
    public void Reviewed_folder_upload_refuses_new_child_and_same_name_replacement()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("The Windows file ID is required for this fixture."); return; }
        string sandbox = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "filecat-mtp-tree-review-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string root = Directory.CreateDirectory(Path.Join(sandbox, "Tree")).FullName;
            string child = Path.Join(root, "file.bin");
            byte[] bytes = [0x41, 0x00, 0xFF, 0x0A];
            File.WriteAllBytes(child, bytes);
            var files = new WindowsFileOperations();
            var provider = new LocalFileSystemProvider();
            var approved = SourcePathReview.Capture(root, files);
            var tree = FileTreeReview.Capture(root, files, provider);
            Assert.NotNull(approved);
            Assert.NotNull(tree);
            Assert.True(MtpUploadExecutor.ReviewedTreeCurrent(root, approved,
                new ReviewedSourceTree(tree, provider), files));

            string addition = Path.Join(root, "new.bin");
            File.WriteAllText(addition, "new");
            Assert.False(MtpUploadExecutor.ReviewedTreeCurrent(root, approved,
                new ReviewedSourceTree(tree, provider), files));
            File.Delete(addition);
            approved = SourcePathReview.Capture(root, files);
            tree = FileTreeReview.Capture(root, files, provider);
            Assert.NotNull(approved);
            Assert.NotNull(tree);
            Assert.True(MtpUploadExecutor.ReviewedTreeCurrent(root, approved,
                new ReviewedSourceTree(tree, provider), files));

            DateTime stamp = File.GetLastWriteTimeUtc(child);
            File.Move(child, Path.Join(sandbox, "original-kept.bin"));
            File.WriteAllBytes(child, bytes);
            File.SetLastWriteTimeUtc(child, stamp);
            Directory.SetLastWriteTimeUtc(root, approved.Info.ModifiedUtc);
            Assert.True(approved.Matches(root, files));
            Assert.NotEqual(tree.Items.Single(item => item.Path == child).Version.Identity,
                files.GetFileIdentity(child));
            Assert.False(MtpUploadExecutor.ReviewedTreeCurrent(root, approved,
                new ReviewedSourceTree(tree, provider), files));
        }
        finally { Directory.Delete(sandbox, recursive: true); }
    }

    [Fact]
    public void Same_bytes_and_timestamp_at_a_replaced_local_path_do_not_keep_upload_approval()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("The Windows file ID is required for this fixture."); return; }
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "filecat-mtp-upload-review-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var files = new WindowsFileOperations();
            string path = Path.Join(root, "photo.bin");
            byte[] bytes = [0x00, 0x41, 0xFF, 0x0A];
            File.WriteAllBytes(path, bytes);
            var approved = SourcePathReview.Capture(path, files);
            Assert.NotNull(approved);
            Assert.NotNull(approved.Identity);
            Assert.True(MtpUploadExecutor.ReviewedSourceCurrent(path, approved, files));
            using (var opened = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.Equal(approved.Identity, files.GetOpenedFileIdentity(opened.SafeFileHandle));

            DateTime stamp = File.GetLastWriteTimeUtc(path);
            File.Move(path, Path.Join(root, "original-kept.bin"));
            File.WriteAllBytes(path, bytes);
            File.SetLastWriteTimeUtc(path, stamp);
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
            Assert.NotEqual(approved.Identity, files.GetFileIdentity(path));
            Assert.False(MtpUploadExecutor.ReviewedSourceCurrent(path, approved, files));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
