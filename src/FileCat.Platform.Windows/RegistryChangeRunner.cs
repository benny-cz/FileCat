using System.ComponentModel;
using System.Security.Principal;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32;

namespace FileCat.Platform.Windows;

/// <summary>Where a Registry change records its steps: the job journal in FileCat, the result log in the elevated broker.</summary>
public interface IRegistryStepLog
{
    int Intent(string op, string path, string? target = null);
    /// <param name="message">What was done, in English in every language: a record of the step.</param>
    void Done(int step, StepOutcome outcome, [Technical] string? message = null);
    void Issue(JobIssue issue);
}

/// <summary>
/// Applies one captured Registry change with its guards (expected prior state, link refusal, subtree fingerprints)
/// and returns the guarded inverse that undoes it, or null when the change cannot be reverted (deleted subtrees).
/// Shared by the job executor and the per-plan elevated broker, so both have identical semantics.
/// </summary>
public static class RegistryChangeRunner
{
    public static RegistryChange? Apply(RegistryChange change, IRegistryStepLog log, Action checkpoint, CancellationToken ct)
    {
        if (change.Key.Scheme != Schemes.Registry || change.TargetKey is { Scheme: not Schemes.Registry })
            throw Fault.New<ArgumentException>(WindowsMsg.RegistryPlansRequireRegistryLocationsText);
        ValidateName(change.Name, change.Action is RegistryAction.CreateKey or RegistryAction.RenameKey or RegistryAction.DeleteKey or RegistryAction.CopyKey);
        if (change.TargetName is { } targetName) ValidateName(targetName, change.Action is RegistryAction.RenameKey or RegistryAction.CopyKey);
        checkpoint();
        return change.Action switch
        {
            RegistryAction.SetValue => SetValue(change, log),
            RegistryAction.DeleteValue => DeleteValue(change, log),
            RegistryAction.CreateKey => CreateKey(change, log, ct),
            RegistryAction.RenameKey => RenameKey(change, log, ct),
            RegistryAction.CopyValue => CopyValue(change, log, removeSource: false),
            RegistryAction.RenameValue => CopyValue(change, log, removeSource: true),
            RegistryAction.CopyKey => CopyKey(change, log, checkpoint, ct),
            RegistryAction.DeleteKey => DeleteKey(change, log, checkpoint, ct),
            _ => throw Fault.New<NotSupportedException>(WindowsMsg.RegistryActionNotValidatedText(change.Action.ToString())),
        };
    }

    /// <summary>
    /// One line for journals, issues, and plan displays. The administrator helper shows it for approval, so that keys and names
    /// stand in it whole, however long they are.
    /// </summary>
    public static LocalizedText Describe(RegistryChange c)
    {
        static LocalizedText Key(string path) => Elevation.ElevationConsent.Whole(new PathValue(path, PathSyntax.Windows));
        static LocalizedText Child(string? key, string? name) => Key($"{key}\\{name}");
        static LocalizedText Value(Location key, string name) => name.Length == 0 ? WindowsMsg.RegistryDefaultValueOfText(Key(key.Path)) : Child(key.Path, name);
        var step = c.Action switch
        {
            RegistryAction.SetValue => c.Expected is null ? WindowsMsg.RegistryStepCreateValueText(Value(c.Key, c.Name))
                : WindowsMsg.RegistryStepSetValueText(Value(c.Key, c.Name)),
            RegistryAction.DeleteValue => WindowsMsg.RegistryStepDeleteValueText(Value(c.Key, c.Name)),
            RegistryAction.CreateKey => WindowsMsg.RegistryStepCreateKeyText(Child(c.Key.Path, c.Name)),
            RegistryAction.RenameKey => WindowsMsg.RegistryStepRenameKeyText(Child(c.Key.Path, c.Name), Elevation.ElevationConsent.Whole(c.TargetName ?? "")),
            RegistryAction.CopyValue => WindowsMsg.RegistryStepCopyValueText(Value(c.Key, c.Name), Value(c.TargetKey!, c.TargetName ?? c.Name)),
            RegistryAction.RenameValue => WindowsMsg.RegistryStepRenameValueText(Value(c.Key, c.Name),
                c.TargetName is { Length: > 0 } name ? Elevation.ElevationConsent.Whole(name) : WindowsMsg.RegistryDefaultValueNameText),
            RegistryAction.CopyKey => WindowsMsg.RegistryStepCopyKeyText(Child(c.Key.Path, c.Name), Child(c.TargetKey?.Path, c.TargetName)),
            RegistryAction.DeleteKey => WindowsMsg.RegistryStepDeleteKeyText(Child(c.Key.Path, c.Name)),
            _ => LocalizedText.Of(MessageArg.Code(c.Action.ToString())),
        };
        var view = WindowsRegistryProvider.ViewOf(c.Key.Session);
        return view == RegistryViewKind.Default ? step : WindowsMsg.RegistryStepInViewText(view, step);
    }

