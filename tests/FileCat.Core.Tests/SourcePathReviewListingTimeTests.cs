using FileCat.Core.FileSystem;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

/// <summary>
/// NTFS refreshes the copy of a folder's times in its parent's directory entry lazily, and a listing reads that copy.
/// Right after a folder's contents changed, its own record could be newer than its listed row, and the reviewed F6
/// (and copy) refused it as "changed since it was listed" (about one run in five of the Windows case-change move test).
/// </summary>
public sealed class SourcePathReviewListingTimeTests
{
    /// <summary>The real file system, with every item's own record reported one second newer than on disk.</summary>
    private sealed class NewerRecord : PortableFileOperations
    {
        public override FileSystemItemInfo? TryGetInfo(string path) =>
            base.TryGetInfo(path) is { } info ? info with { ModifiedUtc = info.ModifiedUtc.AddSeconds(1) } : null;
    }

    [Fact]
    public void A_folder_matches_its_listed_entry_when_only_its_own_record_is_newer()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "NTFS directory entries are Windows'.");
        string root = Directory.CreateTempSubdirectory("filecat-listed-time-").FullName;
        try
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "item")).FullName;
            File.WriteAllText(Path.Combine(folder, "child"), "inside");
            Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow.AddMinutes(-2)); // both copies settled before listing
            string file = Path.Combine(root, "plain.txt");
            File.WriteAllText(file, "plain");
            // The listing's view: .NET enumeration reads the parent's entries, as FileCat's Windows listing does.
            var listed = new DirectoryInfo(root).EnumerateFileSystemInfos().ToDictionary(i => i.Name, i => i.LastWriteTimeUtc.Ticks);
            var parent = Location.FileSystem(root);
            var files = new NewerRecord();

            var folderRow = new ItemRef(parent, "item", EntryKind.Directory, -1, listed["item"]);
            Assert.True(SourcePathReview.MatchesSelectionMetadata(folderRow, files));

            // Another folder at the path (a different listed time) still fails, and so does a file whose time differs.
            var otherFolder = new ItemRef(parent, "item", EntryKind.Directory, -1, listed["item"] - TimeSpan.TicksPerHour);
            Assert.False(SourcePathReview.MatchesSelectionMetadata(otherFolder, files));
            var fileRow = new ItemRef(parent, "plain.txt", EntryKind.File, new FileInfo(file).Length, listed["plain.txt"]);
            Assert.False(SourcePathReview.MatchesSelectionMetadata(fileRow, files));
            Assert.True(SourcePathReview.MatchesSelectionMetadata(fileRow, new PortableFileOperations()));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>
    /// Review of 2026-12-17: only the folder's own entry counts. A lookup that ignores case finds "Item" for "item" (a
    /// case-only rename after listing), and a file's entry is no folder's; neither stands in for the listed folder.
    /// </summary>
    [Fact]
    public void Only_the_entry_of_a_folder_with_exactly_the_listed_name_is_read()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "NTFS directory entries are Windows'.");
        string root = Directory.CreateTempSubdirectory("filecat-listed-name-").FullName;
        try
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "Item")).FullName;
            string file = Path.Combine(root, "plain.txt");
            File.WriteAllText(file, "plain");
            Assert.NotNull(ListedDirectoryEntry.ModifiedTicks(folder));
            Assert.Null(ListedDirectoryEntry.ModifiedTicks(Path.Combine(root, "item")));
            Assert.Null(ListedDirectoryEntry.ModifiedTicks(file));
            Assert.Null(ListedDirectoryEntry.ModifiedTicks(Path.Combine(root, "absent")));
            Assert.Null(ListedDirectoryEntry.ModifiedTicks(Path.Combine(root, "It*")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>
    /// Review of 2026-12-17: the listed entry is looked up by name, and a case-insensitive lookup in a case-sensitive
    /// folder can answer with a sibling. "foo" was replaced (its entry has a new time) while "Foo" carries the time
    /// "foo" was listed with: that must not pass.
    /// </summary>
    [Fact]
    public async Task A_sibling_that_differs_only_in_case_does_not_stand_in_for_a_changed_folder()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "NTFS directory entries are Windows'.");
        var ct = TestContext.Current.CancellationToken;
        string root = Directory.CreateTempSubdirectory("filecat-listed-case-").FullName;
        try
        {
            using (var fsutil = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("fsutil.exe")
            {
                ArgumentList = { "file", "setCaseSensitiveInfo", root, "enable" },
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            })!)
            {
                var output = fsutil.StandardOutput.ReadToEndAsync(ct);
                var errors = fsutil.StandardError.ReadToEndAsync(ct);
                await fsutil.WaitForExitAsync(ct);
                _ = await output;
                _ = await errors;
            }
            string lower = Directory.CreateDirectory(Path.Combine(root, "foo")).FullName;
            string upper = Directory.CreateDirectory(Path.Combine(root, "Foo")).FullName;
            // fsutil can fail (no supported NTFS, no authorized token) or report success without enabling it.
            if (Directory.GetDirectories(root).Length != 2) Assert.Skip("The folder could not be made case-sensitive.");
            var listedTime = DateTime.UtcNow.AddMinutes(-5);
            Directory.SetLastWriteTimeUtc(upper, listedTime);
            Directory.SetLastWriteTimeUtc(lower, listedTime.AddMinutes(1));
            var listed = new DirectoryInfo(root).EnumerateDirectories().ToDictionary(i => i.Name, i => i.LastWriteTimeUtc.Ticks, StringComparer.Ordinal);
            Assert.Equal(listedTime.Ticks, listed["Foo"]);
            var parent = Location.FileSystem(root);
            var files = new NewerRecord();

            Assert.False(SourcePathReview.MatchesSelectionMetadata(new ItemRef(parent, "foo", EntryKind.Directory, -1, listedTime.Ticks), files));
            Assert.True(SourcePathReview.MatchesSelectionMetadata(new ItemRef(parent, "foo", EntryKind.Directory, -1, listed["foo"]), files));
            Assert.True(SourcePathReview.MatchesSelectionMetadata(new ItemRef(parent, "Foo", EntryKind.Directory, -1, listedTime.Ticks), files));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
