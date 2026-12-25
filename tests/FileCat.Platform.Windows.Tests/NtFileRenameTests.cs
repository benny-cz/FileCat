using System.Runtime.InteropServices;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Elevation;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows.Tests;

/// <summary>
/// NtFile.Rename into a folder held with DELETE access, as FileCat holds private folders it may remove. Windows 10 (build
/// 19045) refused such a rename with STATUS_SHARING_VIOLATION whenever it named the folder (Windows 11 allows it), so
/// native edit sessions could not be created there. A rename within the object's own folder is then retried without
/// naming the folder, where that folder holds the object's only name.
/// </summary>
public sealed partial class NtFileRenameTests
{
    [Fact]
    public void A_rename_within_a_folder_held_with_delete_access_lands_in_that_folder()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows native rename.");
        string root = Directory.CreateTempSubdirectory("filecat-rename-held-").FullName;
        try
        {
            using var folder = NtFile.OpenOrThrow(null, @"\??\" + root,
                NtFile.GenericRead | NtFile.GenericWrite | NtFile.Delete | NtFile.Synchronize, NtFile.ShareAll, NtFile.Open,
                NtFile.DirectoryFile | NtFile.OpenReparsePoint, LocalizedText.Rendered("Open the held folder"));
            using (var file = NtFile.OpenOrThrow(folder, "draft.tmp", NtFile.GenericRead | NtFile.GenericWrite | NtFile.Delete | NtFile.Synchronize,
                NtFile.ShareRead, NtFile.Create, NtFile.NonDirectoryFile | NtFile.OpenReparsePoint, LocalizedText.Rendered("Create the draft")))
                NtFile.Rename(file, folder, "record.json", replace: false);
            Assert.Equal(["record.json"], Directory.GetFileSystemEntries(root).Select(Path.GetFileName));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Only_the_folder_holding_the_objects_only_name_admits_a_rename_without_naming_it()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows native names.");
        string root = Directory.CreateTempSubdirectory("filecat-rename-names-").FullName;
        try
        {
            string own = Directory.CreateDirectory(Path.Combine(root, "own")).FullName;
            string other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
            File.WriteAllText(Path.Combine(own, "a.txt"), "a");
            File.WriteAllText(Path.Combine(other, "a.txt"), "another object under the same name");
            using var ownFolder = OpenFolder(own);
            using var otherFolder = OpenFolder(other);
            using var rootFolder = OpenFolder(root);
            using var file = NtFile.OpenOrThrow(ownFolder, "a.txt", NtFile.GenericRead | NtFile.Synchronize, NtFile.ShareAll, NtFile.Open,
                NtFile.NonDirectoryFile | NtFile.OpenReparsePoint, LocalizedText.Rendered("Open a.txt"));
            Assert.True(NtFile.IsOnlyNamedIn(file, ownFolder));
            Assert.False(NtFile.IsOnlyNamedIn(file, otherFolder));
            Assert.False(NtFile.IsOnlyNamedIn(file, rootFolder));

            // A folder's own name is in its parent.
            Assert.True(NtFile.IsOnlyNamedIn(ownFolder, rootFolder));
            Assert.False(NtFile.IsOnlyNamedIn(ownFolder, otherFolder));

            // With a second name elsewhere, a rename that names no folder could act on either name.
            Assert.True(CreateHardLink(Path.Combine(other, "b.txt"), Path.Combine(own, "a.txt"), 0), $"CreateHardLink: {Marshal.GetLastPInvokeError()}");
            Assert.False(NtFile.IsOnlyNamedIn(file, ownFolder));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static SafeFileHandle OpenFolder(string path) =>
        NtFile.OpenOrThrow(null, @"\??\" + path, NtFile.GenericRead | NtFile.Synchronize, NtFile.ShareAll, NtFile.Open,
            NtFile.DirectoryFile | NtFile.OpenReparsePoint, LocalizedText.Rendered("Open folder"));

    [LibraryImport("kernel32.dll", EntryPoint = "CreateHardLinkW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLink(string link, string existing, nint security);
}
