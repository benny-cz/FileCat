using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;

namespace FileCat.Core.Tests;

public sealed class LinuxCopySourceTreeTests
{
    private static readonly EnumerationOptions Children = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    [Fact]
    public void Held_folder_refuses_a_replaced_child_with_the_same_bytes_and_time()
    {
        if (!OperatingSystem.IsLinux()) return;
        string fixture = Directory.CreateTempSubdirectory("filecat-source-tree-").FullName;
        try
        {
            string root = Path.Join(fixture, "source");
            string inner = Path.Join(root, "inner");
            Directory.CreateDirectory(inner);
            string file = Path.Join(inner, "a.bin");
            byte[] bytes = [0x41, 0x00, 0x61];
            File.WriteAllBytes(file, bytes);
            var review = Assert.IsType<SourcePathReview>(SourcePathReview.Capture(root, new PortableFileOperations()));
            using var tree = new LinuxCopySourceTree(root, review);
            Assert.Single(tree.Children(root, Children));
            var observed = Assert.Single(tree.Children(inner, Children));
            using (var held = tree.OpenFile(file, observed))
            {
                var read = new byte[bytes.Length];
                Assert.Equal(bytes.Length, RandomAccess.Read(held, read, 0));
                Assert.Equal(bytes, read);
            }

            string retired = Path.Join(inner, "retired.bin");
            File.Move(file, retired);
            File.WriteAllBytes(file, bytes);
            File.SetLastWriteTimeUtc(file, observed.ModifiedUtc);
            Assert.Throws<IOException>(() => tree.OpenFile(file, observed));
            Assert.Equal(bytes, File.ReadAllBytes(retired));
            Assert.Equal(bytes, File.ReadAllBytes(file));

            string oldInner = Path.Join(root, "old-inner");
            Directory.Move(inner, oldInner);
            Directory.CreateDirectory(inner);
            Assert.Throws<IOException>(() => tree.Children(inner, Children));
            Assert.Equal(bytes, File.ReadAllBytes(Path.Join(oldInner, "retired.bin")));
        }
        finally { Directory.Delete(fixture, recursive: true); }
    }

    [Fact]
    public void Held_folder_refuses_a_replaced_root()
    {
        if (!OperatingSystem.IsLinux()) return;
        string fixture = Directory.CreateTempSubdirectory("filecat-source-tree-").FullName;
        try
        {
            string root = Path.Join(fixture, "source");
            Directory.CreateDirectory(root);
            File.WriteAllBytes(Path.Join(root, "a.bin"), [0x41]);
            var review = Assert.IsType<SourcePathReview>(SourcePathReview.Capture(root, new PortableFileOperations()));
            using var tree = new LinuxCopySourceTree(root, review);
            Directory.Move(root, Path.Join(fixture, "retired"));
            Directory.CreateDirectory(root);
            File.WriteAllBytes(Path.Join(root, "a.bin"), [0x4e]);
            Assert.False(tree.RootStillNamed());
            Assert.Throws<IOException>(() => tree.Children(root, Children));
            Assert.Equal([0x41], File.ReadAllBytes(Path.Join(fixture, "retired", "a.bin")));
            Assert.Equal([0x4e], File.ReadAllBytes(Path.Join(root, "a.bin")));
        }
        finally { Directory.Delete(fixture, recursive: true); }
    }
}
