using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>Read-only archives: browse compressed TAR, ZIP and nested RAR members, read and extract exact bytes.</summary>
public sealed class TerminalArchiveTests
{
    private static void MakeTree(string root)
    {
        Directory.CreateDirectory(Path.Join(root, "docs"));
        File.WriteAllBytes(Path.Join(root, "a.bin"), [0x41, 0x00, 0x61]);
        File.WriteAllText(Path.Join(root, "docs", "readme.txt"), "archived readme\n");
    }

    [Fact]
    public void A_tar_gz_opens_as_a_folder_reads_a_member_and_extracts_exact_bytes_with_skip_for_existing_names()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-tgz");
        string tree = Path.Join(fixture.Root, "tree");
        MakeTree(tree);
        using (var output = File.Create(Path.Join(fixture.Source, "bundle.tar.gz")))
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
            TarFile.CreateFromDirectory(tree, gzip, includeBaseDirectory: false);
        File.WriteAllText(Path.Join(fixture.Destination, "a.bin"), "OLD");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("bundle.tar.gz", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("bundle.tar.gz", StringComparison.Ordinal) &&
            frame.Contains("docs/", StringComparison.Ordinal) && frame.Contains("a.bin", StringComparison.Ordinal)), fixture.Frame());

        // Member removal and folder creation require a qualified native writer.
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Cannot review archive removal", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        fixture.Key("F7");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Cannot create a folder here", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());

        // F3 reads a member from the archive.
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("readme.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("archived readme", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        fixture.Key("Back");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal) && frame.Contains("docs/", StringComparison.Ordinal)),
            fixture.Frame());

        // Extract everything with Skip: the existing a.bin keeps OLD, docs/readme.txt arrives byte for byte.
        fixture.Key("A", KeyMods.Ctrl);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXTRACT", StringComparison.Ordinal) && frame.Contains("Ready.", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("F2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Existing files SKIP; folders MERGE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "docs", "readme.txt"))), fixture.Frame());
        Assert.Equal("archived readme\n", File.ReadAllText(Path.Join(fixture.Destination, "docs", "readme.txt")));
        Assert.Equal("OLD", File.ReadAllText(Path.Join(fixture.Destination, "a.bin")));
        Assert.Empty(Directory.GetFiles(fixture.Destination, ".fc-*", SearchOption.AllDirectories));
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains("\"kind\":\"Extract\"", journal, StringComparison.Ordinal);
        Assert.Contains("\"state\":\"CompletedWithIssues\"", journal, StringComparison.Ordinal);

        // Backspace at the archive's root returns to the folder with the archive focused.
        fixture.Key("Back");
        Assert.True(fixture.WaitFor(frame => frame.Contains(">  bundle.tar.gz", StringComparison.Ordinal)), fixture.Frame());
    }

    [Fact]
    public void Esc_in_the_extract_details_returns_to_the_review_with_its_conflict_choice()
    {
        // Esc goes back one level (M-56): from the details to the review, which keeps its choice; from the review, out.
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-extract-details-esc");
        string tree = Path.Join(fixture.Root, "tree");
        MakeTree(tree);
        ZipFile.CreateFromDirectory(tree, Path.Join(fixture.Source, "bundle.zip"));
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("bundle.zip", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F2");
        Assert.Contains("Existing names: SKIP", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F3");
        Assert.Contains("F3/Esc List", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        string back = fixture.Frame();
        Assert.Contains("=^.^=  EXTRACT", back, StringComparison.Ordinal);
        Assert.Contains("Existing names: SKIP", back, StringComparison.Ordinal);
        Assert.Contains("F3 Details  Esc Cancel", back, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.DoesNotContain("=^.^=  EXTRACT", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
    }

    [Fact]
    public void A_zip_member_extracts_with_its_exact_bytes_and_the_archive_stays_unchanged()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-zip");
        string tree = Path.Join(fixture.Root, "tree");
        MakeTree(tree);
        string zip = Path.Join(fixture.Source, "bundle.zip");
        ZipFile.CreateFromDirectory(tree, zip);
        byte[] before = File.ReadAllBytes(zip);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("bundle.zip", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F4");
        Assert.DoesNotContain("PRIVATE ARCHIVE EDIT", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        Assert.Equal(before, File.ReadAllBytes(zip));
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "a.bin"))), fixture.Frame());
        Assert.Equal(new byte[] { 0x41, 0x00, 0x61 }, File.ReadAllBytes(Path.Join(fixture.Destination, "a.bin")));
        Assert.Equal(before, File.ReadAllBytes(zip));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("tar")]
    public void Replacing_a_reviewed_archive_refuses_extraction_before_destination_writes(string format)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-stale-" + format);
        string tree = Path.Join(fixture.Root, "tree");
        MakeTree(tree);
        string original = Path.Join(fixture.Source, "bundle." + format);
        Create();

        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("bundle." + format, StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());

        File.WriteAllText(Path.Join(tree, "a.bin"), "replacement content");
        string replacement = Path.Join(fixture.Root, "replacement." + format);
        Create(replacement);
        File.Move(replacement, original, overwrite: true);
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.False(File.Exists(Path.Join(fixture.Destination, "a.bin")));
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains("\"state\":\"Failed\"", journal, StringComparison.Ordinal);
        Assert.DoesNotContain("\"kind\":\"publish\"", journal, StringComparison.Ordinal);

        void Create(string? path = null)
        {
            path ??= original;
            if (format == "zip") ZipFile.CreateFromDirectory(tree, path);
            else TarFile.CreateFromDirectory(tree, path, includeBaseDirectory: false);
        }
    }

    [Fact]
    public void A_rar_nested_in_the_corpus_tar_extracts_its_reviewed_member_without_changing_the_outer_archive()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-nested-rar");
        string outer = Path.Join(fixture.Source, "Tar.ContainsRar.tar");
        File.Copy(Path.Join(AppContext.BaseDirectory, "TestData", "Archives", "Tar.ContainsRar.tar"), outer);
        byte[] before = SHA256.HashData(File.ReadAllBytes(outer));

        fixture.Start();
        Assert.True(fixture.WaitListed("Tar.ContainsRar.tar"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Rar.rar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("exe/", StringComparison.Ordinal) &&
            frame.Contains("jpg/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("Down"); // The corpus also has an empty folder before exe in name order.
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("test.exe", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXTRACT", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");

        string extracted = Path.Join(fixture.Destination, "test.exe");
        Assert.True(fixture.WaitIdle(() => File.Exists(extracted)), fixture.Frame());
        Assert.Equal(45056, new FileInfo(extracted).Length);
        // The expected hash was independently extracted from the same corpus TAR with 7-Zip, not through FileCat.
        Assert.Equal("8557928804F57ECC340B3BB38B095A3607474EC8DEB0076F316FCFE02B562106",
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(extracted))));
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(outer)));
        Assert.Contains("\"kind\":\"Extract\"", File.ReadAllText(Assert.Single(fixture.Journals())), StringComparison.Ordinal);
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())), StringComparison.Ordinal);
    }
}
