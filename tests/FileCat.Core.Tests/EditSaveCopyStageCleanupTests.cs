using System.Security.Cryptography;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;

namespace FileCat.Core.Tests;

// Risk R21 for the save-copy stage (EditSessionStore.PublishSaveCopy) on Unix: a copy that fails after writing part of
// the stage has the stage's identity read as the copy ends, so the partial stage is removed exactly where a complete one
// would be (a folder no other user can change) and kept and reported anywhere else. The destination is never touched.
public sealed class EditSaveCopyStageCleanupTests
{
    [Fact]
    public void Cab_save_copy_requires_an_atomic_fresh_name_and_never_replaces_an_occupied_name()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Unix strict rename is exercised here; Windows has its own native publisher test.");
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
        var refused = Assert.Throws<IOException>(() => EditSessionStore.PublishSaveCopy(copy, destination, files, () => { }, replaceExisting: false));
        Assert.Contains("Choose a new file name", refused.Message, StringComparison.Ordinal);
        Assert.Equal("occupied", File.ReadAllText(destination));
        Assert.Empty(Directory.GetFiles(output, ".filecat-edit-copy-*.tmp"));
    }

    [Fact]
    public void Cab_save_copy_refuses_a_publisher_without_strict_no_replace()
    {
        using var temp = new TempDir();
        string source = Path.Combine(Directory.CreateDirectory(Path.Combine(temp.Path, "snapshot")).FullName, "source.txt");
        byte[] bytes = "cab edit"u8.ToArray(); File.WriteAllBytes(source, bytes);
        var files = new PortableFileOperations();
        using var copy = new EditCommitCopy(source, Convert.ToHexString(SHA256.HashData(bytes)), 0, bytes.Length, files);
        var refused = Assert.Throws<NotSupportedException>(() => EditSessionStore.PublishSaveCopy(copy,
            Path.Combine(temp.Path, "saved.txt"), files, () => { }, replaceExisting: false));
        Assert.Contains("without risking replacement", refused.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(temp.Path, "saved.txt")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_partial_stage_is_removed_in_a_private_folder_and_kept_in_a_shared_one(bool shared)
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("The Unix rule; Windows deletes through a handle bound to the identity (Platform.Windows tests).");
        using var temp = new TempDir();
        string snapshot = Directory.CreateDirectory(Path.Combine(temp.Path, "snapshot")).FullName;
        File.SetUnixFileMode(snapshot, (UnixFileMode)0x1c0);
        string folder = Directory.CreateDirectory(Path.Combine(temp.Path, "destination")).FullName;
        File.SetUnixFileMode(folder, (UnixFileMode)(shared ? 0x1ff : 0x1c0)); // 0777: anyone may rename its entries; 0700: only this user.
        string destination = Path.Combine(folder, "notes.txt"); File.WriteAllText(destination, "previous destination");
        byte[] bytes = "the complete edit"u8.ToArray(); string source = Path.Combine(snapshot, "notes.txt"); File.WriteAllBytes(source, bytes);
        var files = new PartialCopy();
        using var copy = new EditCommitCopy(source, Convert.ToHexString(SHA256.HashData(bytes)), 0, bytes.Length, files);

        var error = Assert.Throws<IOException>(() => EditSessionStore.PublishSaveCopy(copy, destination, files, () => { }));
        Assert.Equal("Controlled partial copy.", error.Message);
        Assert.Equal("previous destination", File.ReadAllText(destination));
        string[] left = Directory.GetFiles(folder, ".filecat-edit-copy-*.tmp");
        if (shared) Assert.Equal("partial stage", File.ReadAllText(Assert.Single(left)));
        else Assert.Empty(left);
    }

    // Independent review of 12 November 2026: a destination that cannot store a download mark (FAT or exFAT, some shares)
    // must not stop Save copy: the copy is saved and the lost mark is reported, as F5 reports it. Reading the stage's mark
    // there fails rather than answering "none", and writing it fails too.
    [Theory]
    [InlineData("read-fails")]
    [InlineData("write-refused")]
    [InlineData("kept")]
    public void A_destination_that_cannot_store_the_download_mark_still_gets_the_copy_and_the_loss_is_reported(string mode)
    {
        using var temp = new TempDir();
        string snapshot = Directory.CreateDirectory(Path.Combine(temp.Path, "snapshot")).FullName;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(snapshot, (UnixFileMode)0x1c0);
        string folder = Directory.CreateDirectory(Path.Combine(temp.Path, "destination")).FullName;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, (UnixFileMode)0x1c0);
        string destination = Path.Combine(folder, "notes.txt");
        byte[] bytes = "the complete edit"u8.ToArray(); string source = Path.Combine(snapshot, "notes.txt"); File.WriteAllBytes(source, bytes);
        var files = new MarkedSource(source, mode);
        string? lost;
        using (var copy = new EditCommitCopy(source, Convert.ToHexString(SHA256.HashData(bytes)), 0, bytes.Length, files))
            lost = EditSessionStore.PublishSaveCopy(copy, destination, files, () => { });
        Assert.Equal(bytes, File.ReadAllBytes(destination));
        Assert.Empty(Directory.GetFiles(folder, ".filecat-edit-copy-*.tmp"));
        if (mode == "kept") { Assert.Null(lost); Assert.True(files.Written); }
        else Assert.Contains("download mark was not kept", lost, StringComparison.Ordinal);
    }

    // The snapshot carries a mark; the destination's behaviour is the test's.
    private sealed class MarkedSource(string source, string mode) : PortableFileOperations
    {
        public bool Written;
        public override string? ReadOriginMark(string path)
        {
            if (path == source) return "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://example.test/notes\r\n";
            if (mode == "read-fails") throw new IOException("The destination's download mark cannot be read.");
            return null;
        }
        public override bool WriteOriginMark(string path, string mark) => mode == "kept" && (Written = true);
    }

    private sealed class PartialCopy : PortableFileOperations
    {
        public override void CopyFile(string source, string destination, FileCopyOptions options, CopyProgressCallback? progress, CancellationToken ct)
        { File.WriteAllText(destination, "partial stage"); throw new IOException("Controlled partial copy."); }
    }
}
