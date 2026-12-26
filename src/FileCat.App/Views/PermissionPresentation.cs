using System.Globalization;
using FileCat.App.Messages;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Platform.Windows.Permissions;

namespace FileCat.App.Views;

/// <summary>
/// Plain-language names for the facts the permissions inspector shows. Every name is derived from the stored value, which
/// stays available beside it (an entry's details, a copy button): a name explains, the value is the evidence.
/// </summary>
internal static class PermissionPresentation
{
    // Windows file and folder rights (winnt.h). Explorer's basic names are exact combinations of these.
    private const uint WriteData = 0x2, AppendData = 0x4, WriteEa = 0x10, WriteAttributes = 0x100, ReadControl = 0x20000,
        Synchronize = 0x100000;
    private const uint WriteSet = WriteData | AppendData | WriteEa | WriteAttributes | Synchronize;

    /// <summary>Explorer's basic name for an access mask, or "Special" when the mask is no basic combination.</summary>
    internal static LocalizedText WindowsAccess(uint mask, byte flags, bool directory)
    {
        var kind = WindowsTerminalPermissionReader.AccessKind(mask, flags, directory);
        if (kind != WindowsAccessKind.Special) return kind.DisplayName();
        // Generic bits mean what Windows maps them to for files; SYNCHRONIZE never changes the name Explorer shows.
        uint rights = WindowsFileAccessRights.MapGeneric(mask) | Synchronize;
        if ((rights & ~ReadControl) == WriteSet) return PermissionsUiMsg.AccessWriteText;
        if (rights == (WindowsFileAccessRights.PresetMask(WindowsFileAccessPreset.Read) | WriteSet)) return PermissionsUiMsg.AccessReadWriteText;
        if (rights == (WindowsFileAccessRights.PresetMask(WindowsFileAccessPreset.ReadAndExecute) | WriteSet))
            return PermissionsUiMsg.AccessReadWriteExecuteText;
        return kind.DisplayName();
    }

    /// <summary>Every right a mask grants, by its file or folder name; unknown bits are listed by value.</summary>
    internal static IReadOnlyList<LocalizedText> WindowsRights(uint mask, bool directory) =>
        WindowsTerminalPermissionReader.DescribeRights(mask, directory);

    /// <summary>Which objects a rule reaches. A file's rule reaches only the file; a folder's follows its inheritance flags.</summary>
    internal static (RuleReach Reach, bool OneLevel) WindowsReach(byte flags, bool directory)
    {
        if (!directory) return (RuleReach.ThisFile, false);
        bool files = (flags & 1) != 0, folders = (flags & 2) != 0, oneLevel = (flags & 4) != 0, inheritOnly = (flags & 8) != 0;
        var reach = (files, folders, inheritOnly) switch
        {
            (false, false, false) => RuleReach.ThisFolder,
            (false, false, true) => RuleReach.NoTargets,
            (true, true, false) => RuleReach.FolderSubfoldersAndFiles,
            (false, true, false) => RuleReach.FolderAndSubfolders,
            (true, false, false) => RuleReach.FolderAndFiles,
            (true, true, true) => RuleReach.SubfoldersAndFiles,
            (false, true, true) => RuleReach.Subfolders,
            (true, false, true) => RuleReach.Files,
        };
        return (reach, oneLevel && (files || folders));
    }

    /// <summary>What a rule reaches, as the column "Applies to" says it.</summary>
    internal static LocalizedText WindowsAppliesTo(byte flags, bool directory) => Words(WindowsReach(flags, directory), PermissionsUiMsg.ReachNameText);

    /// <summary>What a rule reaches, in the words that <paramref name="name"/> has for it.</summary>
    internal static LocalizedText Words((RuleReach Reach, bool OneLevel) rule, Func<RuleReach, LocalizedText> name) =>
        rule.OneLevel ? PermissionsUiMsg.OneLevelText(name(rule.Reach)) : name(rule.Reach);

    internal static LocalizedText Source(bool inherited) => inherited ? PermissionsUiMsg.InheritedText : PermissionsUiMsg.ExplicitText;

    /// <summary><see cref="Source"/> as a part of a line.</summary>
    internal static LocalizedText SourcePart(bool inherited) => inherited ? PermissionsUiMsg.InheritedPartText : PermissionsUiMsg.ExplicitPartText;

    internal static LocalizedText WindowsType(WindowsAce entry) => entry.Kind switch
    {
        WindowsAceKind.Allow => PermissionsUiMsg.RuleAllowText,
        WindowsAceKind.Deny => PermissionsUiMsg.RuleDenyText,
        _ => PermissionsUiMsg.RuleOfTypeText(Hex(entry.Type, 2))
    };

    internal static LocalizedText DarwinType(DarwinAceKind kind) => kind switch
    {
        DarwinAceKind.Allow => PermissionsUiMsg.RuleAllowText,
        DarwinAceKind.Deny => PermissionsUiMsg.RuleDenyText,
        _ => PermissionsUiMsg.RuleOtherText
    };

    internal static LocalizedText AuditType(WindowsAuditAce entry) => entry.Type switch
    {
        2 when entry.AuditsSuccess && entry.AuditsFailure => PermissionsUiMsg.AuditBothText,
        2 when entry.AuditsSuccess => PermissionsUiMsg.AuditSuccessText,
        2 when entry.AuditsFailure => PermissionsUiMsg.AuditFailureText,
        2 => PermissionsUiMsg.AuditNoOutcomeText,
        0x11 => PermissionsUiMsg.IntegrityLabelText,
        _ => PermissionsUiMsg.RuleOfTypeText(Hex(entry.Type, 2))
    };

