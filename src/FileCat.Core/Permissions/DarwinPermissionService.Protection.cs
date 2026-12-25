using System.Collections.Immutable;
using System.Runtime.InteropServices;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Permissions;

internal sealed unsafe partial class DarwinPermissionService
{
    internal const uint UserLocked = 0x2, UserAppendOnly = 0x4, UserProtection = UserLocked | UserAppendOnly;
    internal const uint SystemImmutable = 0x20000, SystemAppendOnly = 0x40000, SystemProtection = SystemImmutable | SystemAppendOnly;
    private static LocalizedText ActiveProtectionRefusal => PermissionsMsg.ClearFileProtectionFirstText;

    internal static bool CanEditProtection(PermissionSnapshot snapshot) =>
        (snapshot.Flags.Value.GetValueOrDefault().WritableBits & UserProtection) == UserProtection;

    internal static PermissionSnapshot PreviewProtection(PermissionSnapshot snapshot, ImmutableArray<PermissionDelta> changes)
    {
        foreach (var change in OrderDarwinChanges(snapshot, changes))
            snapshot = change switch
            {
                ChangePermissionFlags flags => PreviewFlags(snapshot, flags),
                ChangePermissionMode mode => PreviewMode(snapshot, mode),
                _ => throw Fault.New<NotSupportedException>(PermissionsMsg.ReviewChangeToDarwinFileProtectionText)
            };
        return snapshot;
    }

    internal static PermissionSnapshot PreviewFlags(PermissionSnapshot snapshot, ChangePermissionFlags change)
    {
        if (snapshot.Flags.Value is not { } before || change.TouchedBits == 0 ||
            (change.TouchedBits & (before.KnownBits & before.WritableBits)) != change.TouchedBits ||
            (change.Bits & ~change.TouchedBits) != 0)
            throw Fault.New<NotSupportedException>(PermissionsMsg.OnlyReviewedWritableDarwinFileFlagsText);
        return snapshot with { Flags = snapshot.Flags with { Value = before with { Bits = PatchFlags((uint)before.Bits, change) } } };
    }

    private static uint PatchFlags(uint current, ChangePermissionFlags change) =>
        (current & ~(uint)change.TouchedBits) | (uint)(change.Bits & change.TouchedBits);

    private static LocalizedText DescribeFlagCall(ChangePermissionFlags change, bool descriptor)
    {
        if (change.TouchedBits == FinderHidden)
            return NativeCallText.Darwin(descriptor, "fsetattrlist", "setattrlistat", PermissionsMsg.WorkFinderHiddenText);
        bool clears = change.Bits == 0;
        return NativeCallText.Darwin(descriptor, "fchflags", "setattrlistat", change.TouchedBits switch
        {
            UserLocked => clears ? PermissionsMsg.WorkClearFinderLockedText : PermissionsMsg.WorkSetFinderLockedText,
            UserAppendOnly => clears ? PermissionsMsg.WorkClearAppendOnlyText : PermissionsMsg.WorkSetAppendOnlyText,
            _ => clears ? PermissionsMsg.WorkClearBothProtectionsText : PermissionsMsg.WorkSetBothProtectionsText,
        });
    }

    private static ImmutableArray<PermissionDelta> OrderDarwinChanges(PermissionSnapshot original, ImmutableArray<PermissionDelta> changes)
    {
        var flags = changes.OfType<ChangePermissionFlags>().SingleOrDefault();
        var other = changes.Where(change => change is not ChangePermissionFlags).OrderBy(change => change.Section == PermissionSections.Mode ? 0 : 1);
        uint before = (uint)original.Flags.Value!.Value.Bits;
        uint after = flags is null ? before : (uint)PreviewFlags(original, flags).Flags.Value!.Value.Bits;
        uint clear = before & ~after & UserProtection;
        uint protect = after & ~before & UserProtection;
        uint hidden = (before ^ after) & FinderHidden;
        if ((other.Any() || hidden != 0) && ((before & ~clear) & (UserProtection | SystemProtection)) != 0)
            throw Fault.New<NotSupportedException>(ActiveProtectionRefusal);

        var order = ImmutableArray.CreateBuilder<PermissionDelta>(5);
        if (clear != 0) order.Add(new ChangePermissionFlags(0, clear));
        order.AddRange(other);
        if (hidden != 0) order.Add(new ChangePermissionFlags(after & hidden, hidden));
        if (protect != 0) order.Add(new ChangePermissionFlags(protect, protect));
        if (order.Count == 0 && flags is not null) order.Add(flags);
        return order.ToImmutable();
    }

    [LibraryImport("libc", EntryPoint = "fchflags", SetLastError = true)]
    private static partial int SetProtectedFlags(SafeFileHandle handle, uint flags);
}
