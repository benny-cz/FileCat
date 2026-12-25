using System.Globalization;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Remote.Messages;
using Renci.SshNet.Sftp;

namespace FileCat.Remote.Sftp;

public sealed partial class SftpProvider
{
    internal ReviewedPermissionOperation PrepareSftpPermissionOperation(PermissionSubject subject, ItemRef source, PermissionDraft draft,
        CancellationToken cancellation)
    {
        var review = PrepareSftpPermissionPathReview(subject, cancellation);
        try
        {
            var plan = SftpPermissionMutation.Preview(review, subject.Authority, draft);
            return SftpPermissionMutation.Prepare(review, subject, source, plan, GetDeviceKey(source.Parent));
        }
        catch { review.Dispose(); throw; }
    }

    internal SftpPermissionEdit BeginSftpPermissionEdit(PermissionSnapshot snapshot, ItemRef selected, CancellationToken ct)
    {
        var subject = snapshot.Subject;
        if (snapshot.Sftp is not { ChangeRefusal: null } || snapshot.ServerState is not { } expected ||
            selected.Parent != subject.OriginalLocation || selected.Name != subject.RawLocator || selected.Flags.HasFlag(EntryFlags.Link) ||
            selected.Kind != (subject.Kind == PermissionObjectKind.File ? EntryKind.File : EntryKind.Directory))
            throw Fault.New<RefusedOperationException>(SftpMsg.InspectOriginalBeforeReviewText);
        string device = GetDeviceKey(selected.Parent);
        var review = PrepareSftpPermissionPathReview(subject, ct);
        try
        {
            if (!review.EditorQualified)
                throw Fault.New<RefusedOperationException>(SftpServerQualification.EditorRefusal);
            var leaf = review.Evidence.Leaf;
            var target = SftpPermissionMutation.Target(review.Authority, subject, review.Evidence.Path, device);
            if (expected != SftpPermissionMutation.ServerState(target, leaf) ||
                snapshot.Mode.Value != (ushort)(leaf.Permissions!.Value & 0xfff) ||
                snapshot.Owner.Value?.Id != leaf.UserId?.ToString(CultureInfo.InvariantCulture) ||
                snapshot.Group.Value?.Id != leaf.GroupId?.ToString(CultureInfo.InvariantCulture))
                throw Fault.New<SftpPermissionPathConflictException>(SftpMsg.OriginalPathOrPermissionsChangedText);
            return new(review, subject, selected, device);
        }
        catch { review.Dispose(); throw; }
    }

    internal SftpPermissionPathReview PrepareSftpPermissionPathReview(PermissionSubject subject, CancellationToken cancellation)
    {
        if (ReviewedPermissionOperation.ProcessRefusal() is { } processRefusal)
            throw Fault.New<RefusedOperationException>(processRefusal);
        var location = subject.OriginalLocation;
        if (location.Scheme != Schemes.Sftp || Profile(location) is not { Protocol: RemoteProtocols.Sftp } profile ||
            subject.Authority.Kind != PermissionAuthorityKind.RemoteSession || subject.Authority.Id != profile.Id ||
            subject.LinkPolicy != PermissionLinkPolicy.NoFollow ||
            subject.Kind is not (PermissionObjectKind.File or PermissionObjectKind.Directory) ||
            RemotePath.ProblemWithName(subject.RawLocator) is not null)
            throw Fault.New<RefusedOperationException>(SftpMsg.ReviewNeedsFileOrFolderText);

        var lease = Lease(location, cancellation);
        try
        {
            var folder = Resolve(location, lease.Channel);
            if (!folder.StartsWith('/'))
                throw Fault.New<RefusedOperationException>(SftpMsg.ReviewNeedsAbsoluteFolderText);
            return new(lease, profile, () => Profile(location), ct => Lease(location, ct), subject,
                RemotePath.Combine(folder, subject.RawLocator), cancellation);
        }
        catch (Exception error)
        {
            if (error is RemoteDisconnectedException) lease.Broken = true;
            lease.Dispose();
            throw;
        }
    }

