using FileCat.App.Messages;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Metadata;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.App.Controls;

public enum ColumnField
{
    Name,
    Extension,
    Size,
    Modified,
    Created,
    Attributes,
    /// <summary>Containing folder of a result-set item.</summary>
    Folder,
    /// <summary>Registry value type or a provider-specific kind.</summary>
    Kind,
    /// <summary>Registry data preview or archive member details.</summary>
    Details,
    /// <summary>A lazily computed metadata field (<see cref="ColumnSpec.MetadataId"/>).</summary>
    Metadata,
}

public sealed record ColumnSpec(ColumnField Field, LocalizedText Header, double Width, bool RightAlign = false, bool Star = false)
{
    [Technical]
    public string? MetadataId { get; init; }
    /// <summary>Semantic label without rewriting persisted profile headers.</summary>
    public LocalizedText DisplayHeader => MetadataId == BuiltInFields.Hidden.Id ? BuiltInFields.Hidden.Title : Header;

    /// <summary>A date column that shows seconds (a change journal's times).</summary>
    public bool Seconds { get; init; }

    public SortField? SortField => Field switch
    {
        ColumnField.Name => Core.Listing.SortField.Name,
        ColumnField.Extension => Core.Listing.SortField.Extension,
        ColumnField.Size => Core.Listing.SortField.Size,
        ColumnField.Modified => Core.Listing.SortField.Modified,
        ColumnField.Created => Core.Listing.SortField.Created,
        ColumnField.Attributes => Core.Listing.SortField.Attributes,
        ColumnField.Metadata => Core.Listing.SortField.Metadata,
        ColumnField.Folder => Core.Listing.SortField.Metadata,
        _ => null,
    };

    /// <summary>The sort key a Folder column uses (<see cref="ViewModels.TabViewModel"/> supplies each item's folder).</summary>
    [Technical]
    public const string FolderSortKey = "folder";
}

/// <summary>Built-in column profiles (the defaults of <see cref="ColumnProfileSet"/>) and dedicated layouts.</summary>
public static class ColumnProfiles
{
    /// <summary>
    /// How much of the space the fixed columns leave a filling column takes, against the other filling columns' shares
    /// (its <see cref="ColumnSpec.Width"/>): a name's, and most columns'.
    /// </summary>
    public const double DefaultFillShare = 200;

    /// <summary>A link target is a path, most often longer than the name beside it: filling, it takes a larger share.</summary>
    public const double LinkTargetFillShare = 260;

    /// <summary>Linux and macOS show permissions and ownership where Windows shows attributes and file versions.</summary>
    public static IReadOnlyList<(string Name, ColumnSpec[] Columns)> Defaults { get; } = OperatingSystem.IsWindows() ? WindowsDefaults() : UnixDefaults();

