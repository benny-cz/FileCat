using System.Security.AccessControl;

namespace FileCat.Platform.Windows;

/// <summary>
/// Whether a folder FileCat keeps its own state in (the storage evidence journal folder, the EFS setup's application folder)
/// can be changed by no ordinary identity but the invoking user. Its owner may be that user, SYSTEM or the Administrators
/// group: a FileCat started as administrator creates its folders owned by Administrators, Windows' default owner for an
/// elevated token, and both identities already hold every right over the user's profile, so the write grants checked below
/// admit them too. A normal-user token holds Administrators for deny checks only, which gives it no owner rights there.
/// </summary>
internal static class WindowsUserNamespace
{
    internal const string LocalSystem = "S-1-5-18", Administrators = "S-1-5-32-544";
    /// <summary>Generic all/write, write DAC/owner, delete and file/directory write bits.</summary>
    private const uint ChangeRights = 0x500D0156u;

    internal enum Problem { None, NotUserNamespace, UnqualifiedEntry, ForeignWriter }

    internal static bool IsTrustedOwner(string? owner, string invoker) =>
        owner is not null && (owner == invoker || owner is LocalSystem or Administrators);

    internal static Problem Check(RawSecurityDescriptor security, string invoker)
    {
        ArgumentNullException.ThrowIfNull(security);
        if (!IsTrustedOwner(security.Owner?.Value, invoker) || security.DiscretionaryAcl is not { Count: > 0 } acl) return Problem.NotUserNamespace;
        foreach (var entry in acl)
        {
            if (entry is not QualifiedAce ace) return Problem.UnqualifiedEntry;
            if (ace.AceQualifier != AceQualifier.AccessAllowed || (ace.AceFlags & AceFlags.InheritOnly) != 0) continue;
            string sid = ace.SecurityIdentifier.Value;
            if (sid != invoker && sid is not (LocalSystem or Administrators) && (unchecked((uint)ace.AccessMask) & ChangeRights) != 0)
                return Problem.ForeignWriter;
        }
        return Problem.None;
    }
}
