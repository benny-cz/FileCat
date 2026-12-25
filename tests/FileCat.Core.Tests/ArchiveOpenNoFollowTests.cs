using System.Runtime.InteropServices;
using FileCat.Archives;
using FileCat.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed partial class ArchiveOpenNoFollowTests
{
    [Fact]
    public void Cabinet_lookups_use_the_open_flags_of_the_Linux_architecture()
    {
        // x64 keeps its values; ARM64 reads them as O_DIRECT and O_LARGEFILE, so it needs its own (LinuxOpenFlags).
        Assert.Equal(0x90000, CabDirectory.UnixDirectoryFlags(mac: false, Architecture.X64));
        Assert.Equal(0x84000, CabDirectory.UnixDirectoryFlags(mac: false, Architecture.Arm64));
        Assert.Equal(0x1100000, CabDirectory.UnixDirectoryFlags(mac: true, Architecture.Arm64));
        Assert.Equal(0xA0800, CabDirectory.UnixLeafFlags(mac: false, Architecture.X64, followFinalLink: false));
        Assert.Equal(0x88800, CabDirectory.UnixLeafFlags(mac: false, Architecture.Arm64, followFinalLink: false));
        Assert.Equal(0x80800, CabDirectory.UnixLeafFlags(mac: false, Architecture.Arm64, followFinalLink: true));
        Assert.Equal(0x1000104, CabDirectory.UnixLeafFlags(mac: true, Architecture.Arm64, followFinalLink: false));
    }

    [Fact]
    public void A_regular_file_opens_and_is_verified_like_OpenShared()
    {
        using var temporary = new TempDir();
        string path = temporary.File("real.cab");
        File.WriteAllBytes(path, [1, 2, 3]);
        using var parent = new CabDirectory(temporary.Path);
        bool verified = false;
        using var opened = ArchiveFormats.OpenSharedNoFollow(parent, "real.cab", (name, file) =>
        {
            Assert.Equal(path, name);
            Assert.False(file.IsInvalid);
            verified = true;
        });
        Assert.True(verified);
        using (var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            writer.WriteByte(8);
        Assert.Equal(8, opened.ReadByte());
    }

    [Fact]
    public void A_link_in_the_final_component_is_refused_and_the_existing_opener_still_follows_it()
    {
        using var fixture = new TemporaryLinkFixture();
        using var parent = new CabDirectory(fixture.Root);
        if (OperatingSystem.IsWindows())
        {
            fixture.FolderLink(Path.Combine(fixture.Root, "alias.cab"), fixture.Dir("original"));
            Assert.ThrowsAny<IOException>(() => ArchiveFormats.OpenSharedNoFollow(parent, "alias.cab").Dispose());
        }
        else
        {
            string path = fixture.File(fixture.Root, "original");
            string alias = fixture.FileLink(Path.Combine(fixture.Root, "alias.cab"), path);
            Assert.ThrowsAny<IOException>(() => ArchiveFormats.OpenSharedNoFollow(parent, "alias.cab").Dispose());
            using var ordinary = ArchiveFormats.OpenShared(alias);
            Assert.Equal("original", new StreamReader(ordinary).ReadToEnd());
        }
    }

    [Fact]
    public void A_directory_and_a_FIFO_are_refused()
    {
        using var fixture = new TempDir();
        fixture.Dir("directory.cab");
        using var parent = new CabDirectory(fixture.Path);
        Assert.ThrowsAny<IOException>(() => ArchiveFormats.OpenSharedNoFollow(parent, "directory.cab").Dispose());
        if (OperatingSystem.IsWindows()) return;
        Assert.Equal(0, MkFifo(Path.Combine(fixture.Path, "pipe.cab"), 0x180));
        Assert.ThrowsAny<IOException>(() => ArchiveFormats.OpenSharedNoFollow(parent, "pipe.cab").Dispose());
    }

    [Fact]
    public void A_link_in_an_earlier_component_is_followed()
    {
        using var fixture = new TemporaryLinkFixture();
        var target = fixture.Dir("original");
        fixture.File(target, "real.cab");
        var alias = fixture.FolderLink(Path.Combine(fixture.Root, "alias"), target);
        using var parent = new CabDirectory(alias);
        using var stream = ArchiveFormats.OpenSharedNoFollow(parent, "real.cab");
        Assert.Equal((int)'r', stream.ReadByte());
    }

    [LibraryImport("libc", EntryPoint = "mkfifo", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int MkFifo(string path, uint mode);
}
