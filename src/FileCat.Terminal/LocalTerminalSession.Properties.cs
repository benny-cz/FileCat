using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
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
    private string? _propertiesProblem;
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
            _status = "Properties currently read local files and folders. This location is not local.";
            return;
        }
        // The visible selection, as F5 takes it unless F4 adds hidden marks (L-53): a mark the filter hides never stands in
        // for the focused item.
        int hiddenMarks = Active.Filter is null || Active.MarkedCount == 0 ? 0 : Active.GetMarkStats().HiddenByFilter;
        int visibleMarks = Active.MarkedCount - hiddenMarks;
        if (visibleMarks > 1)
        {
            _status = "Properties shows one item. Keep one mark, or clear marks with U and focus an item.";
            return;
        }

        IReadOnlyList<ItemRef> selection = visibleMarks == 1 ? Active.GetSelection(includeHiddenMarks: false)
            : Active.TryGetFocused(out var focused) && focused.Kind != EntryKind.Parent && Active.FocusedStoreIndex >= 0
                ? [Active.GetItemRef(Active.FocusedStoreIndex)] : [];
        if (selection.Count != 1 || selection[0].Kind == EntryKind.Parent)
        {
            _status = visibleMarks == 1 ? "Marked item is no longer available. Refresh this folder." :
                "Focus a file or folder to read its properties.";
            return;
        }
        _propertiesSource = selection[0];
        string name = selection[0].Name;

        _propertiesName = name;
        _propertiesPath = Path.Join(location.Path, name);
        _status = "";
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
        string? problem = null;
        try
        {
            if (OperatingSystem.IsWindows())
                windows = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                    ct => new WindowsFileRecords().ReadMetadata(path, ct), CancellationToken.None).ConfigureAwait(false);
            else snapshot = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive, _ =>
            {
                // Both observations are lstat/statx: the final symbolic link is never followed.
                UnixStat before = UnixFiles.Stat(path) ?? throw new IOException("Item missing or unreadable.");
                TerminalEntryFacts facts = TerminalEntryFacts.Read(path) ?? throw new IOException("Item missing or unreadable.");
                // .NET's Unix times describe a link's own entry. FileInfo also handles a broken link here.
                FileSystemInfo info = before.IsDirectory ? new DirectoryInfo(path) : new FileInfo(path);
                DateTime modified = info.LastWriteTimeUtc, accessed = info.LastAccessTimeUtc;
                // .NET's CreationTime on Linux is not the kernel's birth time.
                DateTime? created = OperatingSystem.IsMacOS() ? info.CreationTimeUtc : null;
                UnixStat after = UnixFiles.Stat(path) ?? throw new IOException("Item disappeared while reading.");
                if (before != after) throw new IOException("Item changed while reading. Press R to read it again.");
                return new PropertySnapshot(after, facts, modified, accessed, created);
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            problem = ex is IOException or UnauthorizedAccessException ? ex.Message : "Could not read item properties.";
        }
        _owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.Properties) || revision != _propertiesRevision || _propertiesPath != path) return;
            _properties = snapshot;
            _windowsProperties = windows;
            _propertiesProblem = problem ?? (snapshot is null && windows is null ? "Could not read item properties." : null);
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
            case "PageDown": _detailOffset += Math.Max(1, _height - 6); break;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - Math.Max(1, _height - 6)); break;
            case "Down": _detailOffset++; break;
            case "Up": _detailOffset = Math.Max(0, _detailOffset - 1); break;
        }
    }

    private void DrawProperties(TerminalFrame frame)
    {
        if (OperatingSystem.IsWindows()) { DrawWindowsProperties(frame); return; }
        frame.Put(0, 0, "=^.^=  PROPERTIES / LOCAL ENTRY", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "  /\\_/\\   " + TerminalText.NameEvidence(_propertiesName ?? ""), tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(string, FrameTone)>
        {
            ("Path  " + TerminalText.PathEvidence(_propertiesPath ?? ""), FrameTone.Default),
        };
        if (_properties is { } item)
        {
            UnixStat stat = item.Stat;
            details.Add(("Type  " + (item.Facts.Type switch
            {
                'd' => "directory", 'l' => "symbolic link", 'p' => "FIFO (named pipe)",
                's' => "socket", 'c' => "character device", 'b' => "block device", _ => "regular file",
            }), FrameTone.Target));
            if (item.Facts.LinkTarget is { } target)
                details.Add(("Link target  " + TerminalText.PathEvidence(target) + "  (not followed)", FrameTone.Warning));
            details.Add(($"Size  {stat.Size.ToString("N0", CultureInfo.InvariantCulture)} bytes", FrameTone.Default));
            details.Add(("Mode  " + item.Facts.ModeText + "  (" + UnixPermissions.Octal((UnixFileMode)stat.Mode) + ")", FrameTone.Default));
            details.Add(("Owner  " + TerminalText.Evidence(item.Facts.Owner) + $"  (uid {stat.Owner}, gid {stat.Group})", FrameTone.Default));
            details.Add(($"Identity  device {UnixDevice(stat.Device)}  inode {stat.Inode.ToString(CultureInfo.InvariantCulture)}",
                FrameTone.Muted));
            details.Add(($"Hard links  {stat.LinkCount.ToString("N0", CultureInfo.InvariantCulture)}", FrameTone.Default));
            details.Add(("Modified  " + PropertyTime(item.ModifiedUtc), FrameTone.Default));
            details.Add(("Accessed  " + PropertyTime(item.AccessedUtc), FrameTone.Default));
            if (PropertyChangeTime(stat) is { } changed)
                details.Add(("Metadata changed  " + PropertyTime(changed), FrameTone.Default));
            if (item.CreatedUtc is { } created)
                details.Add(("Created  " + PropertyTime(created), FrameTone.Default));
            details.Add((_width < 70 ? "Observed facts. R rechecks this path for changes."
                : "These are observed facts. R reads the path again if another program changes it.", FrameTone.Muted));
        }
        else details.Add((_propertiesProblem is { } error ? TerminalText.Evidence(error) : "Reading item metadata…",
            _propertiesProblem is null ? FrameTone.Muted : FrameTone.Warning));
        DrawDetails(frame, details, 3, _height - 2);
        frame.Put(_height - 2, 0, _status.Length > 0 ? StatusShown :
            OperatingSystem.IsMacOS()
                ? FitKeys(_width, "Mode writes on macOS await release qualification  ·  Links show their own entry.",
                    "macOS mode writes await qualification; links show own entry.")
                : _width < 70 ? "Links show their own entry; target is never opened."
                    : "Observed entry  ·  A link's own entry is shown, never its target.", limit: _width,
            tone: _status.Length > 0 ? FrameTone.Warning : FrameTone.Muted);
        frame.Put(_height - 1, 0, OperatingSystem.IsLinux()
            ? FitKeys(_width, "H Extra data   M Mode   L ACLs   R Read again   Up/Down Scroll   Esc Panels",
                "H Extra  M Mode  L ACL  R Again  Up/Dn Scroll  Esc Panels")
            : FitKeys(_width, "H Extra data   M Mode   L ACLs   R Read again   Up/Down Scroll   Esc Panels",
                "H Extra  M Mode  L ACL  R Again  Up/Dn Scroll  Esc Panels"), tone: FrameTone.Accent);
    }

    private void DrawWindowsProperties(TerminalFrame frame)
    {
        frame.Put(0, 0, "=^.^=  PROPERTIES / LOCAL ENTRY", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "  /\\_/\\   " + TerminalText.NameEvidence(_propertiesName ?? ""), tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(string, FrameTone)>
        {
            ("Path  " + TerminalText.PathEvidence(_propertiesPath ?? ""), FrameTone.Default),
        };
        if (_windowsProperties is { } report)
        {
            FileDetailsSnapshot item = report.Summary;
            string kind = item.ReparseTag.State == FactState.Known
                ? ReparsePresentation.Describe(item.ReparseTag.Value).Label : item.Kind switch
                {
                    FileObjectKind.Directory => "directory",
                    FileObjectKind.SymbolicLink => "symbolic link",
                    FileObjectKind.File => "regular file",
                    _ => item.Kind.ToString().ToLowerInvariant(),
                };
            details.Add(("Type  " + TerminalText.Evidence(kind), FrameTone.Target));
            details.Add(("Size  " + item.LogicalSize.Describe(PropertyBytes), FrameTone.Default));
            details.Add(("Allocated  " + item.Allocated.Describe(PropertyBytes), FrameTone.Default));
            details.Add(("File system  " + TerminalText.Evidence(item.FileSystem.Describe()), FrameTone.Default));
            details.Add(("Identity  " + TerminalText.Evidence(item.Identity.Describe(id =>
                "volume " + id.Device + "  file ID " + id.Object)), FrameTone.Muted));
            details.Add(("Hard links  " + item.LinkCount.Describe(), FrameTone.Default));
            details.Add(("Attributes  " + TerminalText.Evidence(item.Restrictions.Describe()), FrameTone.Default));
            if (item.ReparseTag.State == FactState.Known)
                details.Add(($"Reparse tag  0x{item.ReparseTag.Value:X8}", FrameTone.Warning));
            if (item.Target is { State: FactState.Known, Value: { } target })
                details.Add(("Stored link target  " + TerminalText.PathEvidence(target.SubstituteName) +
                    "  (not followed)", FrameTone.Warning));
            foreach (var (name, value) in report.Technical.Sections.SelectMany(section => section.Fields))
                if (name is "Created" or "Accessed" or "Modified" or "Changed")
                    details.Add((name + "  " + TerminalText.Evidence(value), FrameTone.Default));
            details.Add(("Observed  " + PropertyTime(item.ObservedAt.UtcDateTime), FrameTone.Muted));
            details.Add(("Observed through one metadata-only handle. R reads the path again if its name changes.",
                FrameTone.Muted));
        }
        else details.Add((_propertiesProblem is { } error ? TerminalText.Evidence(error) : "Reading item metadata…",
            _propertiesProblem is null ? FrameTone.Muted : FrameTone.Warning));
        DrawDetails(frame, details, 3, _height - 2);
        frame.Put(_height - 2, 0, _status.Length > 0 ? StatusShown :
            _width < 70 ? "Links show their own entry; target is never opened."
                : "Observed entry  ·  A link's own entry is shown, never its target.", limit: _width,
            tone: _status.Length > 0 ? FrameTone.Warning : FrameTone.Muted);
        frame.Put(_height - 1, 0, FitKeys(_width,
            "H Extra data   M Access rules   R Read again   Up/Down Scroll   Esc Panels",
            "H Extra  M ACL  R Again  Up/Dn Scroll  Esc Panels"), tone: FrameTone.Accent);
    }

    /// <summary>
    /// A device as the system's own tools write it, so it can be checked against them: Linux "8:48" (stat -c %Hd:%Ld,
    /// lsblk), macOS "1,17" and its st_dev (stat -f %Hd,%Ld and %d). The inode beside it is plain, for find -inum.
    /// </summary>
    private static string UnixDevice(ulong device) => OperatingSystem.IsMacOS()
        ? $"{(device >> 24) & 0xff},{device & 0xffffff} ({device})"
        : $"{device >> 32}:{device & 0xffffffff}";

    private static string PropertyTime(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);

    private static string PropertyBytes(long size) => $"{size.ToString("N0", CultureInfo.InvariantCulture)} bytes" +
        (size >= 1024 ? " (" + TerminalText.Bytes(size) + ")" : "");

    private static DateTime? PropertyChangeTime(UnixStat stat)
    {
        if (!stat.HasChangeTime || stat.ChangeNanoseconds is < 0 or >= 1_000_000_000) return null;
        try { return DateTime.UnixEpoch.AddSeconds(stat.ChangeSeconds).AddTicks(stat.ChangeNanoseconds / 100); }
        catch (ArgumentOutOfRangeException) { return null; }
    }
}
