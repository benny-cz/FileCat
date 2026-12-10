using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Principal;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Permissions;
using FileCat.Core.Records;
using FileCat.Core.Resources;

namespace FileCat.Platform.Windows.Permissions;

public enum WindowsGrantPreset { Read, ReadAndExecute, Modify, FullControl }

/// <summary>
/// One explicit, non-inheriting ALLOW entry of a captured DACL, as a removal is bound to it (H-16): the entry's number in
/// the list it was chosen from, its account, mask and flags, which of the entries identical to it it is, and the digest of
/// that DACL. A removal resolves it only against the DACL with that digest, so a rule added, removed or moved after the
/// list was read can never make it take another entry.
/// </summary>
/// <param name="Number">The entry's position in that DACL, from 1, as the list showed it.</param>
/// <param name="Sid">The entry's account.</param>
/// <param name="Mask">The entry's access mask.</param>
/// <param name="Flags">The entry's ACE flags.</param>
/// <param name="Ordinal">Which of the identical entries (the same type, flags, mask and SID) it is, from 1, in DACL order.</param>
/// <param name="Identical">How many entries of that DACL are identical to it, itself included.</param>
/// <param name="DaclDigest">The SHA-256 of that DACL (<see cref="WindowsAccessGrantReview.DigestOf"/>).</param>
public sealed record WindowsRuleChoice(int Number, string Sid, uint Mask, byte Flags, int Ordinal, int Identical, string DaclDigest);

/// <summary>
/// One explicit non-inheriting allow-rule change on a bound NTFS file or folder. Preparation retains the native object until a journaled job takes it;
/// cancellation releases that authority without writing a descriptor.
/// </summary>
public sealed class WindowsAccessGrantReview : IDisposable
{
    private readonly ItemRef _source;
    private PermissionInspection? _inspection;
    private ReviewedPermissionOperation? _prepared;

    private WindowsAccessGrantReview(ItemRef source, PermissionInspection inspection)
    {
        _source = source;
        _inspection = inspection;
        Snapshot = inspection.Snapshot;
        Refusal = GrantRefusal(Snapshot);
        DaclDigest = DigestOf(Snapshot);
    }

    public static string? GrantRefusal(PermissionSnapshot snapshot)
    {
        string? refusal = snapshot.Binding?.Identity.Kind == PermissionObjectKind.Directory
            ? new WindowsPermissionService(qualifyFolderOnly: true).CanReviewFolderOnly(snapshot) ? null :
                "A folder-only grant requires a simple, unprotected DACL on a writable local NTFS directory."
            : WindowsPermissionService.EditRefusal(snapshot);
        if (refusal is not null) return refusal;
        return snapshot.Access.Value?.Acl is WindowsDacl { Form: WindowsDaclForm.Entries, Revision: 2 or 4 }
            ? null : "This object has no reviewable NTFS access-rule list.";
    }

    public PermissionSnapshot Snapshot { get; }
    public PermissionSnapshot? Expected { get; private set; }
    public string? Refusal { get; }
    public string? GrantedSid { get; private set; }
    public WindowsGrantPreset? GrantedRights { get; private set; }
    public uint? GrantedMask { get; private set; }
    public bool IsRemoval { get; private set; }
    public bool IsPrepared => _prepared is not null;
    public bool IsCaptured => _inspection is not null;
    public int BeforeRuleCount => BeforeDacl?.Entries.Length ?? 0;
    public int? ExpectedRuleCount => ExpectedDacl?.Entries.Length;
    public static string? CurrentAccountSid => OperatingSystem.IsWindows() ? WindowsIdentity.GetCurrent().User?.Value : null;

    /// <summary>The captured DACL, as the removal form lists it.</summary>
    public WindowsDacl? BeforeDacl => Snapshot.Access.Value?.Acl as WindowsDacl;

    /// <summary>The DACL the prepared change leaves.</summary>
    public WindowsDacl? ExpectedDacl => Expected?.Access.Value?.Acl as WindowsDacl;

    /// <summary>The SHA-256 of the captured DACL (<see cref="DigestOf"/>); null when it holds no entry list.</summary>
    public string? DaclDigest { get; }

    /// <summary>The choice a prepared removal is bound to.</summary>
    public WindowsRuleChoice? Removal { get; private set; }

    /// <summary>The captured entry a prepared removal takes out.</summary>
    public WindowsAce? RemovedEntry { get; private set; }