    public PermissionSnapshot[] InspectSftpPermissions(Location location, IReadOnlyList<PermissionSubject> subjects, CancellationToken ct)
    {
        if (Profile(location) is not { Protocol: RemoteProtocols.Sftp } profile ||
            subjects.Any(subject => subject.OriginalLocation != location || subject.Authority.Kind != PermissionAuthorityKind.RemoteSession ||
                subject.Authority.Id != profile.Id || subject.Kind is not (PermissionObjectKind.File or PermissionObjectKind.Directory or PermissionObjectKind.Link)))
            return AllUnavailable(PermissionReadStatus.Unsupported, SftpMsg.EntriesWithoutAuthorityText);

        try
        {
            using var lease = Lease(location, ct);
            if (lease.Channel is not SshNetChannel channel)
                return AllUnavailable(PermissionReadStatus.Unsupported, SftpMsg.NoPermissionsReaderText);
            try
            {
                var authority = channel.CaptureAuthority(profile, lease.Generation);
                var extensions = channel.SecurityExtensions();
                LocalizedText? changeRefusal = SftpServerQualification.Refusal(channel.ServerVersion, extensions)
                    ?? (SftpServerQualification.SupportsUnchangedUid(channel.ServerVersion) ? null : SftpServerQualification.EditorRefusal);
                LocalizedText? modeRefusal = lease.ModeWritesRefused ? SftpMsg.ModeChangesRefusedText : null;
                string folder = Resolve(location, channel);
                var names = new Dictionary<(uint User, uint Group), SftpAccountNames?>();
                var observations = subjects.Select(subject => Read(subject, folder, channel, authority, GetDeviceKey(location),
                    changeRefusal, modeRefusal, names, ct)).ToArray();
                if (!lease.IsCurrent || Profile(location) != profile || channel.CaptureAuthority(profile, lease.Generation) != authority)
                    return AllUnavailable(PermissionReadStatus.Stale, SftpMsg.SftpConnectionChangedText);
                return observations;
            }
            catch (RemoteDisconnectedException) { lease.Broken = true; throw; }
        }
        catch (NotSupportedException error) { return AllUnavailable(PermissionReadStatus.Unsupported, ErrorText.ForPeople(error)); }
        catch (UnauthorizedAccessException) { return AllUnavailable(PermissionReadStatus.Denied, SftpMsg.PermissionsReadDeniedText); }
        catch (IOException error) { return AllUnavailable(PermissionReadStatus.Failed, ErrorText.ForPeople(error)); }

        PermissionSnapshot[] AllUnavailable(PermissionReadStatus status, LocalizedText reason) =>
            subjects.Select(subject => Unavailable(subject, status, reason)).ToArray();
    }

