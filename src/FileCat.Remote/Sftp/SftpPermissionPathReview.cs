using System.Collections.Immutable;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.State;
using FileCat.Remote.Messages;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace FileCat.Remote.Sftp;

internal sealed record SftpPermissionPathEvidence(string Path, string StartDirectory, RemoteSecurityAttributes StartAttributes,
    ImmutableArray<RemoteSecurityAttributes> Ancestors, RemoteSecurityAttributes Leaf);

internal sealed class SftpPermissionPathConflictException(string message, Exception? inner) : IOException(message, inner)
{
    public SftpPermissionPathConflictException(string message) : this(message, null) { }
}

/// <summary>Owns one authenticated lease and the observed path through review and pre-dispatch revalidation.</summary>
internal sealed class SftpPermissionPathReview : IDisposable
{
    private readonly SftpLease _lease;
    private readonly SshNetChannel _channel;
    private readonly RemoteProfile _profile;
    private readonly Func<RemoteProfile?> _currentProfile;
    private readonly Func<CancellationToken, SftpLease> _reconnect;
    private readonly PermissionObjectKind _kind;
    private SftpLease? _recoveryLease;
    private bool _recoveryAttempted;
    private bool _lostReply;
    private bool _disposed;

    internal SftpPermissionPathReview(SftpLease lease, RemoteProfile profile, Func<RemoteProfile?> currentProfile,
        Func<CancellationToken, SftpLease> reconnect,
        PermissionSubject subject, string path, CancellationToken cancellation)
    {
        _lease = lease;
        _channel = lease.Channel as SshNetChannel
            ?? throw Fault.New<RefusedOperationException>(SftpMsg.NoPermissionsAdapterText);
        _profile = profile;
        _currentProfile = currentProfile;
        _reconnect = reconnect;
        _kind = subject.Kind;
        if (SftpServerQualification.Refusal(_channel.ServerVersion, _channel.SecurityExtensions()) is { } refusal)
            throw Fault.New<RefusedOperationException>(refusal);
        Authority = _channel.CaptureAuthority(profile, lease.Generation);
        if (subject.Authority.Generation != Authority.Generation)
            throw Fault.New<SftpPermissionPathConflictException>(SftpMsg.SessionChangedInspectAgainText);
        VerifyAuthority();
        Evidence = Observe(_channel, path, cancellation);
        VerifyAuthority();
        if (subject.ListedSize is long size && (ulong)size != Evidence.Leaf.Size ||
            subject.ListedModifiedUtcTicks is long modified && modified != Evidence.Leaf.ModifiedUtc!.Value.Ticks)
            throw Fault.New<SftpPermissionPathConflictException>(SftpMsg.AttributesDifferFromListingText);
    }

    internal SftpServerAuthority Authority { get; }
    internal SftpPermissionPathEvidence Evidence { get; }
    internal bool ModeWritesRefused => _lease.ModeWritesRefused;
    internal bool LostReply => _lostReply;
    internal bool EditorQualified => SftpServerQualification.SupportsUnchangedUid(_channel.ServerVersion);

    internal void Revalidate(CancellationToken cancellation)
    {
        if (ReadReviewedLeaf(cancellation) != Evidence.Leaf)
            throw Fault.New<SftpPermissionPathConflictException>(SftpMsg.ObjectChangedAfterReviewText);
    }

