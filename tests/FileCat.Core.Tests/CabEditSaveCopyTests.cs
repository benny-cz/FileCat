using System.Security.Cryptography;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class CabEditSaveCopyTests
{
    [Fact]
    public void Unix_cab_save_copy_claims_a_fresh_name_and_preserves_an_occupied_destination()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Production Unix saved-copy publisher required.");
        using var temp = new TempDir();
        string snapshot = Directory.CreateDirectory(Path.Combine(temp.Path, "snapshot")).FullName;
        string output = Directory.CreateDirectory(Path.Combine(temp.Path, "output")).FullName;
        string source = Path.Combine(snapshot, "source.txt");
        string destination = Path.Combine(output, "saved.txt");
        byte[] bytes = "cab edit"u8.ToArray();
        File.WriteAllBytes(source, bytes);
        var files = new UnixFileOperations();
        using var copy = new EditCommitCopy(source, Convert.ToHexString(SHA256.HashData(bytes)), 0, bytes.Length, files);

        Assert.Null(EditSessionStore.PublishSaveCopy(copy, destination, files, () => { }, replaceExisting: false));
        Assert.Equal(bytes, File.ReadAllBytes(destination));
        File.WriteAllText(destination, "occupied");
        var refused = Assert.Throws<IOException>(() => EditSessionStore.PublishSaveCopy(copy, destination, files,
            () => { }, replaceExisting: false));
        Assert.Contains("Choose a new file name", refused.Message, StringComparison.Ordinal);
        Assert.Equal("occupied", File.ReadAllText(destination));
        Assert.Empty(Directory.GetFiles(output, ".filecat-edit-copy-*.tmp"));
    }

    [Fact]
    public void Unix_cab_save_copy_does_not_replace_a_name_taken_after_staging()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Production Unix saved-copy publisher required.");
        using var temp = new TempDir();
        string snapshot = Directory.CreateDirectory(Path.Combine(temp.Path, "snapshot")).FullName;
        string output = Directory.CreateDirectory(Path.Combine(temp.Path, "output")).FullName;
        string source = Path.Combine(snapshot, "source.txt");
        string destination = Path.Combine(output, "saved.txt");
        byte[] bytes = "cab edit"u8.ToArray();
        File.WriteAllBytes(source, bytes);
        var files = new UnixFileOperations();
        using var copy = new EditCommitCopy(source, Convert.ToHexString(SHA256.HashData(bytes)), 0, bytes.Length, files);
        bool claimed = false;
        void Check()
        {
            if (claimed || !Directory.EnumerateFiles(output, ".filecat-edit-copy-*.tmp").Any()) return;
            File.WriteAllText(destination, "raced occupant");
            claimed = true;
        }

        var refused = Assert.Throws<IOException>(() => EditSessionStore.PublishSaveCopy(copy, destination, files,
            Check, replaceExisting: false));
        Assert.True(claimed);
        Assert.Contains("Choose a new file name", refused.Message, StringComparison.Ordinal);
        Assert.Equal("raced occupant", File.ReadAllText(destination));
        Assert.Empty(Directory.GetFiles(output, ".filecat-edit-copy-*.tmp"));
    }

    [Fact]
    public void Cab_save_copy_refuses_a_publisher_without_strict_no_replace()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Production Unix saved-copy publisher required.");
        using var temp = new TempDir();
        string snapshot = Directory.CreateDirectory(Path.Combine(temp.Path, "snapshot")).FullName;
        string output = Directory.CreateDirectory(Path.Combine(temp.Path, "output")).FullName;
        string source = Path.Combine(snapshot, "source.txt");
        string destination = Path.Combine(output, "saved.txt");
        byte[] bytes = "cab edit"u8.ToArray();
        File.WriteAllBytes(source, bytes);
        var files = new PortableFileOperations();
        using var copy = new EditCommitCopy(source, Convert.ToHexString(SHA256.HashData(bytes)), 0, bytes.Length, files);

        var refused = Assert.Throws<NotSupportedException>(() => EditSessionStore.PublishSaveCopy(copy, destination,
            files, () => { }, replaceExisting: false));
        Assert.Contains("Choose a different location", refused.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(output));
    }
}