    private static List<(string Name, ColumnSpec[] Columns)> UnixDefaults() =>
    [
        (ColumnProfile.BuiltInNames.Details, [
            new(ColumnField.Name, ControlsMsg.ColumnNameText, DefaultFillShare, Star: true),
            new(ColumnField.Extension, ControlsMsg.ColumnExtensionText, 56),
            new(ColumnField.Size, ControlsMsg.ColumnSizeText, 86, RightAlign: true),
            new(ColumnField.Modified, ControlsMsg.ColumnModifiedText, 128),
            new(ColumnField.Metadata, BuiltInFields.Permissions.Title, 88) { MetadataId = "permissions" },
        ]),
        (ColumnProfile.BuiltInNames.Brief, [
            new(ColumnField.Name, ControlsMsg.ColumnNameText, DefaultFillShare, Star: true),
            new(ColumnField.Size, ControlsMsg.ColumnSizeText, 86, RightAlign: true),
        ]),
        (ColumnProfile.BuiltInNames.Full, [
            new(ColumnField.Name, ControlsMsg.ColumnNameText, DefaultFillShare, Star: true),
            new(ColumnField.Extension, ControlsMsg.ColumnExtensionText, 56),
            new(ColumnField.Size, ControlsMsg.ColumnSizeText, 96, RightAlign: true),
            new(ColumnField.Modified, ControlsMsg.ColumnModifiedText, 128),
            new(ColumnField.Created, ControlsMsg.ColumnCreatedText, 128),
            new(ColumnField.Metadata, BuiltInFields.Permissions.Title, 88) { MetadataId = "permissions" },
            new(ColumnField.Metadata, BuiltInFields.Owner.Title, 90) { MetadataId = "owner" },
            new(ColumnField.Metadata, BuiltInFields.Group.Title, 90) { MetadataId = "group" },
            new(ColumnField.Metadata, BuiltInFields.Hidden.Title, 70, RightAlign: true) { MetadataId = "hidden" },
        ]),
        (ColumnProfile.BuiltInNames.Media, [
            new(ColumnField.Name, ControlsMsg.ColumnNameText, DefaultFillShare, Star: true),
            new(ColumnField.Size, ControlsMsg.ColumnSizeText, 86, RightAlign: true),
            new(ColumnField.Metadata, BuiltInFields.Dimensions.Title, 110, RightAlign: true) { MetadataId = "dimensions" },
            new(ColumnField.Metadata, BuiltInFields.Zone.Title, 90) { MetadataId = "zone" },
            new(ColumnField.Modified, ControlsMsg.ColumnModifiedText, 128),
        ]),
        (ColumnProfile.BuiltInNames.Links, [
            new(ColumnField.Name, ControlsMsg.ColumnNameText, DefaultFillShare, Star: true),
            new(ColumnField.Metadata, BuiltInFields.LinkTarget.Title, LinkTargetFillShare, Star: true) { MetadataId = "linkTarget" },
            new(ColumnField.Modified, ControlsMsg.ColumnModifiedText, 128),
        ]),
    ];

    private static List<(string Name, ColumnSpec[] Columns)> WindowsDefaults() =>
    [
        (ColumnProfile.BuiltInNames.Details, [
            new(ColumnField.Name, ControlsMsg.ColumnNameText, DefaultFillShare, Star: true),
            new(ColumnField.Extension, ControlsMsg.ColumnExtensionText, 56),
            new(ColumnField.Size, ControlsMsg.ColumnSizeText, 86, RightAlign: true),
            new(ColumnField.Modified, ControlsMsg.ColumnModifiedText, 128),
            new(ColumnField.Attributes, ControlsMsg.ColumnAttributesText, 44),
        ]),
        (ColumnProfile.BuiltInNames.Brief, [
            new(ColumnField.Name, ControlsMsg.ColumnNameText, DefaultFillShare, Star: true),
            new(ColumnField.Size, ControlsMsg.ColumnSizeText, 86, RightAlign: true),
        ]),
        (ColumnProfile.BuiltInNames.Full, [
            new(ColumnField.Name, ControlsMsg.ColumnNameText, DefaultFillShare, Star: true),
            new(ColumnField.Extension, ControlsMsg.ColumnExtensionText, 56),
            new(ColumnField.Size, ControlsMsg.ColumnSizeText, 96, RightAlign: true),
            new(ColumnField.Modified, ControlsMsg.ColumnModifiedText, 128),
            new(ColumnField.Created, ControlsMsg.ColumnCreatedText, 128),
            new(ColumnField.Metadata, BuiltInFields.Version.Title, 110) { MetadataId = "version" },
            new(ColumnField.Metadata, BuiltInFields.Hidden.Title, 70, RightAlign: true) { MetadataId = "hidden" },
            new(ColumnField.Attributes, ControlsMsg.ColumnAttributesText, 50),
        ]),
        (ColumnProfile.BuiltInNames.Media, [
            new(ColumnField.Name, ControlsMsg.ColumnNameText, DefaultFillShare, Star: true),
            new(ColumnField.Size, ControlsMsg.ColumnSizeText, 86, RightAlign: true),
            new(ColumnField.Metadata, BuiltInFields.Dimensions.Title, 110, RightAlign: true) { MetadataId = "dimensions" },
            new(ColumnField.Metadata, BuiltInFields.Zone.Title, 90) { MetadataId = "zone" },
            new(ColumnField.Modified, ControlsMsg.ColumnModifiedText, 128),
        ]),
        (ColumnProfile.BuiltInNames.Links, [
            new(ColumnField.Name, ControlsMsg.ColumnNameText, DefaultFillShare, Star: true),
            new(ColumnField.Metadata, BuiltInFields.LinkTarget.Title, LinkTargetFillShare, Star: true) { MetadataId = "linkTarget" },
            new(ColumnField.Modified, ControlsMsg.ColumnModifiedText, 128),
        ]),
    ];

