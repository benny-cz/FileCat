using System.Text;
using FileCat.Core.FileSystem;

namespace FileCat.Core.Tests;

public sealed class LinuxReviewedTextOutputTests
{
    [Fact]
    public void Publishes_complete_utf8_report_under_a_new_name()
    {
        if (!OperatingSystem.IsLinux()) return;
        InFixture(folder =>
        {
            string path = Path.Combine(folder, "report.txt");
            bool published = false;
            LinuxReviewedTextOutput.SaveNew(path, "report\nλ", () => { }, () => published = true,
                TestContext.Current.CancellationToken);

            Assert.True(published);
            Assert.Equal(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("report\nλ")), File.ReadAllBytes(path));
            Assert.Equal(0x180u, UnixFiles.Stat(path)?.Mode);
            Assert.Single(Directory.EnumerateFileSystemEntries(folder));
        });
    }

    [Fact]
    public void Late_name_claim_preserves_the_competing_file_and_leaves_no_stage()
    {
        if (!OperatingSystem.IsLinux()) return;
        InFixture(folder =>
        {
            string path = Path.Combine(folder, "report.txt");
            bool published = false;
            var error = Assert.Throws<IOException>(() => LinuxReviewedTextOutput.SaveNew(path, "new",
                () => { }, () => published = true, TestContext.Current.CancellationToken,
                beforePublish: () => File.WriteAllText(path, "peer")));

            Assert.Contains("already occupies", error.Message);
            Assert.False(published);
            Assert.Equal("peer", File.ReadAllText(path));
            Assert.Single(Directory.EnumerateFileSystemEntries(folder));
        });
    }

    [Fact]
    public void Replaced_parent_and_linked_parent_are_refused_without_a_report()
    {
        if (!OperatingSystem.IsLinux()) return;
        InFixture(root =>
        {
            string selected = Path.Combine(root, "selected");
            string moved = Path.Combine(root, "moved");
            Directory.CreateDirectory(selected);
            Assert.Throws<IOException>(() => LinuxReviewedTextOutput.SaveNew(
                Path.Combine(selected, "report.txt"), "report", () => { }, () => { },
                TestContext.Current.CancellationToken,
                beforePublish: () => { Directory.Move(selected, moved); Directory.CreateDirectory(selected); }));
            Assert.Empty(Directory.EnumerateFileSystemEntries(selected));
            Assert.Empty(Directory.EnumerateFileSystemEntries(moved));

            string linked = Path.Combine(root, "linked");
            Directory.CreateSymbolicLink(linked, selected);
            Assert.Throws<IOException>(() => LinuxReviewedTextOutput.SaveNew(
                Path.Combine(linked, "report.txt"), "report", () => { }, () => { },
                TestContext.Current.CancellationToken));
            Assert.Empty(Directory.EnumerateFileSystemEntries(selected));
        });
    }

    [Fact]
    public void Cancellation_before_name_claim_leaves_no_output()
    {
        if (!OperatingSystem.IsLinux()) return;
        InFixture(folder =>
        {
            string path = Path.Combine(folder, "report.txt");
            using var cancellation = new CancellationTokenSource();
            Assert.ThrowsAny<OperationCanceledException>(() => LinuxReviewedTextOutput.SaveNew(path,
                new string('x', 100_000), () => { }, () => { }, cancellation.Token,
                beforePublish: cancellation.Cancel));
            Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
        });
    }

    [Fact]
    public void Streaming_writer_failure_leaves_no_visible_prefix()
    {
        if (!OperatingSystem.IsLinux()) return;
        InFixture(folder =>
        {
            string path = Path.Combine(folder, "report.txt");
            Assert.Throws<IOException>(() => LinuxReviewedTextOutput.SaveNewLines(path,
                writer => { writer.WriteLine("written prefix"); throw new IOException("producer failed"); },
                () => { }, () => { }, TestContext.Current.CancellationToken));
            Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
        });
    }

    private static void InFixture(Action<string> run)
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-report-output-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try { run(root); }
        finally { Directory.Delete(root, recursive: true); }
    }
}
