using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Permissions;

/// <summary>
/// Permission outcomes in words for every surface (L-03): a verdict, how it was read back, and which parts of the
/// permissions a call covered. Never an enum's name such as "FailedBeforeChange" or "VolumePolicy".
/// </summary>
public static class PermissionWords
{
    public static LocalizedText Verdict(PermissionVerdict verdict) =>
        NamesMsg.PermissionVerdictNameText(Enum.IsDefined(verdict) ? verdict : PermissionVerdict.Unattempted);

    /// <param name="propagation">The call changed a folder and what it holds: only the selected root was read back.</param>
    public static LocalizedText Verification(PermissionVerification verification, bool propagation = false) =>
        propagation && verification == PermissionVerification.SameObject ? PermissionsMsg.SameRootReadBackText
            : NamesMsg.PermissionVerificationNameText(Enum.IsDefined(verification) ? verification : PermissionVerification.NotAttempted);

    private static readonly PermissionSections[] Parts =
    [
        PermissionSections.Owner, PermissionSections.Group, PermissionSections.Mode, PermissionSections.Access, PermissionSections.Defaults,
        PermissionSections.Inheritance, PermissionSections.Audit, PermissionSections.Flags, PermissionSections.VolumePolicy,
        PermissionSections.Times, PermissionSections.FileCapabilities,
    ];

    /// <summary>The parts a call covered, in words: "owner, group, mode". A part this build does not know (a journal
    /// written by a newer FileCat) is said with its bits, never dropped.</summary>
    public static LocalizedText Sections(PermissionSections sections)
    {
        if (sections == PermissionSections.None) return PermissionsMsg.NoSectionText;
        var names = new List<LocalizedText>();
        var known = PermissionSections.None;
        foreach (var part in Parts)
        {
            known |= part;
            if ((sections & part) != 0) names.Add(NamesMsg.PermissionSectionNameText(part));
        }
        if ((sections & ~known) is var unknown && unknown != PermissionSections.None)
            names.Add(PermissionsMsg.OtherSectionsText((int)unknown));
        return Fmt.List(names, ListKind.Plain);
    }
}