    public static ColumnSpec[] ResultSet { get; } =
    [
        new(ColumnField.Name, ControlsMsg.ColumnNameText, 180, Star: true),
        new(ColumnField.Kind, ControlsMsg.ColumnKindText, 70),
        new(ColumnField.Folder, ControlsMsg.ColumnFolderText, 220, Star: true) { MetadataId = ColumnSpec.FolderSortKey },
        new(ColumnField.Size, ControlsMsg.ColumnSizeText, 86, RightAlign: true),
        new(ColumnField.Modified, ControlsMsg.ColumnModifiedText, 128),
        new(ColumnField.Attributes, ControlsMsg.ColumnAttributesText, 50),
    ];

    /// <summary>Find's duplicates: each file's group beside it, the groups in the order found.</summary>
    public static ColumnSpec[] Duplicates { get; } =
    [
        new(ColumnField.Name, ControlsMsg.ColumnNameText, 180, Star: true),
        new(ColumnField.Details, ControlsMsg.ColumnDuplicatesText, 150),
        new(ColumnField.Folder, ControlsMsg.ColumnFolderText, 220, Star: true) { MetadataId = ColumnSpec.FolderSortKey },
        new(ColumnField.Size, ControlsMsg.ColumnSizeText, 86, RightAlign: true),
        new(ColumnField.Modified, ControlsMsg.ColumnModifiedText, 128),
    ];

    /// <summary>The list of working sets: each set's name, size in items, and when it last changed.</summary>
    public static ColumnSpec[] WorkingSetList { get; } =
    [
        new(ColumnField.Name, ControlsMsg.ColumnWorkingSetText, 240, Star: true),
        new(ColumnField.Details, ControlsMsg.ColumnItemsText, 110),
        new(ColumnField.Modified, ControlsMsg.ColumnChangedText, 128),
    ];

    /// <summary>Deleted items: how much can come back, and the evidence for it.</summary>
    public static ColumnSpec[] Recovery { get; } =
    [
        new(ColumnField.Name, ControlsMsg.ColumnNameText, 200, Star: true),
        new(ColumnField.Size, ControlsMsg.ColumnSizeText, 86, RightAlign: true),
        new(ColumnField.Modified, ControlsMsg.ColumnModifiedText, 128),
        new(ColumnField.Kind, ControlsMsg.ColumnRecoveryStateText, 96),
        new(ColumnField.Details, ControlsMsg.ColumnEvidenceText, 320, Star: true),
    ];

    /// <summary>A file's streams and attributes (D-55): what each is, how big, and what it says.</summary>
    public static ColumnSpec[] HiddenData { get; } =
    [
        new(ColumnField.Name, ControlsMsg.ColumnNameText, 200, Star: true),
        new(ColumnField.Kind, ControlsMsg.ColumnKindText, 120),
        new(ColumnField.Size, ControlsMsg.ColumnSizeText, 86, RightAlign: true),
        new(ColumnField.Details, ControlsMsg.ColumnWhatItSaysText, 340, Star: true),
    ];

