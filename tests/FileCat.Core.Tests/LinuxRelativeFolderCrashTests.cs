using System.Diagnostics;
using FileCat.Core.Jobs;

namespace FileCat.Core.Tests;

public sealed class LinuxRelativeFolderCrashTests
{
    [Fact]
    public void Killed_copy_retains_its_created_folder_receipt_and_reports_current_identity()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The relative-folder crash boundary requires Linux."); return; }
        string root = Directory.CreateTempSubdirectory("filecat-relative-folder-crash-").FullName;
        try
        {
            string source = Directory.CreateDirectory(Path.Join(root, "source", "one", "deep")).FullName;
            string original = Path.Join(source, "a.bin");
            File.WriteAllBytes(original, [0x41, 0x00, 0x61]);
            string destination = Directory.CreateDirectory(Path.Join(root, "destination")).FullName;
            string existing = Directory.CreateDirectory(Path.Join(destination, "one")).FullName;
            string sentinel = Path.Join(existing, "sentinel.bin");
            File.WriteAllBytes(sentinel, [0x51]);
            string created = Path.Join(existing, "deep");
            string harness = Path.Join(AppContext.BaseDirectory, "FileCat.CoreCrashHarness");
            Assert.True(File.Exists(harness), "The published Linux crash harness is required.");
            var start = new ProcessStartInfo(harness) { UseShellExecute = false, RedirectStandardError = true };
            start.ArgumentList.Add("--copy-relative-folder-crash");
            start.ArgumentList.Add(root);
            using (var child = Process.Start(start) ?? throw new IOException("The crash harness did not start."))
            {
                Assert.True(child.WaitForExit(20_000), "The crash harness did not reach its folder receipt.");
                Assert.NotEqual(0, child.ExitCode);
            }
            string journalPath = Assert.Single(Directory.EnumerateFiles(Path.Join(root, "journals"), "job-*.fcj"));
            var records = JobJournal.ReadAll(journalPath);
            Assert.Contains(records, record => record.Type == "copy-directory" && record.Get("path") == created);
            Assert.DoesNotContain(records, record => record.Type == "end");
            var interrupted = Assert.Single(JournalRecovery.Scan(Path.Join(root, "journals"), prune: false));
            Assert.True(interrupted.IsReviewedLocalCopy);
            var receipt = Assert.Single(interrupted.CopyDirectories);
            Assert.Equal(created, receipt.Path);
            Assert.Equal(CopyDirectoryPresence.Matching, CopyDirectoryObservation.Observe(receipt));
            Assert.Empty(Directory.GetFileSystemEntries(created));
            Assert.Equal(new byte[] { 0x41, 0x00, 0x61 }, File.ReadAllBytes(original));
            Assert.Equal(new byte[] { 0x51 }, File.ReadAllBytes(sentinel));

            Directory.Move(created, created + "-original");
            Directory.CreateDirectory(created);
            Assert.Equal(CopyDirectoryPresence.Different, CopyDirectoryObservation.Observe(receipt));
            Assert.Empty(Directory.GetFileSystemEntries(created));
            Assert.Equal(new byte[] { 0x51 }, File.ReadAllBytes(sentinel));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