    /// <summary>
    /// The SHA-256, in hex, of a snapshot's DACL: the ACL exactly as its self-relative descriptor stores it, header and
    /// every entry in order. Null when the snapshot holds no entry list (an absent or NULL DACL, or one not read).
    /// </summary>
    public static string? DigestOf(PermissionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Access.Value?.Acl is not WindowsDacl { Form: WindowsDaclForm.Entries } dacl) return null;
        var descriptor = dacl.SecurityDescriptor.AsSpan();
        if (descriptor.Length < 20) return null;
        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(descriptor[16..]);
        if (offset < 20 || offset > (uint)descriptor.Length - 8) return null;
        int length = BinaryPrimitives.ReadUInt16LittleEndian(descriptor[((int)offset + 2)..]);
        if (length < 8 || length > descriptor.Length - (int)offset) return null;
        return Convert.ToHexString(SHA256.HashData(descriptor.Slice((int)offset, length)));
    }

    /// <summary>Whether a removal here may take this entry: an explicit ALLOW rule for this object alone (no ACE flags).</summary>
    public static bool IsRemovable(WindowsAce entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry is { Kind: WindowsAceKind.Allow, Type: 0, Flags: 0, Mask: not null, Principal: not null };
    }

    /// <summary>
    /// Bind the entry at <paramref name="number"/> (from 1) of the captured DACL, as the removal form lists it, to a choice
    /// that names the entry itself: its account, mask and flags, which of the identical entries it is, and this DACL's digest.
    /// </summary>
    public WindowsRuleChoice Choose(int number) =>
        BeforeDacl is { Form: WindowsDaclForm.Entries } acl && DaclDigest is { } digest ? Choose(acl, digest, number)
            : throw new NotSupportedException("The original DACL could not be read.");

    /// <summary>
    /// The choice of the entry at <paramref name="number"/> of <paramref name="acl"/>, whose digest is
    /// <paramref name="digest"/>. Windows drops an exact duplicate entry when it stores a DACL (SetNamedSecurityInfo,
    /// SetFileSecurity and NtSetSecurityObject on NTFS, Windows 11 build 26320), but a DACL stored another way may hold
    /// identical entries, so the choice still says which of them it is.
    /// </summary>
    internal static WindowsRuleChoice Choose(WindowsDacl acl, string digest, int number)
    {
        if (number < 1 || number > acl.Entries.Length)
            throw new NotSupportedException("Enter a rule number shown in the bound NTFS permissions list.");
        var entry = acl.Entries[number - 1];
        if (!IsRemovable(entry))
            throw new NotSupportedException("Only one explicit non-inheriting ALLOW rule can be removed here.");
        int ordinal = 0, identical = 0;
        for (int i = 0; i < acl.Entries.Length; i++)
        {
            if (!Identical(acl.Entries[i], entry)) continue;
            identical++;
            if (i < number) ordinal = identical;
        }
        return new(number, entry.Principal!.Value.Id, entry.Mask!.Value, entry.Flags, ordinal, identical, digest);
    }

    private static bool Identical(WindowsAce entry, WindowsAce other) => entry.Kind == other.Kind && entry.Type == other.Type &&
        entry.Flags == other.Flags && entry.Mask == other.Mask && entry.Principal == other.Principal &&
        entry.Bytes.AsSpan().SequenceEqual(other.Bytes.AsSpan());

    /// <summary>
    /// The index of the entry <paramref name="choice"/> names in <paramref name="acl"/>: the ALLOW entry with its SID, mask
    /// and flags that is the <see cref="WindowsRuleChoice.Ordinal"/>th of exactly <see cref="WindowsRuleChoice.Identical"/>
    /// such entries; -1 when there is none.
    /// </summary>
    internal static int Resolve(WindowsDacl acl, WindowsRuleChoice choice)
    {
        int found = -1, identical = 0;
        for (int i = 0; i < acl.Entries.Length; i++)
        {
            var entry = acl.Entries[i];
            if (entry is not { Kind: WindowsAceKind.Allow, Type: 0 } || entry.Flags != choice.Flags || entry.Mask != choice.Mask ||
                !string.Equals(entry.Principal?.Id, choice.Sid, StringComparison.Ordinal)) continue;
            if (++identical == choice.Ordinal) found = i;
        }
        return identical == choice.Identical ? found : -1;
    }

    public static WindowsAccessGrantReview Capture(ItemRef source, FileDetailsSnapshot properties, CancellationToken cancellation)
    {
        var inspection = WindowsTerminalPermissionReader.Inspect(source, properties, cancellation,
            qualifyFolderOnly: source.Kind == EntryKind.Directory);
        try { return new(source, inspection); }
        catch { inspection.Dispose(); throw; }
    }

    public void Prepare(string sid, WindowsGrantPreset preset, CancellationToken cancellation)
    {
        if (_prepared is not null) throw new InvalidOperationException("This access rule was already prepared.");
        if (Refusal is { } refusal) throw new NotSupportedException(refusal);
        var inspection = _inspection ?? throw new InvalidOperationException("The original binding was released. Reopen its permissions.");
        Principal principal;
        try { principal = new Principal(PrincipalKind.WindowsSid, sid.Trim(), Snapshot.Subject.Authority.Id); }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        { throw new NotSupportedException("Enter a complete Windows SID, such as S-1-5-4.", ex); }
        if (Snapshot.Access.Value?.Acl is not WindowsDacl acl)
            throw new NotSupportedException("The original DACL could not be read.");
        if (acl.Entries.Any(entry => entry.Kind == WindowsAceKind.Allow && entry.Principal == principal &&
            (entry.Flags & 0x10) == 0))
            throw new NotSupportedException("This SID already has an explicit allow rule. Review that rule in the desktop editor.");
        IsRemoval = false;
        var access = preset switch
        {
            WindowsGrantPreset.Read => WindowsFileAccessPreset.Read,
            WindowsGrantPreset.ReadAndExecute => WindowsFileAccessPreset.ReadAndExecute,
            WindowsGrantPreset.Modify => WindowsFileAccessPreset.Modify,
            WindowsGrantPreset.FullControl => WindowsFileAccessPreset.FullControl,
            _ => throw new ArgumentOutOfRangeException(nameof(preset)),
        };
        var entry = WindowsPermissionAclPatch.SimpleEntry(WindowsAceKind.Allow, principal,
            WindowsFileAccessRights.PresetMask(access));
        try
        {
            var draft = new PermissionDraft(PermissionScope.Objects, [new AddWindowsAce(entry)]);
            var prepared = _source.Kind == EntryKind.Directory
                ? new WindowsPermissionService(qualifyFolderOnly: true).PrepareFolderOnly(inspection, _source, draft, cancellation)
                : WindowsPermissionService.Prepare(inspection, _source, draft, cancellation);
            _prepared = prepared.Review;
            Expected = prepared.Expected;
            GrantedSid = principal.Id;
            GrantedRights = preset;
            GrantedMask = entry.Mask;
        }
        catch
        {
            // A failed native preparation may have transferred or released its pin. Never retry under uncertain custody.
            inspection.Dispose();
            _inspection = null;
            throw;
        }
        inspection.Dispose();
        _inspection = null;
    }

    /// <summary>
    /// Prepare the removal of the entry <paramref name="choice"/> names (H-16). A choice made from another DACL than this
    /// capture's is refused before anything is bound; preparation then refuses when the object's DACL no longer matches this
    /// capture, and the job refuses when it changed before the write.
    /// </summary>
    public void PrepareRemove(WindowsRuleChoice choice, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(choice);
        if (_prepared is not null) throw new InvalidOperationException("This access rule was already prepared.");
        if (Refusal is { } refusal) throw new NotSupportedException(refusal);
        var inspection = _inspection ?? throw new InvalidOperationException("The original binding was released. Reopen its permissions.");
        if (BeforeDacl is not { Form: WindowsDaclForm.Entries } acl || DaclDigest is not { } digest)
            throw new NotSupportedException("The original DACL could not be read.");
        if (!string.Equals(choice.DaclDigest, digest, StringComparison.Ordinal))
            throw new NotSupportedException("The access rules changed after the list was read, so nothing was removed. " +
                "Read them again and choose again.");
        int index = Resolve(acl, choice);
        if (index < 0 || index + 1 != choice.Number || !IsRemovable(acl.Entries[index]))
            throw new NotSupportedException("The chosen rule is not where the list showed it, so nothing was removed.");
        var entry = acl.Entries[index];
        IsRemoval = true;
        try
        {
            var draft = new PermissionDraft(PermissionScope.Objects, [new ChangeWindowsAce(index, entry, null)]);
            var prepared = _source.Kind == EntryKind.Directory
                ? new WindowsPermissionService(qualifyFolderOnly: true).PrepareFolderOnly(inspection, _source, draft, cancellation)
                : WindowsPermissionService.Prepare(inspection, _source, draft, cancellation);
            _prepared = prepared.Review;
            Expected = prepared.Expected;
            GrantedSid = entry.Principal!.Value.Id;
            GrantedMask = entry.Mask;
            RemovedEntry = entry;
            Removal = choice;
        }
        catch
        {
            inspection.Dispose();
            _inspection = null;
            throw;
        }
        inspection.Dispose();
        _inspection = null;
    }

    public Job Submit(JobManager jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        var prepared = Interlocked.Exchange(ref _prepared, null) ??
            throw new InvalidOperationException("Review the proposed access rule before applying it.");
        try { return jobs.SubmitPermissions(prepared); }
        finally { prepared.Dispose(); }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _prepared, null)?.Dispose();
        Interlocked.Exchange(ref _inspection, null)?.Dispose();
    }
}