    /// <summary>A volume's change journal (D-56): each entry's name, time to the second, what happened, and its folder.</summary>
    public static ColumnSpec[] Journal { get; } =
    [
        new(ColumnField.Name, ControlsMsg.ColumnNameText, 300, Star: true),
        new(ColumnField.Modified, ControlsMsg.ColumnTimeText, 150) { Seconds = true },
        new(ColumnField.Kind, ControlsMsg.ColumnWhatHappenedText, 190),
        new(ColumnField.Details, ControlsMsg.ColumnFolderText, 260, Star: true),
    ];

    /// <summary>Windows' Recycle Bin: each item's name, the folder it was deleted from, its size, and when it was deleted.</summary>
    public static ColumnSpec[] RecycleBin { get; } =
    [
        new(ColumnField.Name, ControlsMsg.ColumnNameText, 220, Star: true),
        new(ColumnField.Details, ControlsMsg.ColumnDeletedFromText, 280, Star: true),
        new(ColumnField.Size, ControlsMsg.ColumnSizeText, 86, RightAlign: true),
        new(ColumnField.Modified, ControlsMsg.ColumnDeletedText, 128),
    ];

    public static ColumnSpec[] Registry { get; } =
    [
        new(ColumnField.Name, ControlsMsg.ColumnNameText, 200, Star: true),
        new(ColumnField.Kind, ControlsMsg.ColumnRegistryTypeText, 120),
        new(ColumnField.Details, ControlsMsg.ColumnRegistryDataText, 240, Star: true),
        new(ColumnField.Size, ControlsMsg.ColumnSizeText, 70, RightAlign: true),
    ];
}

/// <summary>
/// A column the profile editor offers: its stable settings key and how to build it. Filling the remaining space, it
/// takes <paramref name="FillShare"/> of it against the other filling columns' shares.
/// </summary>
public sealed record ColumnChoice(string Key, LocalizedText TitleText, bool RightAlign, double DefaultWidth,
    double FillShare = ColumnProfiles.DefaultFillShare, LocalizedText? Description = null)
{
    /// <summary>The title in the language of the window. The choices are kept for the whole process, so they hold the text and not a rendering of it.</summary>
    public string Title => TitleText.ToString();
}

/// <summary>A column header's tooltip beyond its title: a lead sentence, a legend of terms, and hints.</summary>
public sealed record HeaderHelp(string? Lead, IReadOnlyList<(string Term, string Meaning)> Legend, IReadOnlyList<string> Hints);

/// <summary>One field description shared by the add box and the Analyze chooser.</summary>
public static class ColumnDescriptions
{
    public static LocalizedText For(string fieldId) => Known(fieldId) ?? ControlsMsg.UnknownColumnDescriptionText;

