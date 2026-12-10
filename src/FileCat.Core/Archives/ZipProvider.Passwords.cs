using FileCat.Core.Content;
using FileCat.Core.Resources;

namespace FileCat.Core.Archives;

/// <summary>
/// Password-protected ZIP members (ZipCrypto and WinZip AES). A ZIP's names are never encrypted, so a protected archive is
/// listed as before, with a note; Reread (Ctrl+R) asks for the password, as RAR and 7z navigation does
/// (ArchiveProvider.Passwords.cs). The password is held only by the archive's listing while a tab, job or viewer holds it:
/// never saved, never cached by name; the last holder clears it.
/// </summary>
public sealed partial class ZipProvider
{
    /// <summary>The question Reread asks (set by the app); without it, protected members stay locked.</summary>
    internal Func<Location, CancellationToken, Task<PreparedLocation>>? PreparePasswordNavigation { get; set; }

    internal const string PasswordNote = "Protected members open with the archive's password: Reread (Ctrl+R) to enter it.";

    // The archive whose next navigation asks for its password: Reread sets it around the navigation it starts, on the UI
    // thread, where that navigation's preparation is asked for before Reread returns.
    private Location? _unlockRequest;

    /// <summary>Whether this ZIP, as listed, has protected members and no password held. No I/O: the listing's index.</summary>
    public bool NeedsPassword(Location location) =>
        location.Scheme == Schemes.Zip && CachedIndex(location.WithPath(string.Empty)) is { NeedsPassword: true };

    /// <summary>Makes the navigation started while the result is held ask for the password of the location's archive.</summary>
    internal IDisposable RequestUnlock(Location location)
    {
        var root = location.WithPath(string.Empty);
        _unlockRequest = root;
        return new UnlockRequest(this, root);
    }

    public override Task<PreparedLocation>? PrepareNavigationAsync(Location location, CancellationToken ct)
    {
        if (location.Scheme == Schemes.Zip)
        {
            var root = location.WithPath(string.Empty);
            if (_unlockRequest == root && PreparePasswordNavigation is { } prepare)
            {
                _unlockRequest = null;
                return prepare(location, ct);
            }
            // Inside an unlocked archive every navigation holds the password for its tab; this reads nothing.
            if (CachedIndex(root) is { } index && index.AcquireView())
                return Task.FromResult(new PreparedLocation(location, new ReadViewLease(index)));
        }
        return base.PrepareNavigationAsync(location, ct);
    }

    public override IDisposable? RetainRead(Location location) =>
        location.Scheme == Schemes.Zip && CachedIndex(location.WithPath(string.Empty)) is { } index && index.AcquireView()
            ? new ReadViewLease(index) : null;

    /// <summary>
    /// Opens the archive's listing for reading, off the UI thread, as ArchiveProvider.OpenReadView does for RAR and 7z.
    /// Without a password, an archive without protected members, or one whose password is held, is ready, and one with
    /// protected members asks (<see cref="ArchiveReadPasswordRequiredException"/>). With a password, a protected member is
    /// read completely and checked before the listing keeps it; a wrong password throws <see cref="InvalidDataException"/>.
    /// </summary>
    internal PreparedLocation OpenReadView(Location location, ArchiveJobPassword? password, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var root = location.WithPath(string.Empty);
        using var source = ZipPath(root);
        ZipIndex index;
        IDisposable lease;
        lock (_cacheLock)
        {
            index = GetIndex(root, source);
            lease = index.TryLease() ?? throw new IOException("The archive was closed; open it again.");
        }
        using (lease)
        {
            if (!index.HasEncrypted) return new(location);
            if (password is null)
                return index.AcquireView() ? new(location, new ReadViewLease(index)) : throw new ArchiveReadPasswordRequiredException();
            // Without a file identity every read builds a new listing (GetIndex), which would not have the password.
            if (string.IsNullOrEmpty(index.SourceIdentity))
                throw new IOException("This location cannot retain a stable password session. Extract the archive to a local folder and open it there.");
            var session = ZipPasswordSession.Create(password);
            try { index.VerifyPassword(session, ct); }
            catch { session.Dispose(); throw; }
            index.UnlockForView(session);
            return new(location, new ReadViewLease(index));
        }
    }

    private ZipIndex? CachedIndex(Location root) => _cache.Values.FirstOrDefault(index => index.ListingRoot is { } listed && listed == root);

    private sealed class ReadViewLease(ZipIndex index) : IDisposable
    {
        private ZipIndex? _index = index;
        public void Dispose() => Interlocked.Exchange(ref _index, null)?.ReturnView();
    }

