using System.Security.Cryptography;
using FileCat.Core.Edit;

namespace FileCat.Platform.Windows.Tests;

public sealed class CabEditSaveCopyTests
{
    [Fact]
    public void Native_cab_save_copy_uses_a_fresh_name_and_preserves_an_occupied_destination()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires the Windows native saved-copy publisher.");
        string root = Directory.CreateTempSubdirectory("filecat-cab-save-copy-").FullName;
        try
        {
            string snapshot = Directory.CreateDirectory(Path.Combine(root, "snapshot")).FullName;
            string output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            string source = Path.Combine(snapshot, "source.txt");
            string destination = Path.Combine(output, "saved.txt");
            byte[] bytes = "cab edit"u8.ToArray(); File.WriteAllBytes(source, bytes);
            var files = new WindowsFileOperations();
            using var copy = new EditCommitCopy(source, Convert.ToHexString(SHA256.HashData(bytes)), 0, bytes.Length, files);
            Assert.Null(EditSessionStore.PublishSaveCopy(copy, destination, files, () => { }, replaceExisting: false));
            Assert.Equal(bytes, File.ReadAllBytes(destination));
            File.WriteAllText(destination, "occupied");
            var refused = Assert.Throws<IOException>(() => EditSessionStore.PublishSaveCopy(copy, destination, files,
                () => { }, replaceExisting: false));
            Assert.Contains("Choose a new file name", refused.Message, StringComparison.Ordinal);
            Assert.Equal("occupied", File.ReadAllText(destination));
            Assert.Equal(new[] { "saved.txt" }, Directory.GetFiles(output).Select(Path.GetFileName));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Native_cab_save_copy_does_not_replace_a_name_taken_after_staging()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires the Windows native saved-copy publisher.");
        string root = Directory.CreateTempSubdirectory("filecat-cab-save-copy-race-").FullName;
        try
        {
            string snapshot = Directory.CreateDirectory(Path.Combine(root, "snapshot")).FullName;
            string output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            string source = Path.Combine(snapshot, "source.txt");
            string destination = Path.Combine(output, "saved.txt");
            byte[] bytes = "cab edit"u8.ToArray();
            File.WriteAllBytes(source, bytes);
            var files = new WindowsFileOperations();
            using var copy = new EditCommitCopy(source, Convert.ToHexString(SHA256.HashData(bytes)), 0, bytes.Length, files);
            bool occupied = false;
            void Check()
            {
                if (occupied || !Directory.EnumerateFiles(output, ".filecat-edit-copy-*.tmp").Any()) return;
                File.WriteAllText(destination, "raced occupant");
                occupied = true;
            }

            var refused = Assert.Throws<IOException>(() => EditSessionStore.PublishSaveCopy(copy, destination, files,
                Check, replaceExisting: false));
            Assert.True(occupied);
            Assert.Contains("Choose a new file name", refused.Message, StringComparison.Ordinal);
            Assert.Equal("raced occupant", File.ReadAllText(destination));
            Assert.Empty(Directory.GetFiles(output, ".filecat-edit-copy-*.tmp"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
