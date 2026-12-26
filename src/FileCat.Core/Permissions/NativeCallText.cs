using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Permissions;

/// <summary>What a native permissions call reaches its object by.</summary>
internal enum NativeCallTarget { RetainedDescriptor, HeldDescriptor, CheckedParentAndName }

/// <summary>A native call as a review and its receipt name it: "fchmod (retained descriptor)".</summary>
internal static class NativeCallText
{
    internal static LocalizedText Of([Technical] string call, NativeCallTarget target, LocalizedText? what = null) => what is null
        ? PermissionsMsg.NativeCallNameText(target, call) : PermissionsMsg.NativeCallNameWithWorkText(target, call, what);

    /// <summary>The call of a Darwin route: on the descriptor FileCat keeps open, or by the checked parent and name.</summary>
    internal static LocalizedText Darwin(bool descriptor, [Technical] string held, [Technical] string byName, LocalizedText? what = null) =>
        Of(descriptor ? held : byName, descriptor ? NativeCallTarget.RetainedDescriptor : NativeCallTarget.CheckedParentAndName, what);
}
