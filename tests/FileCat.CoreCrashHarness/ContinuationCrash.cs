using System.Diagnostics;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.State;

/// <summary>
/// Process-death witnesses for a continuation handoff. The parent test records one interrupted Copy; this
/// process admits its continuation through the real <see cref="JobManager"/> and is killed at one boundary:
/// after the exclusive claim, after the durable reservation, after the child's journal exists, or after the
/// predecessor's disposition. The child worker never starts.
/// </summary>
internal static class ContinuationCrash
{
    internal static int Run(string root, string boundary, string route)
    {
        if (!Path.IsPathFullyQualified(root) ||
            !Path.GetFileName(root).StartsWith("filecat-continuation-crash-", StringComparison.Ordinal) ||
            boundary is not ("after-claim" or "reserved" or "child-journal" or "after-disposition") ||
            route is not ("plain" or "held") || route == "held" && !OperatingSystem.IsLinux()) return 64;
        string journals = Path.Join(root, "journal");
        var predecessor = JournalRecovery.Scan(journals).Single();
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        using var owner = new AccountMutationCoordinator(Path.Join(root, "coordination"));
        LinuxHeldJournalDirectory? held = route == "held" ? LinuxHeldJournalDirectory.Open(journals) : null;
        var manager = held is not null
            ? JobManager.WithMutationOwner(new UnixFileOperations(), providers, journals, owner, held)
            : new JobManager(new PortableFileOperations(), providers, journals, ArchiveJobBackends.Empty,
                new NoStorageTransforms(), mutationCoordinator: owner);
        manager.MaxConcurrent = 0;
        manager.ContinuationBoundaryForTest = point => { if (point == boundary) Die(); };
        var request = new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(predecessor.Sources[0], EntryKind.File)],
            Destination = Location.Deserialize(predecessor.Destination),
        };
        var admission = manager.BeginContinuation(predecessor, request);
        Console.Out.WriteLine("CHILD " + admission.ChildId.ToString("N"));
        Console.Out.Flush();
        if (boundary == "after-claim") Die();
        manager.SubmitContinuation(admission);
        if (boundary == "after-disposition") Die();
        return 65; // Each selected boundary must terminate this process before it returns.
    }

    private static void Die()
    {
        Process.GetCurrentProcess().Kill();
        Thread.Sleep(Timeout.Infinite);
    }
}
