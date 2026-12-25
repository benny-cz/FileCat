using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Records;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Platform.Windows;

namespace FileCat.Terminal;

/// <summary>Read-only facts for one local directory entry, obtained away from the terminal loop.</summary>
internal sealed partial class LocalTerminalSession
{
    private sealed record PropertySnapshot(UnixStat Stat, TerminalEntryFacts Facts,
        DateTime ModifiedUtc, DateTime AccessedUtc, DateTime? CreatedUtc);

    private string? _propertiesPath;
    private string? _propertiesName;
    private ItemRef? _propertiesSource;
    private LocalizedText? _propertiesProblem;
    private PropertySnapshot? _properties;
    private FileDetailsReport? _windowsProperties;
    private int _propertiesRevision;

    private void OpenProperties()
    {
        // A deleted item's properties are its evidence page, the same page Enter and F3 open by kind (the fifth review).
        if (Active.Location is { Scheme: Schemes.Recovery } && Active.TryGetFocused(out var deleted) && deleted.Tag is IDisplayDetails)
        {
            OpenRecoveryEvidence(deleted);
            return;
        }
        if (Active.Location is not { IsFileSystem: true } location || InArchive(Active))
        {
            _status = SessionMsg.PropertiesCurrentlyReadLocalFilesFoldersText;
            return;
        }
        // The visible selection, as F5 takes it unless F4 adds hidden marks (L-53): a mark the filter hides never stands in
        // for the focused item.
        int hiddenMarks = Active.Filter is null || Active.MarkedCount == 0 ? 0 : Active.GetMarkStats().HiddenByFilter;
        int visibleMarks = Active.MarkedCount - hiddenMarks;
        if (visibleMarks > 1)
        {
            _status = SessionMsg.PropertiesOneItemText(PanelKeyText(new KeyChord("U", KeyMods.None)));
            return;
        }

        IReadOnlyList<ItemRef> selection = visibleMarks == 1 ? Active.GetSelection(includeHiddenMarks: false)
            : Active.TryGetFocused(out var focused) && focused.Kind != EntryKind.Parent && Active.FocusedStoreIndex >= 0
                ? [Active.GetItemRef(Active.FocusedStoreIndex)] : [];
        if (selection.Count != 1 || selection[0].Kind == EntryKind.Parent)
        {
            _status = visibleMarks == 1 ? SessionMsg.MarkedItemGoneText : SessionMsg.FocusItemForPropertiesText;
            return;
        }
        _propertiesSource = selection[0];
        string name = selection[0].Name;

        _propertiesName = name;
        _propertiesPath = Path.Join(location.Path, name);
        _status = null;
        _detailOffset = 0;
        _page = Page.Properties;
        RefreshProperties();
    }

    private void RefreshProperties()
    {
        string? path = _propertiesPath;
        if (path is null) return;
        _properties = null;
        _windowsProperties = null;
        _propertiesProblem = null;
        int revision = ++_propertiesRevision;
        _ = ReadPropertiesAsync(path, revision);
    }

