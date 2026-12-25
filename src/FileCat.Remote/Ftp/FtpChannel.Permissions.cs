using System.Globalization;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Remote.Messages;
using FileCat.Remote.Sftp;

namespace FileCat.Remote.Ftp;

internal sealed partial class FtpChannel
{
    internal PermissionSnapshot[] InspectPermissions(string folder, IReadOnlyList<PermissionSubject> subjects, string protocol,
        PermissionAuthority authority, CancellationToken cancellation)
    {
        Safe(folder);
        if (!folder.StartsWith('/') || folder.Contains('\uFFFD') || folder.Contains("//", StringComparison.Ordinal) ||
            folder.Split('/').Any(part => part is "." or ".."))
            throw Fault.New<IOException>(FtpMsg.FolderPathNotAbsoluteText);
        var names = subjects.Where(subject => CanInspectName(subject.RawLocator)).Select(subject => subject.RawLocator).ToHashSet(StringComparer.Ordinal);
        var found = names.Count == 0 ? null : List(folder, cancellation, job: false, permissionNames: names).Cast<FtpEntry>()
            .Where(entry => names.Contains(entry.Name)).ToLookup(entry => entry.Name, StringComparer.Ordinal);
        var now = DateTimeOffset.UtcNow;
        var results = new PermissionSnapshot[subjects.Count];
        for (int i = 0; i < results.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var subject = subjects[i];
            if (!names.Contains(subject.RawLocator))
            {
                results[i] = Unavailable(subject, PermissionReadStatus.Unsupported, FtpMsg.NameNotInspectedText);
                continue;
            }
            var current = subject with { Authority = authority, DisplayPath = RemotePath.Combine(folder, subject.RawLocator) };
            var entries = found![subject.RawLocator].Take(2).ToArray();
            if (entries.Length != 1)
            {
                results[i] = Unavailable(current, entries.Length == 0 ? PermissionReadStatus.Gone : PermissionReadStatus.Stale, entries.Length == 0
                    ? FtpMsg.NameMissingFromListingText : FtpMsg.NameListedMoreThanOnceText);
                continue;
            }
            var entry = entries[0];
            if (entry.IsLink || entry.IsDirectory != (subject.Kind == PermissionObjectKind.Directory) ||
                !PermissionSnapshots.MatchesListing(subject, entry.Size, entry.ModifiedUtc.Ticks))
            {
                results[i] = Unavailable(current, PermissionReadStatus.Stale, FtpMsg.EntryNotCorroboratedText);
                continue;
            }
            if (entry.PermissionFacts is not { } facts)
            {
                results[i] = Unavailable(current, PermissionReadStatus.Unsupported,
                    FtpMsg.ListingWithoutPermissionsText);
                continue;
            }

            var snapshot = PermissionSnapshots.Create(current, PermissionModel.ServerAttributes, null, PermissionSections.Ordinary, now, facts.Source,
                missingReason: RemoteMsg.FieldNotReportedText) with
            {
                Ftp = new(protocol, facts.Source, now, facts.TransferRights, facts.Unique, facts.OwnerName, facts.GroupName)
            };
            if (facts.Mode is ushort mode) snapshot = snapshot with { Mode = new(PermissionReadStatus.Present, facts.Source, now, mode) };
            if (facts.ListedAccessRules)
                snapshot = snapshot with { Access = new(PermissionReadStatus.Incomplete, facts.Source, now,
                    Reason: FtpMsg.AccessRulesNotDescribedText) };
            else if (facts.InvalidMode) snapshot = snapshot with { Mode = new(PermissionReadStatus.Incomplete, facts.Source, now, Reason: FtpMsg.ModeFactInvalidText) };
            if (facts.Owner is uint uid) snapshot = snapshot with { Owner = PrincipalObservation(PrincipalKind.UnixUser, uid, facts.Source) };
            if (facts.Group is uint gid) snapshot = snapshot with { Group = PrincipalObservation(PrincipalKind.UnixGroup, gid, facts.Source) };
            results[i] = PermissionSnapshots.WithCapabilities(snapshot, PermissionSections.Ordinary);
        }
        return results;

        PermissionObservation<Principal> PrincipalObservation(PrincipalKind kind, uint id, [Technical] string source) =>
            new(PermissionReadStatus.Present, source, now, new Principal(kind, id.ToString(CultureInfo.InvariantCulture), authority.Id));
    }

    internal static PermissionSnapshot Unavailable(PermissionSubject subject, PermissionReadStatus status, LocalizedText reason)
    {
        using var unavailable = PermissionSnapshots.Unavailable(subject, PermissionSections.Ordinary, status, reason);
        return unavailable.Snapshot;
    }

    internal static bool CanInspectName(string name) => RemotePath.ProblemWithName(name) is null && !name.Contains('\uFFFD') &&
        name.IndexOfAny(['\r', '\n', '\\']) < 0 && !char.IsWhiteSpace(name[0]) && !char.IsWhiteSpace(name[^1]);

    internal static FtpPermissionFacts? ReadPermissionFacts(string? raw, string name, bool directory, bool machine)
    {
        if (machine) return FtpPermissionFacts.FromMlsd(raw, name, directory);
        if (string.IsNullOrEmpty(raw) || raw[0] != (directory ? 'd' : '-') || UnixListingPrefix().Match(raw) is not { Success: true } prefix ||
            !raw.AsSpan(prefix.Length).SequenceEqual(name.AsSpan()))
            return null;
        return FtpPermissionFacts.ListedMode(raw.AsSpan(1, 9)) is ushort mode ? new("Unix LIST", mode) { ListedAccessRules = raw[10] == '+' } : null;
    }
}
