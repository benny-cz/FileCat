using System.Text;
using FileCat.Core.FileSystem;

namespace FileCat.Core.Tests;

/// <summary>The macOS read-only content pin used by the terminal viewer.</summary>
public sealed class MacHeldContentSourceTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void The_pin_keeps_reading_the_held_file_and_refuses_links_and_folders()
    {
        if (!OperatingSystem.IsMacOS()) Assert.Skip("This is the macOS content pin.");
        string path = _dir.File("pin/selected.txt", "held bytes");
        using var source = HeldContentSource.Open(path);
        Assert.IsType<MacHeldContentSource>(source);
        Assert.True(source.IsStillNamed());
        var buffer = new byte[64];
        Assert.Equal("held bytes", Encoding.UTF8.GetString(buffer, 0, source.Read(0, buffer)));
        Assert.Equal(10, source.GetRevision()!.Value.Length);

        File.Move(path, path + ".moved");
        File.WriteAllText(path, "another file");
        Assert.False(source.IsStillNamed());
        Assert.Equal("held bytes", Encoding.UTF8.GetString(buffer, 0, source.Read(0, buffer)));

        string link = Path.Join(Path.GetDirectoryName(path)!, "link.txt");
        File.CreateSymbolicLink(link, path);
        Assert.Throws<IOException>(() => HeldContentSource.Open(link));
        Assert.Throws<IOException>(() => HeldContentSource.Open(_dir.Dir("pin/folder")));
    }
}
