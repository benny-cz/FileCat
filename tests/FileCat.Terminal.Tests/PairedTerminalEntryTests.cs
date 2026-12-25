namespace FileCat.Terminal.Tests;

public sealed class PairedTerminalEntryTests
{
    [Fact]
    public void Paired_host_refuses_private_fixture_before_any_fixture_write()
    {
        string root = Path.Join(Path.GetTempPath(), "filecat-terminal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string source = Path.Join(root, "src");
            string destination = Path.Join(root, "dst");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            string file = Path.Join(source, "a.bin");
            File.WriteAllBytes(file, "A\0a"u8.ToArray());

            Assert.Equal(65, TerminalEntry.RunPaired(["--fixture", root]));
            Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(file));
            Assert.Empty(Directory.GetFileSystemEntries(destination));
            Assert.False(File.Exists(Path.Join(root, ".session-lock")));
            Assert.False(Directory.Exists(Path.Join(root, "journals")));
            Assert.False(Directory.Exists(Path.Join(root, "scratch")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