    private static Location Child(Location key, string name) => key.WithPath(key.Path.Length == 0 ? name : key.Path + "\\" + name);

    /// <summary>Conservatively refuses copying a subtree into itself, including HKCU/HKU current-user aliases.</summary>
    public static bool CopyTargetWithinSource(Location sourceParent, string name, Location targetParent)
    {
        [return: Technical]
        string Canonical(string path)
        {
            if (!path.Equals("HKCU", StringComparison.OrdinalIgnoreCase) &&
                !path.StartsWith("HKCU\\", StringComparison.OrdinalIgnoreCase)) return path;
            string sid = WindowsIdentity.GetCurrent().User?.Value ??
                throw Fault.New<InvalidOperationException>(WindowsMsg.CurrentRegistryUserIdentityUnavailableText);
            return "HKU\\" + sid + path[4..];
        }
        string source = Canonical(Child(sourceParent, name).Path);
        string target = Canonical(targetParent.Path);
        return target.Equals(source, StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith(source + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static RegistryChange? SetValue(RegistryChange c, IRegistryStepLog log)
    {
        var desired = c.Desired ?? throw Fault.New<ArgumentException>(WindowsMsg.NewValueMissingText);
        using var key = WindowsRegistryProvider.Open(c.Key, writable: true);
        RequireExpected(key, c.Name, c.Expected);
        int step = log.Intent("reg-set", c.Key.ToString(), c.Name);
        RegistryRaw.Set(key, c.Name, desired.Type, desired.Data);
        Verify(key, c.Name, desired);
        log.Done(step, StepOutcome.Committed);
        return c.Expected is null
            ? new RegistryChange(RegistryAction.DeleteValue, c.Key, c.Name, Expected: desired)
            : new RegistryChange(RegistryAction.SetValue, c.Key, c.Name, Expected: desired, Desired: c.Expected);
    }

    private static RegistryChange? DeleteValue(RegistryChange c, IRegistryStepLog log)
    {
        if (c.Expected is null) throw Fault.New<ArgumentException>(WindowsMsg.DeletionRequiresCapturedOriginalValueText);
        using var key = WindowsRegistryProvider.Open(c.Key, writable: true);
        RequireExpected(key, c.Name, c.Expected);
        int step = log.Intent("reg-delete-value", c.Key.ToString(), c.Name);
        RegistryRaw.Delete(key, c.Name);
        if (RegistryRaw.ReadIfPresent(key, c.Name) is not null) throw Fault.New<IOException>(WindowsMsg.DeletionCouldNotVerifiedText);
        log.Done(step, StepOutcome.Committed);
        return new RegistryChange(RegistryAction.SetValue, c.Key, c.Name, Expected: null, Desired: c.Expected);
    }

    private static RegistryChange? CreateKey(RegistryChange c, IRegistryStepLog log, CancellationToken ct)
    {
        using var parent = WindowsRegistryProvider.Open(c.Key, writable: true);
        if (RegistryRaw.SubKeyExists(parent, c.Name)) throw Fault.New<RegistryConflictException>(WindowsMsg.KeyAlreadyExistsText);
        int step = log.Intent("reg-create-key", c.Key.ToString(), c.Name);
        using (RegistryRaw.CreateNewKey(parent, c.Name, c.Key.Session)) { }
        log.Done(step, StepOutcome.Committed);
        // Undo removes the key only while it is still exactly as created (empty).
        return new RegistryChange(RegistryAction.DeleteKey, c.Key, c.Name,
            TreeDigest: RegistryTree.Digest(RegistryTree.Scan(Child(c.Key, c.Name), ct)));
    }

    private static RegistryChange? RenameKey(RegistryChange c, IRegistryStepLog log, CancellationToken ct)
    {
        if (c.TargetName is null) throw Fault.New<ArgumentException>(WindowsMsg.NewKeyNameMissingText);
        if (c.TreeDigest is { } digest &&
            !string.Equals(digest, RegistryTree.Digest(RegistryTree.Scan(Child(c.Key, c.Name), ct)),
                StringComparison.Ordinal))
            throw Fault.New<RegistryConflictException>(WindowsMsg.KeySubtreeChangedSinceConfirmationReviewText);
        using var parent = WindowsRegistryProvider.Open(c.Key, writable: true);
        if (RegistryRaw.SubKeyExists(parent, c.TargetName)) throw Fault.New<RegistryConflictException>(WindowsMsg.DestinationKeyAlreadyExistsText);
        // The key is opened as itself, checked and renamed through that one handle: renamed by name, a link put in its
        // place meanwhile would have had its target renamed instead, wherever that is (release issue I59).
        using var key = RegistryRaw.OpenForRename(parent, c.Name);
        if (RegistryRaw.IsLink(key)) throw Fault.New<NotSupportedException>(WindowsMsg.RegistryLinksNotRenamedHereText);
        int step = log.Intent("reg-rename-key", Child(c.Key, c.Name).ToString(), c.TargetName);
        RegistryRaw.RenameOpenKey(key, c.TargetName);
        if (!RegistryRaw.SubKeyExists(parent, c.TargetName)) throw Fault.New<IOException>(WindowsMsg.RenameResultCouldNotVerifiedText);
        log.Done(step, StepOutcome.Committed);
        return new RegistryChange(RegistryAction.RenameKey, c.Key, c.TargetName, TargetName: c.Name,
            TreeDigest: c.TreeDigest);
    }

    private static RegistryChange? CopyValue(RegistryChange c, IRegistryStepLog log, bool removeSource)
    {
        if (c.TargetKey is null || c.TargetName is null || c.Expected is null)
            throw Fault.New<ArgumentException>(WindowsMsg.CopyRequiresSourceSnapshotDestinationText);
        using var source = WindowsRegistryProvider.Open(c.Key, writable: removeSource);
        using var target = WindowsRegistryProvider.Open(c.TargetKey, writable: true);
        RequireExpected(source, c.Name, c.Expected);
        RequireExpected(target, c.TargetName, null);
        int copy = log.Intent("reg-copy-value", c.Key.ToString() + "/" + c.Name, c.TargetKey.ToString() + "/" + c.TargetName);
        RegistryRaw.Set(target, c.TargetName, c.Expected.Type, c.Expected.Data);
        Verify(target, c.TargetName, c.Expected);
        log.Done(copy, StepOutcome.Committed);
        var removeCopy = new RegistryChange(RegistryAction.DeleteValue, c.TargetKey, c.TargetName, Expected: c.Expected);
        if (!removeSource) return removeCopy;
        try
        {
            RequireExpected(source, c.Name, c.Expected);
            int delete = log.Intent("reg-rename-delete-source", c.Key.ToString(), c.Name);
            RegistryRaw.Delete(source, c.Name);
            log.Done(delete, StepOutcome.Committed);
            return new RegistryChange(RegistryAction.RenameValue, c.TargetKey, c.TargetName, c.Expected, TargetKey: c.Key, TargetName: c.Name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            log.Issue(new JobIssue(IssueSeverity.Error, c.Key.ToString(),
                WindowsMsg.RegistrySourceValueRemainsText(ErrorText.ForPeople(ex)), StepOutcome.PartiallyApplied));
            return removeCopy;
        }
    }

    private static RegistryChange? CopyKey(RegistryChange c, IRegistryStepLog log, Action checkpoint, CancellationToken ct)
    {
        if (c.TargetKey is null || c.TargetName is null) throw Fault.New<ArgumentException>(WindowsMsg.DestinationKeyNameRequiredText);
        if (CopyTargetWithinSource(c.Key, c.Name, c.TargetKey))
            throw Fault.New<RegistryConflictException>(WindowsMsg.DestinationInsideSourceSubtreeChooseSeparateText);
        var sourceRoot = Child(c.Key, c.Name);
        var snapshot = RegistryTree.Scan(sourceRoot, ct);
        if (snapshot.LinkCount > 0) throw Fault.New<NotSupportedException>(WindowsMsg.ThisSubtreeContainsRegistryLinksItText);
        if (c.TreeDigest is null || !string.Equals(c.TreeDigest, RegistryTree.Digest(snapshot), StringComparison.Ordinal))
            throw Fault.New<RegistryConflictException>(WindowsMsg.SourceSubtreeChangedSinceConfirmationReviewText);
        using (var targetParent = WindowsRegistryProvider.Open(c.TargetKey, writable: true))
            if (RegistryRaw.SubKeyExists(targetParent, c.TargetName)) throw Fault.New<RegistryConflictException>(WindowsMsg.DestinationKeyAlreadyExistsText);
        var targetRoot = Child(c.TargetKey, c.TargetName);
        int step = log.Intent("reg-copy-key", sourceRoot.ToString(), targetRoot.ToString());
        int created = 0;
        try
        {
            foreach (var entry in snapshot.Keys)
            {
                checkpoint();
                var relative = entry.RelativePath;
                var sourceLocation = relative.Length == 0 ? sourceRoot : Child(sourceRoot, relative);
                var targetLocation = relative.Length == 0 ? targetRoot : Child(targetRoot, relative);
                using var source = WindowsRegistryProvider.Open(sourceLocation, false);
                if (RegistryTree.ValueHash(source) != entry.ValueHash)
                    throw Fault.New<RegistryConflictException>(WindowsMsg.SourceValuesChangedWhileCopyingPartialText);
                int slash = targetLocation.Path.LastIndexOf('\\');
                using var parent = WindowsRegistryProvider.Open(targetLocation.WithPath(targetLocation.Path[..slash]), writable: true);
                using var target = RegistryRaw.CreateNewKey(parent, targetLocation.Path[(slash + 1)..], c.TargetKey.Session);
                created++;
                foreach (var name in RegistryRaw.ValueNames(source))
                {
                    var value = RegistryRaw.Read(source, name);
                    if (value.Data.Length != value.Length) throw Fault.New<IOException>(WindowsMsg.ValueTooLargeToCopySafelyText);
                    RegistryRaw.Set(target, name, value.Type, value.Data);
                    var verified = RegistryRaw.Read(target, name);
                    if (verified.Type != value.Type || !verified.Data.AsSpan().SequenceEqual(value.Data))
                        throw Fault.New<IOException>(WindowsMsg.CopiedRegistryValueCouldNotVerifiedText);
                }
            }
            if (RegistryTree.Digest(RegistryTree.Scan(sourceRoot, ct)) != c.TreeDigest)
                throw Fault.New<RegistryConflictException>(WindowsMsg.SourceChangedDuringCopyDestinationPartialText);
            log.Done(step, StepOutcome.Committed);
            return new RegistryChange(RegistryAction.DeleteKey, c.TargetKey, c.TargetName,
                TreeDigest: RegistryTree.Digest(RegistryTree.Scan(targetRoot, ct)));
        }
        catch
        {
            log.Done(step, created > 0 ? StepOutcome.PartiallyApplied : StepOutcome.Failed, $"{created} of {snapshot.KeyCount} keys created");
            if (created > 0) log.Issue(new JobIssue(IssueSeverity.Error, targetRoot.ToString(),
                WindowsMsg.RegistryKeysCreatedPartlyText(created, snapshot.KeyCount), StepOutcome.PartiallyApplied));
            throw;
        }
    }

    private static RegistryChange? DeleteKey(RegistryChange c, IRegistryStepLog log, Action checkpoint, CancellationToken ct)
    {
        var root = Child(c.Key, c.Name);
        var snapshot = RegistryTree.Scan(root, ct);
        if (c.TreeDigest is null || !string.Equals(c.TreeDigest, RegistryTree.Digest(snapshot), StringComparison.Ordinal))
            throw Fault.New<RegistryConflictException>(WindowsMsg.KeySubtreeChangedSinceConfirmationReviewText);
        int step = log.Intent("reg-delete-key", root.ToString());
        int removed = 0;
        try
        {
            // Children before parents. Each key is opened as itself (a link as the link), checked through that same
            // handle, and deleted through it, so a key swapped for a link cannot redirect the deletion.
            foreach (var entry in snapshot.Keys.Reverse())
            {
                checkpoint();
                var location = entry.RelativePath.Length == 0 ? root : Child(root, entry.RelativePath);
                int slash = location.Path.LastIndexOf('\\');
                using var parent = WindowsRegistryProvider.Open(location.WithPath(location.Path[..slash]), writable: false);
                using var victim = RegistryRaw.OpenForDelete(parent, location.Path[(slash + 1)..]);
                bool link = RegistryRaw.IsLink(victim);
                if (entry.IsLink != link) throw Fault.New<RegistryConflictException>(WindowsMsg.RegistryKeyBecameLinkOrOrdinaryText);
                if (!link && RegistryTree.ValueHash(victim) != entry.ValueHash)
                    throw Fault.New<RegistryConflictException>(WindowsMsg.RegistryKeyValuesChangedDuringDeletionText);
                RegistryRaw.DeleteOpenKey(victim);
                removed++;
            }
            log.Done(step, StepOutcome.Committed);
            return null;
        }
        catch
        {
            log.Done(step, removed > 0 ? StepOutcome.PartiallyApplied : StepOutcome.Failed, $"{removed} of {snapshot.KeyCount} keys removed");
            if (removed > 0) log.Issue(new JobIssue(IssueSeverity.Error, root.ToString(),
                WindowsMsg.RegistryKeysDeletedPartlyText(removed, snapshot.KeyCount), StepOutcome.PartiallyApplied));
            throw;
        }
    }

    private static void RequireExpected(RegistryKey key, string name, RegistryValueSnapshot? expected)
    {
        var actual = RegistryRaw.ReadIfPresent(key, name);
        if (actual is not null && actual.Data.Length != actual.Length)
            throw Fault.New<IOException>(WindowsMsg.CurrentValueTooLargeToCompareText);
        if (expected is null ? actual is not null : actual is null || actual.Type != expected.Type || !actual.Data.AsSpan().SequenceEqual(expected.Data))
            throw Fault.New<RegistryConflictException>(expected is null
                ? WindowsMsg.ValueWithThisNameExistsNowText
                : WindowsMsg.RegistryValueChangedSinceItReadText);
    }

    private static void Verify(RegistryKey key, string name, RegistryValueSnapshot desired)
    {
        var actual = RegistryRaw.ReadIfPresent(key, name);
        if (actual is null || actual.Type != desired.Type || !actual.Data.AsSpan().SequenceEqual(desired.Data))
            throw Fault.New<IOException>(WindowsMsg.RegistryWriteCouldNotVerifiedInspectText);
    }

    private static void ValidateName(string name, bool key)
    {
        if (name.Contains('\0') || name.Length > 16383 || key && (name.Length == 0 || name.Contains('\\')))
            throw Fault.New<ArgumentException>(WindowsMsg.InvalidRegistryNameText);
    }

    /// <summary>Access denied, which an administrator retry may resolve (as opposed to conflicts or missing keys).</summary>
    public static bool IsAccessDenied(Exception ex) =>
        ex is UnauthorizedAccessException or System.Security.SecurityException || ex is Win32Exception { NativeErrorCode: 5 };
}