    private sealed class UnlockRequest(ZipProvider owner, Location root) : IDisposable
    {
        public void Dispose()
        {
            if (owner._unlockRequest == root) owner._unlockRequest = null;
        }
    }
}

internal sealed partial class ZipIndex
{
    private readonly object _passwordGate = new(), _protectedGate = new();
    private ZipPasswordSession? _password;
    private int _views;
    private Dictionary<int, ZipEncryptedMember>? _protected;

    /// <summary>A password for this listing is held by at least one tab, job or viewer.</summary>
    internal bool PasswordUnlocked { get { lock (_passwordGate) return _password is not null; } }
    internal bool NeedsPassword => HasEncrypted && !PasswordUnlocked;
    internal bool HasViews { get { lock (_passwordGate) return _views > 0; } }

    internal bool AcquireView()
    {
        lock (_passwordGate)
        {
            if (_password is null) return false;
            _views++;
            return true;
        }
    }

    /// <summary>Holds a verified session for one more view; a session another unlock left first is kept instead.</summary>
    internal void UnlockForView(ZipPasswordSession session)
    {
        ZipPasswordSession? unused = null;
        lock (_passwordGate)
        {
            if (_password is null) _password = session;
            else unused = session;
            _views++;
        }
        unused?.Dispose();
    }

    /// <summary>Ends a view; the last one clears the password. Member streams already open keep their own keys.</summary>
    internal void ReturnView()
    {
        ZipPasswordSession? closed = null;
        lock (_passwordGate)
        {
            if (_views <= 0) return; // the listing closed meanwhile
            if (--_views == 0) { closed = _password; _password = null; }
        }
        closed?.Dispose();
    }

    private void ClosePassword()
    {
        ZipPasswordSession? closed;
        lock (_passwordGate) { closed = _password; _password = null; _views = 0; }
        closed?.Dispose();
    }

    private Dictionary<int, ZipEncryptedMember> ProtectedMembers(CancellationToken ct)
    {
        lock (_protectedGate) return _protected ??= ZipCentralRecords.ReadEncrypted(_handle, _entries, ct);
    }

    private uint? ProtectedCrc(int entryIndex) =>
        ProtectedMembers(CancellationToken.None).TryGetValue(entryIndex, out var member) ? member.ExpectedCrc : null;

    /// <summary>
    /// The session for a protected member about to be read, held for that member until it is released: content already
    /// borrowed can finish after the last view lets go (as RAR and 7z content does), though no new view can open.
    /// </summary>
    private ZipPasswordSession HoldSession()
    {
        lock (_passwordGate)
            return _password is { } session && session.TryRetain() ? session : throw new IOException(ArchiveReadPasswords.LockedMember);
    }

    private Stream OpenProtected(int entryIndex, ZipPasswordSession session)
    {
        if (!ProtectedMembers(CancellationToken.None).TryGetValue(entryIndex, out var member))
            throw new InvalidDataException("A protected member is missing from the archive's directory.");
        if (member.Unsupported is not null) throw new NotSupportedException(member.UnsupportedText);
        return session.Open(member, _handle)
            ?? throw new InvalidDataException("The archive's password does not open this member; it may have a password of its own.");
    }

    /// <summary>
    /// Checks a password on the archive's smallest protected file with content, read completely with its checksum or
    /// authentication code, in each encoding the password may have been written in; the encoding that opens it is kept.
    /// A wrong password, like a damaged member, throws <see cref="InvalidDataException"/>.
    /// </summary>
    internal void VerifyPassword(ZipPasswordSession session, CancellationToken ct)
    {
        var files = ProtectedMembers(ct).Values.Where(m => !_entries[m.EntryIndex].FullName.EndsWith('/')).ToList();
        var openable = files.Where(m => m.Unsupported is null).ToList();
        if (openable.Count == 0)
            throw new NotSupportedException(files.FirstOrDefault(m => m.Unsupported is not null)?.UnsupportedText
                ?? "This archive has no protected file to check a password on.");
        var member = openable.Where(m => m.Uncompressed > 0).MinBy(m => m.Compressed) ?? openable.MinBy(m => m.Compressed)!;
        var limits = MemberLimits.Of(member.Uncompressed, member.Compressed, ZipProvider.MaxSpooledMember, ZipProvider.MaxExpansionRatio, member.ExpectedCrc);
        foreach (var password in session.Candidates)
        {
            ct.ThrowIfCancellationRequested();
            VerifySource();
            using var content = ZipDecryption.Open(password, member, _handle);
            if (content is null) continue;
            try { limits.CopyAll(content, Stream.Null, ct, VerifySource); }
            catch (InvalidDataException) { continue; }
            session.Accept(password);
            return;
        }
        throw new InvalidDataException("The password did not open a protected member.");
    }
}