    /// <summary>
    /// What a column header's tooltip says beyond its title, or null for a column whose title says it all: a lead, a legend
    /// of the values to expect (Attr's letters, the commonest reparse types), and hints on where to look further.
    /// <paramref name="detailsKey"/> is the current shortcut of File-system details, which shows an item's reparse data.
    /// </summary>
    public static HeaderHelp? HeaderHelpFor(ColumnSpec column, bool windows, KeyChord? detailsKey, bool linux = false) => column.Field switch
    {
        ColumnField.Created when linux => new(ControlsMsg.BirthTimeHelp, [],
            [ControlsMsg.BirthTimeOfCopies,
             detailsKey is { } key ? ControlsMsg.FileDetailsShowAllTimesWithKey(key) : ControlsMsg.FileDetailsShowAllTimes]),
        ColumnField.Metadata when column.MetadataId == FileDetailsFields.ReparseType => new(ControlsMsg.ReparseTypeHelp,
            [(ReparseTypeName(ReparseLinks.SymbolicLinkTag), ControlsMsg.PointsToAnotherFileOrFolder),
             (ReparseTypeName(ReparseLinks.MountPointTag), ControlsMsg.OpensAnotherFolderInItsPlace),
             (ReparseTypeName(CloudTag), ControlsMsg.SyncAppSuppliesData),
             (ReparseTypeName(DeduplicationTag), ControlsMsg.DataKeptInChunkStore),
             (ReparseTypeName(ReparseLinks.AppExecutionAliasTag), ControlsMsg.RunsAppFromPackage),
             (FileDetailsFields.NoReparseType, ControlsMsg.NotReparsePoint)],
            [ControlsMsg.PointAtReparseType,
             detailsKey is { } key ? ControlsMsg.FileDetailsShowReparseDataWithKey(key) : ControlsMsg.FileDetailsShowReparseData]),
        ColumnField.Metadata when column.MetadataId is { } id && Known(id) is { } description => new(description, [], []),
        ColumnField.Attributes => new(null, windows
            ? [("R", ControlsMsg.AttributeReadOnly), ("H", ControlsMsg.AttributeHidden), ("S", ControlsMsg.AttributeSystem),
               ("A", ControlsMsg.AttributeArchive), ("C", ControlsMsg.AttributeCompressed), ("E", ControlsMsg.AttributeEncrypted),
               ("L", ControlsMsg.AttributeWindowsLink), ("P", ControlsMsg.AttributeReparsePoint(FileDetailsFields.ReparseTypeTitle)),
               ("O", ControlsMsg.AttributeOffline)]
            : [("R", ControlsMsg.AttributeReadOnly), ("H", ControlsMsg.AttributeHidden), ("L", ControlsMsg.AttributeSymbolicLink),
               ("O", ControlsMsg.AttributeOffline)], []),
        _ => null,
    };

    private const uint CloudTag = 0x9000001A, DeduplicationTag = 0x80000013;

    /// <summary>The words of the column's own cells.</summary>
    [DisplayText]
    private static string ReparseTypeName(uint tag) => ReparsePresentation.Describe(tag).Label;

    private static LocalizedText? Known(string fieldId) => fieldId switch
    {
        "version" => ControlsMsg.VersionColumnDescriptionText,
        "dimensions" => ControlsMsg.DimensionsColumnDescriptionText,
        "linkTarget" => ControlsMsg.LinkTargetColumnDescriptionText,
        "zone" => ControlsMsg.OriginColumnDescriptionText,
        "permissions" => ControlsMsg.PermissionsColumnDescriptionText,
        "owner" => OperatingSystem.IsWindows()
            ? ControlsMsg.WindowsOwnerColumnDescriptionText : ControlsMsg.UnixOwnerColumnDescriptionText,
        "group" => ControlsMsg.GroupColumnDescriptionText,
        "hidden" => ControlsMsg.HiddenDataColumnDescriptionText(OperatingSystem.IsWindows() ? HostSystem.Windows
            : OperatingSystem.IsMacOS() ? HostSystem.MacOS : HostSystem.Linux),
        FileDetailsFields.Allocated => ControlsMsg.AllocatedColumnDescriptionText,
        FileDetailsFields.HardLinks => ControlsMsg.HardLinksColumnDescriptionText,
        FileDetailsFields.ReparseType => ControlsMsg.ReparseTypeColumnDescriptionText,
        "verified" => ControlsMsg.VerifiedColumnDescriptionText,
        _ => null,
    };
}

/// <summary>
/// The user's column profiles (Alt+0–9), shared by all tabs and backed by settings. Until customized the built-in
/// profiles apply. A width of 0 in settings means "fill the remaining space"; filling columns share it as their kind
/// does (<see cref="ColumnChoice.FillShare"/>), so a profile comes back from settings as it was. Result sets and the
/// registry keep their dedicated layouts. Every profile keeps a Name column.
/// </summary>
public sealed class ColumnProfileSet
{
    public const int MaxProfiles = 10;
    private List<(string Name, ColumnSpec[] Columns)> _profiles;