    /// <summary>The integrity level a mandatory label names (S-1-16-x), with the access it blocks from lower levels.</summary>
    internal static LocalizedText IntegrityLabel(string sid, uint mask)
    {
        var level = sid switch
        {
            "S-1-16-0" => PermissionEditorMsg.IntegrityUntrustedText,
            "S-1-16-4096" => PermissionEditorMsg.IntegrityLowText,
            "S-1-16-8192" => PermissionEditorMsg.IntegrityMediumText,
            "S-1-16-8448" => PermissionsUiMsg.IntegrityMediumPlusText,
            "S-1-16-12288" => PermissionEditorMsg.IntegrityHighText,
            "S-1-16-16384" => PermissionEditorMsg.IntegritySystemText,
            "S-1-16-20480" => PermissionEditorMsg.IntegrityProtectedText,
            _ => LocalizedText.Of(MessageArg.Code(sid))
        };
        var policy = new List<LocalizedText>();
        if ((mask & 1) != 0) policy.Add(PermissionsUiMsg.NoWriteUpText);
        if ((mask & 2) != 0) policy.Add(PermissionsUiMsg.NoReadUpText);
        if ((mask & 4) != 0) policy.Add(PermissionsUiMsg.NoExecuteUpText);
        return policy.Count == 0 ? level : PermissionsUiMsg.LevelWithPolicyText(level, Fmt.List(policy, ListKind.Plain));
    }

    /// <summary>
    /// English names of Windows' well-known accounts, shown at once and without any lookup. A local lookup may then replace
    /// one with the name this Windows uses (for example a localized one).
    /// </summary>
    [FormatIdentifiers]
    internal static string? WellKnownWindowsName(string sid) => sid switch
    {
        "S-1-1-0" => "Everyone",
        "S-1-2-0" => "LOCAL",
        "S-1-3-0" => "CREATOR OWNER",
        "S-1-3-1" => "CREATOR GROUP",
        "S-1-3-4" => "OWNER RIGHTS",
        "S-1-5-1" => "DIALUP",
        "S-1-5-2" => "NETWORK",
        "S-1-5-3" => "BATCH",
        "S-1-5-4" => "INTERACTIVE",
        "S-1-5-6" => "SERVICE",
        "S-1-5-7" => "ANONYMOUS LOGON",
        "S-1-5-9" => "ENTERPRISE DOMAIN CONTROLLERS",
        "S-1-5-10" => "SELF",
        "S-1-5-11" => "Authenticated Users",
        "S-1-5-12" => "RESTRICTED",
        "S-1-5-13" => "TERMINAL SERVER USER",
        "S-1-5-14" => "REMOTE INTERACTIVE LOGON",
        "S-1-5-15" => "This Organization",
        "S-1-5-17" => "IUSR",
        "S-1-5-18" => "SYSTEM",
        "S-1-5-19" => "LOCAL SERVICE",
        "S-1-5-20" => "NETWORK SERVICE",
        "S-1-5-32-544" => "Administrators",
        "S-1-5-32-545" => "Users",
        "S-1-5-32-546" => "Guests",
        "S-1-5-32-547" => "Power Users",
        "S-1-5-32-551" => "Backup Operators",
        "S-1-5-32-555" => "Remote Desktop Users",
        "S-1-5-32-568" => "IIS_IUSRS",
        "S-1-5-80-0" => "ALL SERVICES",
        "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464" => "TrustedInstaller",
        "S-1-15-2-1" => "ALL APPLICATION PACKAGES",
        "S-1-15-2-2" => "ALL RESTRICTED APPLICATION PACKAGES",
        "S-1-15-3-1024-1065365936-1281604716-3511738428-1654721687-432734479-3232135806-4053264122-3456934681" => "Internet Explorer AppContainer",
        "S-1-16-0" => "Untrusted Mandatory Level",
        "S-1-16-4096" => "Low Mandatory Level",
        "S-1-16-8192" => "Medium Mandatory Level",
        "S-1-16-8448" => "Medium plus Mandatory Level",
        "S-1-16-12288" => "High Mandatory Level",
        "S-1-16-16384" => "System Mandatory Level",
        "S-1-16-20480" => "Protected process Mandatory Level",
        _ when sid.StartsWith("S-1-16-", StringComparison.Ordinal) => sid + " Mandatory Level",
        _ => null
    };

    /// <summary>The Unix permission bits for one class as "Read, write, execute" style text, or "None".</summary>
    internal static LocalizedText UnixClassRights(ushort mode, int shift) =>
        (UnixRights)((mode >> shift) & 7) is var rights and not UnixRights.NoRights ? PermissionsUiMsg.UnixRightsLineText(rights)
            : PermissionsUiMsg.NoClassRightsText;

    /// <summary>The special Unix bits a mode sets, by name.</summary>
    internal static IReadOnlyList<LocalizedText> UnixSpecialBits(ushort mode)
    {
        var names = new List<LocalizedText>();
        if ((mode & 0x800) != 0) names.Add(PermissionsUiMsg.SetUserIdText);
        if ((mode & 0x400) != 0) names.Add(PermissionsUiMsg.SetGroupIdText);
        if ((mode & 0x200) != 0) names.Add(PermissionsUiMsg.StickyText);
        return names;
    }

    /// <summary>A number as the system's own tools write it: 0x and its hexadecimal digits.</summary>
    [return: Technical]
    internal static string Hex(ulong value, int digits) => "0x" + value.ToString("X" + digits, CultureInfo.InvariantCulture);
}
