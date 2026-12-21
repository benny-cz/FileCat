using FileCat.Core.Archives;
using FileCat.Core.Archives.Linux;
using FileCat.Core.Archives.MacOS;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Analysis;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Archives.Writing;

/// <summary>Composes the installed Unix terminal's archive jobs through the same release routes as desktop.</summary>
internal static class ArchiveMutationHost
{
    /// <summary>Give both archive listings the same route and availability facts as the job manager.</summary>
    internal static void BindProviders(JobManager jobs, ZipProvider zip, ArchiveProvider archives)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(zip);
        ArgumentNullException.ThrowIfNull(archives);
        archives.MutationAvailability = plan => jobs.CanReviewArchive(plan) ? jobs.ArchiveAvailability(plan)
            : ArchiveJobAvailability.Unqualified;
        zip.RouteComposed = jobs.CoversArchive;
        zip.MutationAvailability = archives.MutationAvailability;
    }

    internal static (bool Available, string? Reason) Availability(JobManager jobs, ArchivePlan plan, bool fresh = false)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(plan);
        var state = fresh ? jobs.ArchiveAvailabilityNow(plan) : jobs.ArchiveAvailability(plan);
        // No writer at all for the format here (Linux ARM64, Windows ARM64): Pack's review is shown before anything is written,
        // so it gives the system's reason, not the job refusal's "The archive was not changed." (O21, as the desktop's note).
        return (state.Available, ReferenceEquals(state, ArchiveJobAvailability.Unqualified)
            ? ArchiveWriteRoutes.Reason(ArchiveWriteRouteRefusal.RuntimeNotQualified) : state.Reason);
    }

    internal static Job Submit(JobManager jobs, ArchivePlan plan, string description, Action<Job>? register = null)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        return jobs.SubmitArchive(plan, description: description, register: register);
    }

    /// <summary>Bind the terminal's reviewed local roots to a new archive before native input capture.</summary>
    internal static ArchivePlan PlanNew(string path, IReadOnlyList<ArchiveChange> changes,
        ArchiveWriteProfile profile, IReadOnlyDictionary<string, SourcePathReview> expectedRoots) =>
        new ArchivePlan(path, null, changes, Profile: profile) { ExpectedSourceRoots = expectedRoots };

    internal static JobManager CreateUnixJobs(IFileSystemOperations files, ProviderRegistry providers, string journals,
        AccountMutationCoordinator mutationOwner, LinuxHeldJournalDirectory? heldJournals)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("The Unix archive worker is available only on Linux and macOS.");
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(mutationOwner);
        ArgumentException.ThrowIfNullOrEmpty(journals);

        string? executable = Environment.ProcessPath;
        var backends = executable is null ? null : ArchiveWriteRoutes.Compose(ArchiveWriteRoutes.Qualified,
            ArchiveHostRouteFacts.RuntimeIdentifier(),
            format => OperatingSystem.IsLinux() ? LinuxArchiveJobBackend.Create(format, executable)
                : MacArchiveJobBackend.Create(format, executable),
            ArchiveHostRouteFacts.FileSystemOf, UnixArchiveJobBackend.TargetProblem);
        return new JobManager(files, providers, journals, backends ?? ArchiveJobBackends.Empty,
            new NoStorageTransforms(),
            createPermissionJournal: (leaf, ct) => UnixAnalysisPrivateDirectory.CreatePermissionJournal(journals, leaf, ct),
            mutationCoordinator: mutationOwner, heldJournalDirectory: heldJournals);
    }
}