    public ColumnProfileSet(IReadOnlyList<ColumnProfile>? saved)
    {
        _profiles = Parse(saved) ?? [.. ColumnProfiles.Defaults];
    }

    /// <summary>Raised on the UI thread after a width or profile change.</summary>
    public event Action? Changed;

    public int Count => _profiles.Count;

    public IReadOnlyList<(string Name, ColumnSpec[] Columns)> Profiles => _profiles;

    /// <summary>A profile's name as people see it.</summary>
    public LocalizedText NameOf(int profile) => DisplayName(_profiles[Math.Clamp(profile, 0, _profiles.Count - 1)]);

    /// <summary>
    /// The same for a profile that an editor holds. A built-in profile stays what it is when a column gets another width;
    /// with other columns it is the user's, and its name is shown as it is stored.
    /// </summary>
    public static LocalizedText DisplayName((string Name, ColumnSpec[] Columns) profile) => ColumnProfile.DisplayName(profile.Name, IsBuiltIn(profile));

    /// <summary>One of FileCat's own profiles, with the columns that it came with.</summary>
    public static bool IsBuiltIn((string Name, ColumnSpec[] Columns) profile) =>
        ColumnProfiles.Defaults.Any(builtIn => builtIn.Name == profile.Name && SameFields(builtIn.Columns, profile.Columns));

    /// <summary>True when the scheme has a dedicated layout that profiles do not change.</summary>
    public static bool HasFixedLayout(string scheme) => scheme is Schemes.ResultSet or Schemes.Registry or Schemes.Recovery or Schemes.HiddenData or Schemes.Journal or Schemes.RecycleBin;

    public ColumnSpec[] Get(int profile, string scheme)
    {
        if (scheme == Schemes.ResultSet) return ColumnProfiles.ResultSet;
        if (scheme == Schemes.Registry) return ColumnProfiles.Registry;
        if (scheme == Schemes.Recovery) return ColumnProfiles.Recovery;
        if (scheme == Schemes.HiddenData) return ColumnProfiles.HiddenData;
        if (scheme == Schemes.Journal) return ColumnProfiles.Journal;
        if (scheme == Schemes.RecycleBin) return ColumnProfiles.RecycleBin;
        return _profiles[Math.Clamp(profile, 0, _profiles.Count - 1)].Columns;
    }

    public static IReadOnlyList<ColumnChoice> Choices { get; } =
    [
        new("name", ControlsMsg.ColumnNameText, false, 0),
        new("ext", ControlsMsg.ColumnExtensionText, false, 56),
        new("size", ControlsMsg.ColumnSizeText, true, 86),
        new("modified", ControlsMsg.ColumnModifiedText, false, 128),
        new("created", ControlsMsg.ColumnCreatedText, false, 128),
        new("attr", ControlsMsg.ColumnAttributesText, false, 44),
        new("details", ControlsMsg.ColumnDetailsText, false, 180),
        .. BuiltInFields.All.Select(f => new ColumnChoice("meta:" + f.Id, f.Title, f.RightAlign,
            OperatingSystem.IsWindows() && f.Id == "owner" ? 160 : 110,
            f.Id == BuiltInFields.LinkTarget.Id ? ColumnProfiles.LinkTargetFillShare : ColumnProfiles.DefaultFillShare,
            ColumnDescriptions.For(f.Id))),
        .. FileDetailsFields.Create(new Core.Records.NoFileRecords(), OperatingSystem.IsWindows()).Select(f =>
            new ColumnChoice("meta:" + f.Id, f.Title, f.Id != FileDetailsFields.ReparseType,
                f.Id == FileDetailsFields.ReparseType ? 170 : 110, // "Junction or volume mount" fits
                ColumnProfiles.DefaultFillShare, ColumnDescriptions.For(f.Id))),
    ];

