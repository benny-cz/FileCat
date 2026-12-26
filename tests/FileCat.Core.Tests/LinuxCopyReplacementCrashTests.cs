using System.Diagnostics;
using FileCat.Core.Jobs;

namespace FileCat.Core.Tests;

public sealed class LinuxCopyReplacementCrashTests
{
    [Theory]
    [InlineData("before-retire")]
    [InlineData("after-retire")]
    [InlineData("after-publish")]
    public void Killed_replacement_preserves_the_recorded_names_and_unfinished_journal(string boundary)
    {
        if (!OperatingSystem.IsLinux()) return;
        string root = Directory.CreateTempSubdirectory("filecat-replace-crash-").FullName;
        try
        {
            string source = Path.Join(root, "source.bin");
            string destination = Path.Join(root, "destination");
            string target = Path.Join(destination, "source.bin");
            Directory.CreateDirectory(destination);
            File.WriteAllBytes(source, "A\0a"u8.ToArray());
            File.WriteAllBytes(target, "OLD"u8.ToArray());
            string harness = Path.Join(AppContext.BaseDirectory, "FileCat.CoreCrashHarness");
            Assert.True(File.Exists(harness), "The published Linux crash harness is required.");
            var start = new ProcessStartInfo(harness) { UseShellExecute = false, RedirectStandardError = true };
            start.ArgumentList.Add("--copy-replace-crash");
            start.ArgumentList.Add(root);
            start.ArgumentList.Add(boundary);
            using (var child = Process.Start(start) ?? throw new IOException("The crash harness did not start."))
            {
                Assert.True(child.WaitForExit(20_000), "The crash harness did not reach its selected boundary.");
                Assert.NotEqual(0, child.ExitCode);
            }
            string journalPath = Assert.Single(Directory.EnumerateFiles(Path.Join(root, "journals"), "job-*.fcj"));
            var records = JobJournal.ReadAll(journalPath);
            Assert.Contains(records, record => record.Type == "copy-anonymous");
            Assert.Contains(records, record => record.Type == "intent" && record.Get("op") == "replace");
            string recovery = Assert.Single(records, record => record.Type == "replacement-recovery").Get("path")!;
            Assert.Equal(destination, Path.GetDirectoryName(recovery));
            Assert.DoesNotContain(records, record => record.Type is "done" or "end");
            var interrupted = Assert.Single(JournalRecovery.Scan(Path.Join(root, "journals"), prune: false));
            Assert.Equal(recovery, Assert.Single(interrupted.OpenIntents).RecoveryPath);
            Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(source));
            Assert.Equal(boundary == "after-publish" ? "A\0a"u8.ToArray() :
                boundary == "before-retire" ? "OLD"u8.ToArray() : null,
                File.Exists(target) ? File.ReadAllBytes(target) : null);
            Assert.Equal(boundary == "before-retire" ? null : "OLD"u8.ToArray(),
                File.Exists(recovery) ? File.ReadAllBytes(recovery) : null);
            Assert.Equal(boundary == "before-retire" ? ["source.bin"] : boundary == "after-retire" ? [Path.GetFileName(recovery)] :
                [Path.GetFileName(recovery), "source.bin"],
                Directory.EnumerateFiles(destination).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray());
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
