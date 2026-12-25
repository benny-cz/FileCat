using FileCat.Core.Archives;

namespace FileCat.Core.Tests;

/// <summary>
/// <see cref="ArchiveLocalPath.Matches"/> admits an edit member of the archive that a review recorded (2769443cd): the archive
/// named as reviewed, or with its folder resolved on Unix, matches. Another archive, another folder, another spelling of
/// the name and, on Unix, a folder link pointed elsewhere since the review never match (the verification of 2769443cd,
/// finding 2: the refusal side had no test).
/// </summary>
public sealed class ArchiveLocalPathTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("filecat-archive-path-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [Fact]
    public void Another_archive_folder_or_spelling_never_matches_the_reviewed_archive()
    {
        string folder = Directory.CreateDirectory(Path.Combine(_root, "a")).FullName;
        string elsewhere = Directory.CreateDirectory(Path.Combine(_root, "b")).FullName;
        string reviewed = ArchiveLocalPath.ResolveParent(Path.Combine(folder, "x.zip"));
        Assert.True(ArchiveLocalPath.Matches(Path.Combine(folder, "x.zip"), reviewed));
        Assert.True(ArchiveLocalPath.Matches(Path.Combine(elsewhere, "..", "a", "x.zip"), reviewed));
        Assert.False(ArchiveLocalPath.Matches(Path.Combine(folder, "y.zip"), reviewed));
        Assert.False(ArchiveLocalPath.Matches(Path.Combine(folder, "x.zip.bak"), reviewed));
        Assert.False(ArchiveLocalPath.Matches(Path.Combine(elsewhere, "x.zip"), reviewed));
        Assert.False(ArchiveLocalPath.Matches(folder, reviewed));
        // Names are compared as spelled, even where the file system would find the same file (Windows, macOS by default).
        Assert.False(ArchiveLocalPath.Matches(Path.Combine(folder, "X.ZIP"), reviewed));
        Assert.False(ArchiveLocalPath.Matches(Path.Combine(folder, "x.zip") + Path.DirectorySeparatorChar, reviewed));
    }

    [Fact]
    public void A_folder_link_matches_while_it_leads_to_the_reviewed_folder_and_never_after_it_is_pointed_elsewhere()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows resolves no folder link here: the archive is compared as named.");
            return;
        }
        string folder = Directory.CreateDirectory(Path.Combine(_root, "a")).FullName;
        string elsewhere = Directory.CreateDirectory(Path.Combine(_root, "b")).FullName;
        string link = Path.Combine(_root, "link");
        Directory.CreateSymbolicLink(link, folder);
        string through = Path.Combine(link, "x.zip");
        string reviewed = ArchiveLocalPath.ResolveParent(through);
        Assert.Equal(Path.Combine(ArchiveLocalPath.ResolveDirectory(folder), "x.zip"), reviewed);
        Assert.True(ArchiveLocalPath.Matches(through, reviewed));
        Assert.True(ArchiveLocalPath.Matches(Path.Combine(folder, "x.zip"), reviewed));
        // The link leads elsewhere now: the same name is another archive.
        File.Delete(link);
        Directory.CreateSymbolicLink(link, elsewhere);
        Assert.False(ArchiveLocalPath.Matches(through, reviewed));
        Assert.False(ArchiveLocalPath.Matches(Path.Combine(link, "y.zip"), reviewed));
    }
}