    /// <summary>Stores a column width chosen by dragging its border (never turns a fill column fixed).</summary>
    public void SetWidth(int profile, int column, double width)
    {
        if ((uint)profile >= (uint)_profiles.Count) return;
        var (name, columns) = _profiles[profile];
        if ((uint)column >= (uint)columns.Length || columns[column].Star) return;
        double stored = Math.Round(Math.Clamp(width, 24, 2000));
        if (columns[column].Width == stored) return; // the width it has: nothing changed
        var copy = (ColumnSpec[])columns.Clone();
        copy[column] = copy[column] with { Width = stored };
        _profiles[profile] = (name, copy);
        Changed?.Invoke();
    }

    /// <summary>Replaces all profiles (the Settings editor); keeps at least one and at most ten.</summary>
    public void Replace(IEnumerable<(string Name, ColumnSpec[] Columns)> profiles)
    {
        List<(string Name, ColumnSpec[] Columns)> list =
            [.. profiles.Where(p => p.Columns.Length > 0).Take(MaxProfiles).Select(p => (p.Name, EnsureName(p.Columns)))];
        if (list.Count == 0) list = [.. ColumnProfiles.Defaults];
        // A profile the edit left as it was keeps its own column list, so no list showing it is told its columns changed.
        for (int i = 0; i < list.Count; i++)
        {
            var next = list[i];
            var kept = i < _profiles.Count && SameColumns(_profiles[i].Columns, next.Columns) ? _profiles[i].Columns
                : _profiles.FirstOrDefault(p => p.Name == next.Name && SameColumns(p.Columns, next.Columns)).Columns;
            if (kept is not null) list[i] = (next.Name, kept);
        }
        // The same profiles again (Settings' OK with nothing edited, or an edit that came back to what was there):
        // nothing changed, so no list is told its columns did.
        if (list.Count == _profiles.Count &&
            list.Zip(_profiles).All(p => p.First.Name == p.Second.Name && ReferenceEquals(p.First.Columns, p.Second.Columns))) return;
        _profiles = list;
        Changed?.Invoke();
    }

