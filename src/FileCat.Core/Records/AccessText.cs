using System.Globalization;
using System.Text;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Records;

/// <summary>One access-control entry in words, as Windows' own Security tab would say it.</summary>
/// <param name="AppliesTo">For a folder: "This folder, subfolders and files" and the like; empty for a file.</param>
public sealed record AccessEntry(LocalizedText Type, LocalizedText Who, LocalizedText Rights, LocalizedText AppliesTo, bool Inherited);

/// <summary>One right that an entry gives or refuses (winnt.h, FILE_READ_DATA and the like).</summary>
internal enum AccessRight : uint
{
    ReadData = 0x1,
    WriteData = 0x2,
    AppendData = 0x4,
    ReadEas = 0x8,
    WriteEas = 0x10,
    Execute = 0x20,
    DeleteChildren = 0x40,
    ReadAttributes = 0x80,
    WriteAttributes = 0x100,
    Delete = 0x1_0000,
    ReadPermissions = 0x2_0000,
    ChangePermissions = 0x4_0000,
    TakeOwnership = 0x8_0000,
    SystemSecurity = 0x100_0000,
}

/// <summary>The rights that the Security tab names together.</summary>
internal enum AccessLevel { FullControl, Modify, ReadWriteAndExecute, ReadAndExecute, Read, Write, Execute }

/// <summary>Where an entry of a folder's access list holds.</summary>
internal enum AccessScope { ThisFolder, ThisFolderSubfoldersAndFiles, ThisFolderAndSubfolders, ThisFolderAndFiles, SubfoldersAndFiles, Subfolders, Files }

/// <summary>What a security descriptor allows, in words (D-56), and what stands out in it.</summary>
/// <param name="Dacl">What the list as a whole says when that matters (none, empty, protected from inheritance), or null.</param>
public sealed record AccessSummary(IReadOnlyList<AccessEntry> Entries, LocalizedText? Dacl, IReadOnlyList<RecordFinding> Findings);

/// <summary>
/// Windows security descriptors (SDDL) in words: each entry's rights named as the Security tab names them (in folder
/// terms for a folder), where it applies, whether it is inherited, and which entries let everyone, all users, or any
/// app change the item: the weak permissions privilege escalation looks for.
/// </summary>
public static class AccessText
{
    private const uint Synchronize = 0x0010_0000;
    private const uint GenericAll = 0x1000_0000, GenericExecute = 0x2000_0000, GenericWrite = 0x4000_0000, GenericRead = 0x8000_0000;
    private const uint WriteData = 0x2, AppendData = 0x4, DeleteChild = 0x40, Delete = 0x1_0000, WriteDac = 0x4_0000, WriteOwner = 0x8_0000;

    private static readonly Dictionary<string, uint> Codes = new(StringComparer.Ordinal)
    {
        ["GA"] = GenericAll, ["GR"] = GenericRead, ["GW"] = GenericWrite, ["GX"] = GenericExecute,
        ["FA"] = 0x001F_01FF, ["FR"] = 0x0012_0089, ["FW"] = 0x0012_0116, ["FX"] = 0x0012_00A0,
        ["SD"] = Delete, ["RC"] = 0x2_0000, ["WD"] = WriteDac, ["WO"] = WriteOwner,
        // Directory-service names that SDDL also uses for the low bits.
        ["CC"] = 0x1, ["DC"] = 0x2, ["LC"] = 0x4, ["SW"] = 0x8, ["RP"] = 0x10, ["WP"] = 0x20, ["DT"] = 0x40, ["LO"] = 0x80, ["CR"] = 0x100,
    };

    /// <summary>Who counts as "anyone": everyone, all users, guests, anonymous and interactive logons, domain users, and apps in any AppContainer.</summary>
    [FormatIdentifiers]
    private static readonly HashSet<string> Broad = new(StringComparer.OrdinalIgnoreCase)
    {
        "WD", "AU", "BU", "BG", "AN", "IU", "DU", "AC",
        "S-1-1-0", "S-1-5-11", "S-1-5-32-545", "S-1-5-32-546", "S-1-5-7", "S-1-5-4", "S-1-15-2-1", "S-1-15-2-2",
    };

    /// <summary>The SDDL one part per line (owner, group, DACL and SACL with their flags), each ACE on a line of its own.</summary>
    public static List<LocalizedText> SddlLines(string sddl, int indent = 0) =>
        [.. Parts(sddl).Select(p => ReportValues.Code(new string(' ', indent + (p.IsAce ? 2 : 0)) + p.Text))];

