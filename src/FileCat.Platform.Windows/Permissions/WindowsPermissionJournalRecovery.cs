using FileCat.Core.Jobs;
using FileCat.Core.Permissions;
using FileCat.Core.Resources;

namespace FileCat.Platform.Windows.Permissions;

/// <summary>Read-only NTFS permission journal discovery and fresh current-object inspection for the terminal.</summary>
public static class WindowsPermissionJournalRecovery
{
    public static IReadOnlyList<InterruptedJob> Scan(string journalDirectory, CancellationToken cancellation = default)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("NTFS permission history requires Windows.");
        string path = Path.Join(journalDirectory, PermissionJournalNames.Directory);
        if (!Directory.Exists(path)) return [];
        using var directory = new WindowsAnalysisPrivateDirectory(journalDirectory, PermissionJournalNames.Directory);
        return PermissionJournalRecovery.Scan(directory, path, cancellation, pruneFinished: false);
    }

    public static PermissionCurrentObservation InspectCurrent(InterruptedJob job, int sourceIndex,
        CancellationToken cancellation = default)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Current NTFS ACL inspection requires Windows.");
        if (!job.IsPermissions || job.PermissionReview is not { ServerPath: false } review ||
            sourceIndex < 0 || sourceIndex >= job.Sources.Count)
            throw new ArgumentException("Select a retained local permissions source.", nameof(job));
        string path = job.Sources[sourceIndex];
        var subject = new PermissionSubject(Location.FileSystem(path), path, path,
            new PermissionAuthority(PermissionAuthorityKind.Local, "local", 0), PermissionObjectKind.Unknown,
            PermissionLinkPolicy.NoFollow);
        using var inspection = new WindowsPermissionService().Inspect(subject,
            WindowsPermissionService.DiscretionarySections, cancellation);
        var snapshot = inspection.Snapshot;
        var access = snapshot.Access;
        var acl = access.Value?.Acl as WindowsDacl;
        if (snapshot.Binding is not { } binding)
            return new(path, null, null, null,
                snapshot.BindingProblem ?? access.Reason ?? "The current NTFS path could not be bound.")
            {
                AccessStatus = access.Status,
                WindowsAclForm = acl?.Form,
                WindowsAccessEntries = acl?.Entries ?? [],
                OwnerId = snapshot.Owner.Value?.Id,
            };
        var calls = review.Calls.Where(call => call.Target == sourceIndex).OrderBy(call => call.Step).ToArray();
        string[] retained = calls.Select(call => call.IdentityDigest).Distinct(StringComparer.Ordinal).ToArray();
        bool? same = retained.Length == 1 ? retained[0] == PermissionJournalNames.IdentityDigest(binding.Identity) : null;
        string? relation = null;
        if (same == true && calls.LastOrDefault(call => call.Section == PermissionSections.Access) is { } security)
        {
            string? digest;
            try { digest = PermissionRevision.Read(snapshot, WindowsPermissionService.DiscretionarySections)?.Digest; }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) { digest = null; }
            relation = digest is null ? "Current security revision is unavailable" :
                digest == security.Expected ? "Matches the last retained expected security revision" :
                digest == security.Observed ? "Matches the last retained observed security revision" :
                digest == security.Before ? "Matches the last retained before security revision" :
                "Differs from the last retained before and expected security revisions";
        }
        return new(path, null, binding.Identity, same,
            retained.Length > 1 ? "The retained calls disagree on the original identity." : null)
        {
            AccessStatus = access.Status,
            WindowsAclForm = acl?.Form,
            WindowsAccessEntries = acl?.Entries ?? [],
            OwnerId = snapshot.Owner.Value?.Id,
            SecurityRevisionRelation = relation,
        };
    }
}