    private async Task ReadPropertiesAsync(string path, int revision)
    {
        PropertySnapshot? snapshot = null;
        FileDetailsReport? windows = null;
        LocalizedText? problem = null;
        try
        {
            if (OperatingSystem.IsWindows())
                windows = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                    ct => new WindowsFileRecords().ReadMetadata(path, ct), CancellationToken.None).ConfigureAwait(false);
            else snapshot = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive, _ =>
            {
                // Both observations are lstat/statx: the final symbolic link is never followed.
                UnixStat before = UnixFiles.Stat(path) ?? throw Fault.New<IOException>(SessionMsg.ItemMissingUnreadableText);
                TerminalEntryFacts facts = TerminalEntryFacts.Read(path) ?? throw Fault.New<IOException>(SessionMsg.ItemMissingUnreadableText);
                // .NET's Unix times describe a link's own entry. FileInfo also handles a broken link here.
                FileSystemInfo info = before.IsDirectory ? new DirectoryInfo(path) : new FileInfo(path);
                DateTime modified = info.LastWriteTimeUtc, accessed = info.LastAccessTimeUtc;
                // .NET's CreationTime on Linux is not the kernel's birth time.
                DateTime? created = OperatingSystem.IsMacOS() ? info.CreationTimeUtc : null;
                UnixStat after = UnixFiles.Stat(path) ?? throw Fault.New<IOException>(SessionMsg.ItemDisappearedWhileReadingText);
                if (before != after) throw Fault.New<IOException>(SessionMsg.ItemChangedWhileReadingPressRText());
                return new PropertySnapshot(after, facts, modified, accessed, created);
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            problem = ex is IOException or UnauthorizedAccessException ? ErrorText.ForPeople(ex) : SessionMsg.CouldNotReadItemPropertiesText;
        }
        _owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.Properties) || revision != _propertiesRevision || _propertiesPath != path) return;
            _properties = snapshot;
            _windowsProperties = windows;
            _propertiesProblem = problem ?? (snapshot is null && windows is null ? SessionMsg.CouldNotReadItemPropertiesText : null);
            Changed?.Invoke();
        });
    }

    private void PropertiesKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        switch (key.Key)
        {
            case "Escape": _propertiesRevision++; _page = Page.Panels; break;
            case "R": RefreshProperties(); break;
            case "H": OpenHiddenData(); break;
            case "M": if (OperatingSystem.IsWindows()) OpenWindowsPermissionInspection(); else OpenPermissionMode(); break;
            case "L": if (OperatingSystem.IsLinux()) OpenLinuxAcl(); else if (OperatingSystem.IsMacOS()) OpenDarwinAcl(); break;
            case "PageDown": _detailOffset += DetailStep(_height - 6); break;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - DetailStep(_height - 6)); break;
            case "Down": _detailOffset++; break;
            case "Up": _detailOffset = Math.Max(0, _detailOffset - 1); break;
        }
    }

    private void DrawProperties(TerminalFrame frame)
    {
        if (OperatingSystem.IsWindows()) { DrawWindowsProperties(frame); return; }
        frame.PutTitle(SessionMsg.PropertiesTitleText);
        frame.PutCat(1, TerminalEvidence.Name(_propertiesName ?? ""));
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(LocalizedText, FrameTone)>
        {
            (Fmt.Gap(SessionMsg.PathLabelText, TerminalEvidence.Path(_propertiesPath ?? "")), FrameTone.Default),
        };
        void Add(LocalizedText label, LocalizedText value, FrameTone tone = FrameTone.Default) => details.Add((Fmt.Gap(label, value), tone));
        if (_properties is { } item)
        {
            UnixStat stat = item.Stat;
            Add(SessionMsg.TypeLabelText, SessionMsg.EntryTypeText(item.Facts.Type switch
            {
                'd' => FileObjectKind.Directory, 'l' => FileObjectKind.SymbolicLink, 'p' => FileObjectKind.Fifo,
                's' => FileObjectKind.Socket, 'c' => FileObjectKind.CharacterDevice, 'b' => FileObjectKind.BlockDevice, _ => FileObjectKind.File,
            }), FrameTone.Target);
            if (item.Facts.LinkTarget is { } target)
                Add(SessionMsg.LinkTargetLabelText, SessionMsg.LinkNotFollowedText(TerminalEvidence.Path(target)), FrameTone.Warning);
            Add(SessionMsg.SizeLabelText, LocalizedText.Of(MessageArg.Size(stat.Size, SizeStyle.Exact)));
            Add(SessionMsg.ModeLabelText, SessionMsg.ModeAndOctalText(item.Facts.ModeText, UnixPermissions.Octal((UnixFileMode)stat.Mode)));
            Add(SessionMsg.OwnerLabelText, SessionMsg.OwnerAndIdsText(TerminalEvidence.OutsideText(item.Facts.Owner),
                stat.Owner.ToString("D", CultureInfo.InvariantCulture), stat.Group.ToString("D", CultureInfo.InvariantCulture)));
            Add(SessionMsg.IdentityLabelText, Fmt.Gap(SessionMsg.DeviceNumberText(UnixDevice(stat.Device)),
                SessionMsg.InodeNumberText(stat.Inode.ToString("D", CultureInfo.InvariantCulture))), FrameTone.Muted);
            Add(SessionMsg.HardLinksLabelText, LocalizedText.Of(MessageArg.Count((long)stat.LinkCount)));
            Add(SessionMsg.ModifiedLabelText, PropertyTime(item.ModifiedUtc));
            Add(SessionMsg.AccessedLabelText, PropertyTime(item.AccessedUtc));
            if (PropertyChangeTime(stat) is { } changed) Add(SessionMsg.MetadataChangedLabelText, PropertyTime(changed));
            if (item.CreatedUtc is { } created) Add(SessionMsg.CreatedLabelText, PropertyTime(created));
            details.Add((_width < 70 ? SessionMsg.FactsRereadShortText() : SessionMsg.FactsRereadText(), FrameTone.Muted));
        }
        else details.Add((_propertiesProblem is { } error ? TerminalText.Evidence(error) : SessionMsg.ReadingItemMetadataText,
            _propertiesProblem is null ? FrameTone.Muted : FrameTone.Warning));
        DrawDetails(frame, details, 3, _height - 2);
        if (StatusShown is { } status) frame.Put(_height - 2, 0, status, limit: _width, tone: FrameTone.Warning);
        else frame.Put(_height - 2, 0, OperatingSystem.IsMacOS()
                ? FitKeys(_width, [Fmt.Parts(SessionMsg.MacModeWritesWaitText, SessionMsg.LinksShowOwnEntryText), SessionMsg.MacModeWritesWaitShortText])
                : LinkEntryNote(), limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, FitKeys(_width, SessionMsg.UnixPropertiesKeys()), tone: FrameTone.Accent);
    }

    private void DrawWindowsProperties(TerminalFrame frame)
    {
        frame.PutTitle(SessionMsg.PropertiesTitleText);
        frame.PutCat(1, TerminalEvidence.Name(_propertiesName ?? ""));
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(LocalizedText, FrameTone)>
        {
            (Fmt.Gap(SessionMsg.PathLabelText, TerminalEvidence.Path(_propertiesPath ?? "")), FrameTone.Default),
        };
        void Add(LocalizedText label, LocalizedText value, FrameTone tone = FrameTone.Default) => details.Add((Fmt.Gap(label, value), tone));
        if (_windowsProperties is { } report)
        {
            FileDetailsSnapshot item = report.Summary;
            Add(SessionMsg.TypeLabelText, item.ReparseTag.State == FactState.Known
                ? TerminalText.Evidence(ReparsePresentation.Describe(item.ReparseTag.Value).Label) : SessionMsg.EntryTypeText(item.Kind), FrameTone.Target);
            Add(SessionMsg.SizeLabelText, item.LogicalSize.Describe(PropertyBytes));
            Add(SessionMsg.AllocatedLabelText, item.Allocated.Describe(PropertyBytes));
            Add(SessionMsg.FileSystemLabelText, item.FileSystem.Describe(name => TerminalEvidence.OutsideText(name)));
            Add(SessionMsg.IdentityLabelText, item.Identity.Describe(id =>
                Fmt.Gap(SessionMsg.VolumeNumberText(id.Device), SessionMsg.FileIdNumberText(id.Object))), FrameTone.Muted);
            Add(SessionMsg.HardLinksLabelText, item.LinkCount.Describe(count => LocalizedText.Of(MessageArg.Count(count))));
            Add(SessionMsg.AttributesLabelText, TerminalText.Evidence(item.Restrictions.Describe(text => text)));
            if (item.ReparseTag.State == FactState.Known)
                Add(SessionMsg.ReparseTagLabelText, TerminalText.Code("0x" + item.ReparseTag.Value.ToString("X8", CultureInfo.InvariantCulture)),
                    FrameTone.Warning);
            if (item.Target is { State: FactState.Known, Value: { } target })
                Add(SessionMsg.StoredLinkTargetLabelText,
                    SessionMsg.LinkNotFollowedText(TerminalEvidence.Path(target.SubstituteName)), FrameTone.Warning);
            foreach (var field in report.Technical.Sections.SelectMany(section => section.Fields))
                if (field.Key is FileDetailsReport.Keys.Created or FileDetailsReport.Keys.Accessed or FileDetailsReport.Keys.Modified or FileDetailsReport.Keys.Changed)
                    Add(field.Name, TerminalText.Evidence(field.Value));
            Add(SessionMsg.ObservedLabelText, PropertyTime(item.ObservedAt), FrameTone.Muted);
            details.Add((SessionMsg.FactsOfHandleRereadText(), FrameTone.Muted));
        }
        else details.Add((_propertiesProblem is { } error ? TerminalText.Evidence(error) : SessionMsg.ReadingItemMetadataText,
            _propertiesProblem is null ? FrameTone.Muted : FrameTone.Warning));
        DrawDetails(frame, details, 3, _height - 2);
        if (StatusShown is { } status) frame.Put(_height - 2, 0, status, limit: _width, tone: FrameTone.Warning);
        else frame.Put(_height - 2, 0, LinkEntryNote(), limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, FitKeys(_width,
            SessionMsg.WindowsPropertiesKeys()), tone: FrameTone.Accent);
    }

    /// <summary>
    /// A device as the system's own tools write it, so it can be checked against them: Linux "8:48" (stat -c %Hd:%Ld,
    /// lsblk), macOS "1,17" and its st_dev (stat -f %Hd,%Ld and %d). The inode beside it is plain, for find -inum.
    /// </summary>
    private static string UnixDevice(ulong device) => OperatingSystem.IsMacOS()
        ? $"{(device >> 24) & 0xff},{device & 0xffffff} ({device})"
        : $"{device >> 32}:{device & 0xffffffff}";

    /// <summary>A time in the computer's own time zone, with that zone's offset beside it.</summary>
    private static LocalizedText PropertyTime(DateTimeOffset time)
    {
        var local = time.ToLocalTime();
        return SessionMsg.TimeAndOffsetText(local.DateTime, local.ToString("zzz", CultureInfo.InvariantCulture));
    }

    private static LocalizedText PropertyBytes(long size) =>
        size >= 1024 ? SessionMsg.ExactAndShortSizeText(size, size) : LocalizedText.Of(MessageArg.Size(size, SizeStyle.Exact));

    /// <summary>The page shows a link itself, never where it leads.</summary>
    private LocalizedText LinkEntryNote() => _width < 70 ? SessionMsg.LinksShowOwnEntryShortText
        : Fmt.Parts(SessionMsg.ObservedEntryText, SessionMsg.LinkEntryNotTargetText);

    private static DateTime? PropertyChangeTime(UnixStat stat)
    {
        if (!stat.HasChangeTime || stat.ChangeNanoseconds is < 0 or >= 1_000_000_000) return null;
        try { return DateTime.UnixEpoch.AddSeconds(stat.ChangeSeconds).AddTicks(stat.ChangeNanoseconds / 100); }
        catch (ArgumentOutOfRangeException) { return null; }
    }
}