    /// <summary>
    /// The DACL's entries (and the integrity label, from the SACL) in words. <paramref name="account"/> names a SID string
    /// or alias ("BA"), or returns null.
    /// </summary>
    public static AccessSummary Describe(string sddl, bool folder, Func<string, string?> account)
    {
        var entries = new List<AccessEntry>();
        var findings = new List<RecordFinding>();
        LocalizedText? dacl = null;
        char part = ' ';
        int inDacl = 0;
        bool hasDacl = false;
        foreach (var (text, isAce) in Parts(sddl))
        {
            if (!isAce)
            {
                part = text[0];
                if (part != 'D') continue;
                hasDacl = true;
                string flags = text[2..];
                if (flags.Contains("NO_ACCESS_CONTROL", StringComparison.Ordinal))
                {
                    dacl = RecordsMsg.NoAccessListEveryoneHasFullAccessText;
                    findings.Add(new(true, RecordsMsg.NoAccessListAtAllText));
                }
                else if (flags.Contains('P')) dacl = RecordsMsg.AccessListProtectedText;
                continue;
            }
            var f = text[1..^1].Split(';');
            if (f.Length < 6) continue;
            if (part == 'S' && f[0] == "ML")
            {
                entries.Add(Label(f));
                continue;
            }
            if (part != 'D') continue;
            inDacl++;
            string who = account(f[5]) ?? f[5];
            uint? mask = Mask(f[2]);
            var type = f[0] switch
            {
                "A" => RecordsMsg.EntryAllowText,
                "D" => RecordsMsg.EntryDenyText,
                "OA" => RecordsMsg.EntryAllowObjectText,
                "OD" => RecordsMsg.EntryDenyObjectText,
                "XA" => RecordsMsg.EntryAllowIfText,
                "XD" => RecordsMsg.EntryDenyIfText,
                _ => ReportValues.Code(f[0]),
            };
            entries.Add(new AccessEntry(type, ReportValues.Outside(who), mask is { } m ? Words(m, folder) : ReportValues.Code(f[2]),
                folder ? AppliesTo(f[1]) : LocalizedText.Empty, f[1].Contains("ID", StringComparison.Ordinal)));
            if (f[0] == "A" && mask is { } allowed && !f[1].Contains("IO", StringComparison.Ordinal) && Broad.Contains(f[5]))
                Weak(findings, who, Specific(allowed), folder);
        }
        if (hasDacl && inDacl == 0 && dacl is null)
        {
            dacl = RecordsMsg.AccessListEmptyText;
        }
        return new AccessSummary(entries, dacl, findings);
    }

    /// <summary>What anyone may do to the item that changes it: the weak permissions privilege escalation looks for.</summary>
    private static void Weak(List<RecordFinding> findings, string who, uint mask, bool folder)
    {
        var strong = new List<LocalizedText>();
        var notable = new List<LocalizedText>();
        if (folder)
        {
            if ((mask & WriteData) != 0) notable.Add(RecordsMsg.AddFilesToItText);
            if ((mask & AppendData) != 0) notable.Add(RecordsMsg.AddSubfoldersText);
            if ((mask & DeleteChild) != 0) strong.Add(RecordsMsg.DeleteAnythingInItText);
        }
        else if ((mask & (WriteData | AppendData)) != 0) strong.Add(RecordsMsg.ChangeItsContentText);
        if ((mask & Delete) != 0) (folder ? notable : strong).Add(RecordsMsg.DeleteItText);
        if ((mask & WriteDac) != 0) strong.Add(RecordsMsg.ChangeItsPermissionsText);
        if ((mask & WriteOwner) != 0) strong.Add(RecordsMsg.TakeOwnershipOfItText);
        if (strong.Count > 0 || notable.Count > 0)
            findings.Add(new(strong.Count > 0, RecordsMsg.AccountCanDoThisText(who, Fmt.List([.. strong, .. notable], ListKind.And))));
    }

    private static AccessEntry Label(string[] f)
    {
        var level = f[5] switch
        {
            "LW" => RecordsMsg.IntegrityLowText,
            "ME" => RecordsMsg.IntegrityMediumText,
            "MP" => RecordsMsg.IntegrityMediumPlusText,
            "HI" => RecordsMsg.IntegrityHighText,
            "SI" => RecordsMsg.IntegritySystemText,
            "UT" => RecordsMsg.IntegrityUntrustedText,
            _ => ReportValues.Code(f[5]),
        };
        var policy = new List<LocalizedText>();
        if (f[2].Contains("NW", StringComparison.Ordinal)) policy.Add(RecordsMsg.NoWriteUpText);
        if (f[2].Contains("NR", StringComparison.Ordinal)) policy.Add(RecordsMsg.NoReadUpText);
        if (f[2].Contains("NX", StringComparison.Ordinal)) policy.Add(RecordsMsg.NoExecuteUpText);
        return new AccessEntry(RecordsMsg.IntegrityEntryText, level, Fmt.List(policy, ListKind.Plain), LocalizedText.Empty,
            f[1].Contains("ID", StringComparison.Ordinal));
    }