    /// <summary>
    /// The columns an administrator session shows from copied profiles: the built-in columns and fields that read
    /// file-system metadata only. Columns that read file contents (version resources, image headers, the origin stream,
    /// verification) are not run with administrator rights as files are listed, and neither is any column not listed here.
    /// </summary>
    [Technical]
    public static readonly IReadOnlySet<string> ElevatedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "name", "ext", "size", "modified", "created", "attr",
        "meta:linkTarget", "meta:permissions", "meta:owner", "meta:group", "meta:hidden",
        "meta:" + FileDetailsFields.Allocated, "meta:" + FileDetailsFields.HardLinks,
        "meta:" + FileDetailsFields.ReparseType,
    };

    /// <summary>
    /// Copied profiles as an administrator session shows them: only <see cref="ElevatedKeys"/> columns, plus the titles of
    /// the columns it leaves in the user's own session.
    /// </summary>
    public static (List<ColumnProfile> Profiles, LocalizedText[] Withheld) ForElevatedSession(IReadOnlyList<ColumnProfile> profiles)
    {
        var withheld = new SortedDictionary<string, LocalizedText>(StringComparer.CurrentCultureIgnoreCase);
        var kept = profiles.Select(profile => new ColumnProfile
        {
            Name = profile.Name,
            Columns = [.. profile.Columns.Where(column =>
            {
                if (ElevatedKeys.Contains(column.Field)) return true;
                if (column.Visible)
                {
                    var title = Choices.FirstOrDefault(c => string.Equals(c.Key, column.Field, StringComparison.OrdinalIgnoreCase))?.TitleText ?? LocalizedText.Foreign(column.Field);
                    withheld.TryAdd(title.ToString(), title);
                }
                return false;
            })],
        }).ToList();
        return (kept, [.. withheld.Values]);
    }

    /// <summary>
    /// Replaces all profiles with saved or transferred ones, validated as saved settings are: unknown fields are dropped
    /// and every profile keeps a Name column. False, with nothing changed, when none of them is usable.
    /// </summary>
    public bool ReplaceFromSettings(IReadOnlyList<ColumnProfile> saved)
    {
        if (Parse(saved) is not { } parsed) return false;
        Replace(parsed);
        return true;
    }

    /// <summary>
    /// Whether two column lists are the same as profiles keep them: the same columns in the same order, at the same widths
    /// (a filling column's is its share of the space the fixed columns leave).
    /// </summary>
    public static bool SameColumns(IReadOnlyList<ColumnSpec> a, IReadOnlyList<ColumnSpec> b)
    {
        if (!SameFields(a, b)) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i].Width != b[i].Width) return false;
        return true;
    }

    /// <summary>Whether two column lists have the same columns in the same order, filling the space alike (widths aside).</summary>
    public static bool SameFields(IReadOnlyList<ColumnSpec> a, IReadOnlyList<ColumnSpec> b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i].Star != b[i].Star || KeyOf(a[i]) != KeyOf(b[i])) return false;
        return true;
    }

    public List<ColumnProfile> ToSettings() =>
        _profiles.Select(p => new ColumnProfile
        {
            Name = p.Name,
            Columns = p.Columns.Select(c => new ColumnSetting { Field = KeyOf(c), Width = c.Star ? 0 : c.Width, Visible = true }).ToList(),
        }).ToList();

    [return: Technical]
    public static string KeyOf(ColumnSpec c) => c.Field switch
    {
        ColumnField.Name => "name",
        ColumnField.Extension => "ext",
        ColumnField.Size => "size",
        ColumnField.Modified => "modified",
        ColumnField.Created => "created",
        ColumnField.Attributes => "attr",
        ColumnField.Details => "details",
        ColumnField.Metadata => "meta:" + c.MetadataId,
        _ => c.Field.ToString().ToLowerInvariant(),
    };

    /// <summary>A column for a settings key; width 0 fills the remaining space, with the column's share of it. Null for unknown keys.</summary>
    public static ColumnSpec? Create(string key, double width)
    {
        var choice = Choices.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));
        if (choice is null) return null;
        bool star = width <= 0;
        double w = star ? choice.FillShare : Math.Clamp(width, 24, 2000);
        var field = choice.Key switch
        {
            "name" => ColumnField.Name,
            "ext" => ColumnField.Extension,
            "size" => ColumnField.Size,
            "modified" => ColumnField.Modified,
            "created" => ColumnField.Created,
            "attr" => ColumnField.Attributes,
            "details" => ColumnField.Details,
            _ => ColumnField.Metadata,
        };
        var spec = new ColumnSpec(field, choice.TitleText, w, choice.RightAlign, star);
        return field == ColumnField.Metadata ? spec with { MetadataId = choice.Key["meta:".Length..] } : spec;
    }

    private static List<(string Name, ColumnSpec[] Columns)>? Parse(IReadOnlyList<ColumnProfile>? saved)
    {
        if (saved is null || saved.Count == 0) return null;
        var list = new List<(string, ColumnSpec[])>();
        foreach (var p in saved)
        {
            if (list.Count == MaxProfiles) break;
            var columns = p.Columns.Where(c => c.Visible).Select(c => Create(c.Field, c.Width)).OfType<ColumnSpec>().ToArray();
            if (columns.Length == 0) continue;
            // l10n: stored-form (the name of a profile in the settings)
            list.Add((string.IsNullOrWhiteSpace(p.Name) ? $"Profile {list.Count}" : p.Name.Trim(), EnsureName(columns)));
        }
        return list.Count > 0 ? list : null;
    }

    private static ColumnSpec[] EnsureName(ColumnSpec[] columns) =>
        columns.Any(c => c.Field == ColumnField.Name) ? columns : [Create("name", 0)!, .. columns];
}