    private static PermissionSnapshot Read(PermissionSubject subject, string folder, SshNetChannel channel, SftpServerAuthority authority,
        string device, LocalizedText? changeRefusal, LocalizedText? modeRefusal, Dictionary<(uint User, uint Group), SftpAccountNames?> names, CancellationToken ct)
    {
        if (RemotePath.ProblemWithName(subject.RawLocator) is not null)
            return Unavailable(subject, PermissionReadStatus.Unsupported, SftpMsg.NameNotAddressedExactlyText);
        string path = RemotePath.Combine(folder, subject.RawLocator);
        var current = subject with { DisplayPath = path, Authority = subject.Authority with { Generation = authority.Generation } };
        RemoteSecurityAttributes observed;
        try { observed = channel.ReadExactSecurity(path, ct); }
        catch (ArgumentException) { return Unavailable(current, PermissionReadStatus.Unsupported, SftpMsg.PathNotEncodedExactlyText); }
        catch (FileNotFoundException) { return Unavailable(current, PermissionReadStatus.Gone, SftpMsg.PathGoneText); }
        catch (UnauthorizedAccessException) { return Unavailable(current, PermissionReadStatus.Denied, SftpMsg.PermissionsReadDeniedText); }
        catch (IOException error) when (error is not RemoteDisconnectedException)
        { return Unavailable(current, PermissionReadStatus.Failed, ErrorText.ForPeople(error)); }

        uint? type = observed.Permissions & 0xf000u;
        bool typeMatches = type switch
        {
            null or 0 => true,
            0xa000 => subject.Kind == PermissionObjectKind.Link,
            0x4000 => subject.Kind == PermissionObjectKind.Directory,
            _ => subject.Kind == PermissionObjectKind.File
        };
        if (!typeMatches ||
            subject.ListedSize is long expectedSize && observed.Size is ulong size && (ulong)expectedSize != size ||
            subject.ListedModifiedUtcTicks is long expectedTime && observed.ModifiedUtc is DateTime mtime && expectedTime != mtime.Ticks)
            return Unavailable(current, PermissionReadStatus.Stale, SftpMsg.AttributesDifferFromListingText);

        const string source = SftpPermissionMutation.Source;
        var now = DateTimeOffset.UtcNow;
        bool ordinary = (type is 0x4000 or 0x8000) && (subject.Kind is PermissionObjectKind.File or PermissionObjectKind.Directory);
        bool complete = (observed.Flags & 0xfu) == 0xfu && observed.Size.HasValue && observed.ModifiedUtc.HasValue &&
            observed.UserId is < uint.MaxValue && observed.GroupId is < uint.MaxValue;
        changeRefusal ??= !ordinary ? SftpMsg.ChangesNeedOrdinaryItemText
            : !complete ? SftpMsg.ChangesNeedCompleteReportText
            : authority.User == "root" || observed.UserId == 0 ? SftpMsg.ChangesNeedNonRootOwnerText
            : null;
        var snapshot = PermissionSnapshots.Create(current, PermissionModel.ServerAttributes, null, PermissionSections.Ordinary, now, source,
            missingReason: RemoteMsg.FieldNotReportedText) with
        {
            Sftp = new(now, type switch
            {
                0x4000 => SftpMsg.TypeFolderText,
                0x8000 => SftpMsg.TypeFileText,
                0xa000 => SftpMsg.TypeSymbolicLinkText,
                0x1000 => SftpMsg.TypeFifoText,
                null or 0 => SftpMsg.TypeUnreportedText,
                _ => SftpMsg.TypeSpecialObjectText
            }, changeRefusal, Connection: authority.Display, ModeChangeRefusal: modeRefusal),
            ServerState = ordinary && complete
                ? SftpPermissionMutation.ServerState(SftpPermissionMutation.Target(authority, current, path, device), observed) : null
        };
        if (observed.Permissions is uint permissions)
            snapshot = snapshot with { Mode = new(PermissionReadStatus.Present, source, now, (ushort)(permissions & 0xfff)) };
        if (observed.UserId is uint uid && observed.GroupId is uint gid)
        {
            if (!names.TryGetValue((uid, gid), out var labels))
            {
                try { labels = channel.LookupSecurityNames(uid, gid, ct); }
                catch (IOException error) when (error is not RemoteDisconnectedException) { }
                catch (UnauthorizedAccessException) { }
                catch (System.Text.DecoderFallbackException) { }
                names.Add((uid, gid), labels);
            }
            snapshot = snapshot with
            {
                Owner = Principal(PrincipalKind.UnixUser, uid), Group = Principal(PrincipalKind.UnixGroup, gid),
                Sftp = snapshot.Sftp! with { UserName = labels?.User, GroupName = labels?.Group }
            };
        }
        return PermissionSnapshots.WithCapabilities(snapshot, PermissionSections.Ordinary);

        PermissionObservation<Principal> Principal(PrincipalKind kind, uint id) => new(PermissionReadStatus.Present, source, now,
            new Principal(kind, id.ToString(CultureInfo.InvariantCulture), authority.ProfileId));
    }

    private static PermissionSnapshot Unavailable(PermissionSubject subject, PermissionReadStatus status, LocalizedText reason)
    {
        using var inspection = PermissionSnapshots.Unavailable(subject, PermissionSections.Ordinary, status, reason, SftpPermissionMutation.Source);
        return inspection.Snapshot;
    }
}