    /// <summary>An ACE's rights as a mask: hex, or SDDL's two-letter names run together ("FRFX"); null when unknown.</summary>
    internal static uint? Mask(string rights)
    {
        if (rights.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(rights.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hex) ? hex : null;
        if (rights.Length == 0 || rights.Length % 2 != 0) return null;
        uint mask = 0;
        for (int i = 0; i < rights.Length; i += 2)
        {
            if (!Codes.TryGetValue(rights.Substring(i, 2), out uint bits)) return null;
            mask |= bits;
        }
        return mask;
    }

    /// <summary>Generic rights as the file system maps them to its own.</summary>
    private static uint Specific(uint mask)
    {
        uint m = mask & 0x0FFF_FFFF;
        if ((mask & GenericAll) != 0) m |= 0x001F_01FF;
        if ((mask & GenericRead) != 0) m |= 0x0012_0089;
        if ((mask & GenericWrite) != 0) m |= 0x0012_0116;
        if ((mask & GenericExecute) != 0) m |= 0x0012_00A0;
        return m;
    }

    /// <summary>The rights as the Security tab names them ("modify", "read and execute"), or bit by bit.</summary>
    internal static LocalizedText Words(uint mask, bool folder)
    {
        uint m = Specific(mask) & ~Synchronize;
        AccessLevel? named = (m & 0x000F_01FF) == 0x000F_01FF ? AccessLevel.FullControl : m switch
        {
            0x0003_01BF => AccessLevel.Modify,
            0x0002_01BF => AccessLevel.ReadWriteAndExecute,
            0x0002_00A9 => AccessLevel.ReadAndExecute,
            0x0002_0089 => AccessLevel.Read,
            0x0000_0116 or 0x0002_0116 => AccessLevel.Write,
            0x0002_00A0 => AccessLevel.Execute,
            _ => null,
        };
        if (named is { } level) return folder ? RecordsMsg.RightsOnFolderText(level) : RecordsMsg.RightsOnFileText(level);
        var rights = Enum.GetValues<AccessRight>();
        var words = rights.Where(right => (m & (uint)right) != 0)
            .Select(right => folder ? RecordsMsg.RightOnFolderText(right) : RecordsMsg.RightOnFileText(right)).ToList();
        uint known = rights.Aggregate(0u, (all, right) => all | (uint)right);
        if ((m & ~known) != 0) words.Add(ReportValues.Code($"0x{m & ~known:X}"));
        return words.Count > 0 ? Fmt.List(words, ListKind.Plain) : RecordsMsg.NoRightsText;
    }

    /// <summary>Where a folder's entry applies, in the Security tab's words.</summary>
    internal static LocalizedText AppliesTo(string flags)
    {
        bool oi = flags.Contains("OI", StringComparison.Ordinal), ci = flags.Contains("CI", StringComparison.Ordinal);
        bool io = flags.Contains("IO", StringComparison.Ordinal), np = flags.Contains("NP", StringComparison.Ordinal);
        var where = RecordsMsg.EntryAppliesToText((oi, ci, io) switch
        {
            (false, false, _) => AccessScope.ThisFolder,
            (true, true, false) => AccessScope.ThisFolderSubfoldersAndFiles,
            (false, true, false) => AccessScope.ThisFolderAndSubfolders,
            (true, false, false) => AccessScope.ThisFolderAndFiles,
            (true, true, true) => AccessScope.SubfoldersAndFiles,
            (false, true, true) => AccessScope.Subfolders,
            (true, false, true) => AccessScope.Files,
        });
        return np && (oi || ci) ? RecordsMsg.AppliesToOneLevelText(where) : where;
    }

    /// <summary>The SDDL's parts at the top level: "O:…", "G:…", "D:flags", "S:flags", and each "(ACE)".</summary>
    private static List<(string Text, bool IsAce)> Parts(string sddl)
    {
        var parts = new List<(string, bool)>();
        var part = new StringBuilder();
        int depth = 0;
        void Flush()
        {
            if (part.Length > 0) parts.Add((part.ToString(), false));
            part.Clear();
        }
        for (int i = 0; i < sddl.Length; i++)
        {
            char ch = sddl[i];
            if (depth == 0 && ch is 'O' or 'G' or 'D' or 'S' && i + 1 < sddl.Length && sddl[i + 1] == ':') Flush();
            if (ch == '(')
            {
                if (depth == 0) Flush();
                depth++;
            }
            part.Append(ch);
            if (ch == ')' && depth > 0 && --depth == 0)
            {
                parts.Add((part.ToString(), true));
                part.Clear();
            }
        }
        Flush();
        return parts;
    }
}