    internal RemoteSecurityAttributes ReadReviewedLeaf(CancellationToken cancellation)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        VerifyAuthority();
        SftpPermissionPathEvidence current;
        try { current = Observe(_channel, Evidence.Path, cancellation); }
        catch (RemoteDisconnectedException) { _lease.Broken = true; throw; }
        catch (Exception error) when (error is FileNotFoundException or RefusedOperationException or UnauthorizedAccessException)
        { throw Fault.New<SftpPermissionPathConflictException>(SftpMsg.PathNotCorroboratedText, error); }
        VerifyAuthority();
        return CorroboratePath(current);
    }

    private RemoteSecurityAttributes CorroboratePath(SftpPermissionPathEvidence current)
    {
        if (Evidence.StartDirectory != current.StartDirectory ||
            Evidence.StartDirectory != Evidence.Path && Evidence.StartAttributes != current.StartAttributes ||
            !Evidence.Ancestors.SequenceEqual(current.Ancestors))
            throw Fault.New<SftpPermissionPathConflictException>(SftpMsg.ObjectOrAncestorChangedText);
        return current.Leaf;
    }

    internal uint UnchangedUser(uint user) => SftpServerQualification.SupportsUnchangedUid(_channel.ServerVersion) ? uint.MaxValue : user;

    internal StatusCode? Write(SftpSecurityChange change, bool mode)
    {
        if (_lostReply) throw Fault.New<SftpPermissionPathConflictException>(SftpMsg.ReviewObservedStateText);
        try { VerifyAuthority(); }
        catch (RemoteDisconnectedException error)
        { throw Fault.New<SftpPermissionPathConflictException>(SftpMsg.ConnectionLostBeforeDispatchText, error); }
        if (mode && ModeWritesRefused) throw Fault.New<SftpPermissionPathConflictException>(SftpMsg.ModeChangesRefusedText);
        try { return _channel.WriteReviewedSecurity(Evidence.Path, change); }
        catch (RemoteDisconnectedException) { RetireWriteLease(); throw; }
    }

    internal RemoteSecurityAttributes ReadAfterDispatch()
    {
        if (!_lostReply)
        {
            try { return ReadReviewedLeaf(CancellationToken.None); }
            catch (RemoteDisconnectedException) { RetireWriteLease(); }
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        if (!_recoveryAttempted)
        {
            _recoveryAttempted = true;
            if (!ProfileIsCurrent())
                throw Fault.New<SftpPermissionPathConflictException>(SftpMsg.ProfileChangedAfterDispatchText);
            _recoveryLease = _reconnect(timeout.Token);
        }
        var recovery = _recoveryLease;
        if (recovery is null || recovery.Channel is not SshNetChannel channel)
            throw Fault.New<SftpPermissionPathConflictException>(SftpMsg.AuthorityNotObservedAgainText);
        try
        {
            VerifyAuthority(recovery, channel);
            if (SftpServerQualification.Refusal(channel.ServerVersion, channel.SecurityExtensions()) is not null)
                throw Fault.New<SftpPermissionPathConflictException>(SftpMsg.SubsystemChangedAfterDispatchText);
            var observed = Observe(channel, Evidence.Path, timeout.Token);
            VerifyAuthority(recovery, channel);
            return CorroboratePath(observed);
        }
        catch (RemoteDisconnectedException) { recovery.Broken = true; throw; }
    }

    internal void RefuseModeWrites() => _lease.RefuseModeWrites();

    private void RetireWriteLease()
    {
        _lostReply = true;
        _lease.Broken = true;
        _lease.Dispose();
    }

    private SftpPermissionPathEvidence Observe(SshNetChannel channel, string path, CancellationToken cancellation) => CaptureEvidence(path,
        channel.HomeDirectory, Authority.User, _kind, channel.ReadExactSecurity, channel.LookupSecurityNames, cancellation);

    private void VerifyAuthority() => VerifyAuthority(_lease, _channel);

    private bool ProfileIsCurrent() => _currentProfile() == _profile && Authority.MatchesProfile(_profile);

    private void VerifyAuthority(SftpLease lease, SshNetChannel channel)
    {
        if (!lease.IsCurrent || !ProfileIsCurrent())
            throw Fault.New<SftpPermissionPathConflictException>(SftpMsg.ConnectionChangedAfterReviewText);
        if (!SshNetChannel.Wrap(() => channel.IsConnected))
            throw Fault.New<RemoteDisconnectedException>(SftpMsg.AuthenticatedConnectionLostText);
        SftpServerAuthority current;
        try { current = channel.CaptureAuthority(_profile, lease.Generation); }
        catch (IOException error)
        { throw Fault.New<SftpPermissionPathConflictException>(SftpMsg.ProfileChangedAfterReviewText, error); }
        if (current != Authority)
            throw Fault.New<SftpPermissionPathConflictException>(SftpMsg.ProfileChangedAfterReviewText);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _lease.Dispose(); }
        finally { _recoveryLease?.Dispose(); }
    }

    internal static SftpPermissionPathEvidence CaptureEvidence(string path, string startDirectory, string user, PermissionObjectKind kind,
        Func<string, CancellationToken, RemoteSecurityAttributes> lstat, Func<uint, uint, CancellationToken, SftpAccountNames?> lookup,
        CancellationToken cancellation)
    {
        if (user == "root")
            throw Fault.New<RefusedOperationException>(SftpMsg.RootLoginInspectionOnlyText);
        try
        {
            SftpClient.ValidateSecurityPath(path);
            SftpClient.ValidateSecurityPath(startDirectory);
        }
        catch (ArgumentException)
        {
            throw Fault.New<RefusedOperationException>(SftpMsg.PathNotAddressedExactlyText);
        }
        if (path == "/" || path.Count(ch => ch == '/') > PermissionSnapshots.MaxPathDepth ||
            kind is not (PermissionObjectKind.File or PermissionObjectKind.Directory))
            throw Fault.New<RefusedOperationException>(SftpMsg.ReviewNeedsOrdinaryLeafText);

        var ancestors = ImmutableArray.CreateBuilder<RemoteSecurityAttributes>();
        RemoteSecurityAttributes? start = null;
        ReadAncestor("/");
        for (int index = path.IndexOf('/', 1); index >= 0; index = path.IndexOf('/', index + 1))
            ReadAncestor(path[..index]);
        var leaf = Read(path);
        uint expectedType = kind == PermissionObjectKind.Directory ? 0x4000u : 0x8000u;
        if ((leaf.Flags & 0xfu) != 0xfu || (leaf.Permissions & ~0xfffu) != expectedType ||
            leaf.UserId is not uint owner || owner is 0 or uint.MaxValue ||
            leaf.GroupId is not uint group || group == uint.MaxValue || leaf.Size is null || leaf.ModifiedUtc is null)
            throw Fault.New<RefusedOperationException>(SftpMsg.LeafNeedsCompleteAttributesText);
        if (ancestors.Any(ancestor => ancestor.UserId != 0 && ancestor.UserId != owner))
            throw Fault.New<RefusedOperationException>(SftpMsg.AncestorOwnedByAnotherAccountText);
        var startAttributes = start ?? (startDirectory == path ? leaf : Read(startDirectory));
        if ((startAttributes.Flags & 0x6u) != 0x6u || (startAttributes.Permissions & ~0xfffu) != 0x4000 || startAttributes.UserId != owner)
            throw Fault.New<RefusedOperationException>(SftpMsg.LeafOwnerDiffersFromStartText);
        SftpAccountNames? names;
        // A server that offers the account lookup but refuses the request (sftp-server -P) corroborates nothing either.
        try { names = lookup(owner, group, cancellation); }
        catch (Exception error) when (error is UnauthorizedAccessException or Renci.SshNet.Common.SftpException) { names = null; }
        if (names?.User != user)
            throw Fault.New<RefusedOperationException>(SftpMsg.LeafOwnerNotCorroboratedText);
        return new(path, startDirectory, startAttributes, ancestors.ToImmutable(), leaf);

        RemoteSecurityAttributes Read(string exactPath)
        {
            cancellation.ThrowIfCancellationRequested();
            var observed = lstat(exactPath, cancellation);
            if (observed.Observation != RemoteSecurityObservation.ExactLStat)
                throw Fault.New<RefusedOperationException>(SftpMsg.PathWithoutExactObservationText);
            return observed;
        }

        void ReadAncestor(string ancestor)
        {
            var observed = Read(ancestor);
            if ((observed.Flags & 0x6u) != 0x6u || (observed.Permissions & ~0xfffu) != 0x4000 ||
                observed.UserId is null or uint.MaxValue)
                throw Fault.New<RefusedOperationException>(SftpMsg.AncestorNotOrdinaryDirectoryText);
            if ((observed.Permissions & 0x12u) != 0)
                throw Fault.New<RefusedOperationException>(SftpMsg.AncestorWritableByOthersText);
            ancestors.Add(observed);
            if (ancestor == startDirectory) start = observed;
        }
    }
}
