using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;

namespace FileCat.Core.Tests;

public sealed class CopyDirectoryObservationTests
{
    [Fact]
    public void Created_folder_receipt_observes_only_its_current_no_follow_path()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Created-folder observation requires Linux."); return; }
        string root = Directory.CreateTempSubdirectory("filecat-folder-observe-").FullName;
        try
        {
            string path = Directory.CreateDirectory(Path.Join(root, "nested")).FullName;
            string retired = Path.Join(root, "retired");
            string identity = Assert.IsType<UnixStat>(UnixFiles.Stat(path)).Identity.ToString();
            var receipt = new CopyDirectoryReceipt(path, identity);
            Assert.Equal(CopyDirectoryPresence.Matching, CopyDirectoryObservation.Observe(receipt));

            Directory.Move(path, retired);
            Directory.CreateDirectory(path);
            Assert.Equal(CopyDirectoryPresence.Different, CopyDirectoryObservation.Observe(receipt));
            Directory.Delete(path);
            Assert.Equal(CopyDirectoryPresence.Unavailable, CopyDirectoryObservation.Observe(receipt));

            Directory.CreateSymbolicLink(path, retired);
            Assert.Equal(CopyDirectoryPresence.Unavailable, CopyDirectoryObservation.Observe(receipt));
            Directory.Delete(path);
            string linkedParent = Path.Join(root, "linked-parent");
            Directory.CreateSymbolicLink(linkedParent, root);
            Assert.Equal(CopyDirectoryPresence.Unavailable, CopyDirectoryObservation.Observe(
                receipt with { Path = Path.Join(linkedParent, "retired") }));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
