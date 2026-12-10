namespace FileCat.Core.Permissions;

/// <summary>
/// Permission outcomes in words for every surface (L-03): a verdict, how it was read back, and which parts of the
/// permissions a call covered. Never an enum's name such as "FailedBeforeChange" or "VolumePolicy".
/// </summary>
public static class PermissionWords
{
    public static string Verdict(PermissionVerdict verdict) => verdict switch
    {
        PermissionVerdict.Verified => "Verified changed",
        PermissionVerdict.AlreadyMatching => "Already matched",
        PermissionVerdict.AppliedWithFolderDrift => "Applied while the folder changed",
        PermissionVerdict.Partial => "Partially applied",
        PermissionVerdict.FailedBeforeChange => "Failed before change",
        PermissionVerdict.Conflict => "Reviewed state changed",
        PermissionVerdict.Uncertain => "Outcome uncertain",
        PermissionVerdict.Skipped => "Skipped",
        _ => "Unattempted",
    };

    /// <param name="propagation">The call changed a folder and what it holds: only the selected root was read back.</param>
    public static string Verification(PermissionVerification verification, bool propagation = false) => verification switch
    {
        PermissionVerification.SameObject => propagation ? "same root read back" : "same object read back",
        PermissionVerification.ServerPath => "server path read back",
        PermissionVerification.Unavailable => "read-back unavailable",
        _ => "no call dispatched",
    };

    private static readonly (PermissionSections Part, string Name)[] Parts =
    [
        (PermissionSections.Owner, "owner"), (PermissionSections.Group, "group"), (PermissionSections.Mode, "mode"),
        (PermissionSections.Access, "access rules"), (PermissionSections.Defaults, "default rules"),
        (PermissionSections.Inheritance, "inheritance"), (PermissionSections.Audit, "audit rules"),
        (PermissionSections.Flags, "flags"), (PermissionSections.VolumePolicy, "volume policy"),
        (PermissionSections.Times, "times"), (PermissionSections.FileCapabilities, "file capabilities"),
    ];

    /// <summary>The parts a call covered, in words: "owner, group, mode". A part this build does not know (a journal
    /// written by a newer FileCat) is said with its bits, never dropped.</summary>
    public static string Sections(PermissionSections sections)
    {
        if (sections == PermissionSections.None) return "no part";
        var names = new List<string>();
        var known = PermissionSections.None;
        foreach (var (part, name) in Parts)
        {
            known |= part;
            if ((sections & part) != 0) names.Add(name);
        }
        if ((sections & ~known) is var unknown && unknown != PermissionSections.None)
            names.Add($"other parts (0x{(int)unknown:X})");
        return string.Join(", ", names);
    }
}
