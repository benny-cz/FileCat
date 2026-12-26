using System.Diagnostics;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

/// <summary>
/// A separate process admits a continuation through the real job manager and is killed at one boundary.
/// The test process then plays the restarted owner and checks the durable lineage, the claims released by
/// the kernel, and that no worker wrote to the destination.
/// </summary>
public sealed class ContinuationCrashTests
{
    [Theory]
    [InlineData("after-claim", "plain")]
    [InlineData("reserved", "plain")]
    [InlineData("child-journal", "plain")]
    [InlineData("after-disposition", "plain")]
    [InlineData("after-claim", "held")]
    [InlineData("reserved", "held")]
    [InlineData("child-journal", "held")]
    [InlineData("after-disposition", "held")]
    public async Task Killed_continuation_leaves_one_provable_owner_and_no_destination_write(string boundary, string route)
    {
        Assert.SkipWhen(route == "held" && !OperatingSystem.IsLinux(), "The held journal directory is the Linux terminal route.");
        StateWriteTestAuthority.RequireOrdinaryProcess();
        string root = Directory.CreateTempSubdirectory("filecat-continuation-crash-").FullName;
        try
        {
            string source = Path.Join(root, "source", "a.bin");
            string destination = Path.Join(root, "destination");
            string journals = Path.Join(root, "journal");
            string coordination = Path.Join(root, "coordination");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            Directory.CreateDirectory(destination);
            Directory.CreateDirectory(journals);
            Directory.CreateDirectory(coordination);
            File.WriteAllBytes(source, "A\0a"u8.ToArray());
            var request = new JobRequest
            {
                Kind = JobKind.Copy,
                Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
                Destination = Location.FileSystem(destination),
            };
            var predecessorJob = new Job(request, LocalizedText.Rendered("Copy fixture"), "fixture", [], []);
            string predecessorPath;
            using (var journal = JobJournal.Create(journals, predecessorJob)) predecessorPath = journal.Path;
            if (!OperatingSystem.IsWindows())
            {
                const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
                File.SetUnixFileMode(journals, Private);
                File.SetUnixFileMode(coordination, Private);
                File.SetUnixFileMode(predecessorPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            byte[] predecessorBefore = File.ReadAllBytes(predecessorPath);
            string parentId = predecessorJob.Id.ToString("N");

            string harness = Path.Join(AppContext.BaseDirectory,
                OperatingSystem.IsWindows() ? "FileCat.CoreCrashHarness.exe" : "FileCat.CoreCrashHarness");
            Assert.True(File.Exists(harness), "The crash harness is required beside the test assembly.");
            var start = new ProcessStartInfo(harness)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            start.ArgumentList.Add("--continuation-crash");
            start.ArgumentList.Add(root);
            start.ArgumentList.Add(boundary);
            start.ArgumentList.Add(route);
            string output, errors;
            using (var child = Process.Start(start) ?? throw new IOException("The crash harness did not start."))
            {
                var stderr = child.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
                output = await child.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
                Assert.True(child.WaitForExit(30_000), "The crash harness did not reach its selected boundary.");
                errors = await stderr;
                // Only the selected kill may end the harness: SIGKILL on Unix, TerminateProcess(-1) on Windows.
                Assert.True(child.ExitCode == (OperatingSystem.IsWindows() ? -1 : 137), $"exit {child.ExitCode}: {errors}");
                Assert.DoesNotContain("Unhandled exception", errors, StringComparison.Ordinal);
            }
            string childId = Assert.Single(output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                line => line.StartsWith("CHILD ", StringComparison.Ordinal))["CHILD ".Length..];
            Assert.True(Guid.TryParseExact(childId, "N", out _), output);

            // The restarted owner: no worker ran, the source is intact and the dead process's claims are gone.
            Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(source));
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
            using var owner = new AccountMutationCoordinator(coordination);
            using (Assert.IsType<AccountMutationCoordinator.Lease>(owner.TryAcquire())) { }

            var parentRecords = JobJournal.ReadAll(predecessorPath);
            var journalFiles = Directory.EnumerateFiles(journals, "job-*.fcj").ToArray();
            var pending = JournalRecovery.Scan(journals);
            var providers = new ProviderRegistry();
            providers.Register(new LocalFileSystemProvider());
            using var held = route == "held" ? LinuxHeldJournalDirectory.Open(journals) : null;
            var manager = held is not null
                ? JobManager.WithMutationOwner(new UnixFileOperations(), providers, journals, owner, held)
                : new JobManager(new PortableFileOperations(), providers, journals, ArchiveJobBackends.Empty,
                    new NoStorageTransforms(), mutationCoordinator: owner);
            manager.MaxConcurrent = 0;

            switch (boundary)
            {
                case "after-claim":
                {
                    // Death before the durable reservation leaves the predecessor exactly as recorded.
                    Assert.Equal(predecessorBefore, File.ReadAllBytes(predecessorPath));
                    Assert.Equal([predecessorPath], journalFiles);
                    var retryable = Assert.Single(pending);
                    Assert.Equal(parentId, retryable.JournalId);
                    Assert.False(retryable.ContinuationReserved);
                    Assert.True(retryable.CanContinueTransfer);
                    using (var again = manager.BeginContinuation(retryable, request)) again.Verify();
                    Assert.Equal(predecessorBefore, File.ReadAllBytes(predecessorPath));
                    break;
                }
                case "reserved":
                {
                    // The durable assignment blocks another child and generic closure until reviewed.
                    var reservation = Assert.Single(parentRecords, r => r.Type == "continuation-reservation");
                    Assert.Equal(childId, reservation.Get("child"));
                    Assert.DoesNotContain(parentRecords, r => r.Type is "continuation-disposition" or "end");
                    Assert.Equal([predecessorPath], journalFiles);
                    var blocked = Assert.Single(pending);
                    Assert.True(blocked.ContinuationReserved);
                    Assert.Equal(childId, blocked.ContinuationChildId);
                    Assert.False(blocked.CanContinueTransfer);
                    byte[] reserved = File.ReadAllBytes(predecessorPath);
                    Assert.False(JournalRecovery.TryClose(blocked, LocalizedText.Rendered("would hide the assigned child")));
                    Assert.Throws<InvalidDataException>(() => manager.BeginContinuation(blocked, request));
                    Assert.Equal(reserved, File.ReadAllBytes(predecessorPath));
                    break;
                }
                case "child-journal":
                {
                    // Both records survive for lineage review; neither can start another transfer.
                    Assert.Contains(parentRecords, r => r.Type == "continuation-reservation" && r.Get("child") == childId);
                    Assert.DoesNotContain(parentRecords, r => r.Type is "continuation-disposition" or "end");
                    string childPath = Assert.Single(journalFiles, path => path != predecessorPath);
                    var childBegin = Assert.Single(JobJournal.ReadAll(childPath), r => r.Type == "begin");
                    Assert.Equal(childId, childBegin.Get("id"));
                    Assert.Equal(parentId, childBegin.Get("continuationOf"));
                    Assert.DoesNotContain(JobJournal.ReadAll(childPath), r => r.Type == "end");
                    Assert.Equal(2, pending.Count);
                    var parent = Assert.Single(pending, j => j.JournalId == parentId);
                    var assigned = Assert.Single(pending, j => j.JournalId == childId);
                    Assert.True(parent.ContinuationReserved);
                    Assert.Equal(parentId, assigned.ContinuationParentId);
                    Assert.True(assigned.JournalDamaged);
                    Assert.False(assigned.CanContinueTransfer);
                    Assert.False(JournalRecovery.TryClose(parent, LocalizedText.Rendered("abandoned")));
                    Assert.Throws<InvalidDataException>(() => manager.BeginContinuation(parent, request));
                    Assert.Throws<InvalidDataException>(() => manager.BeginContinuation(assigned, request));
                    break;
                }
                case "after-disposition":
                {
                    // The predecessor is closed by its disposition; the queued child owns the outcome.
                    var disposition = Assert.Single(parentRecords, r => r.Type == "continuation-disposition");
                    Assert.Equal(childId, disposition.Get("child"));
                    Assert.Equal("end", parentRecords[^1].Type);
                    Assert.DoesNotContain(pending, j => j.JournalId == parentId);
                    var assigned = Assert.Single(pending);
                    Assert.Equal(childId, assigned.JournalId);
                    Assert.Equal(parentId, assigned.ContinuationParentId);
                    Assert.False(assigned.JournalDamaged);
                    Assert.True(assigned.CanContinueTransfer);
                    break;
                }
            }
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
