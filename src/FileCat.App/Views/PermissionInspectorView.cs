using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.State;

namespace FileCat.App.Views;

/// <summary>Where the inspector offers an action: in the section showing what the action changes.</summary>
internal enum PermissionInspectorArea { Summary, Ownership, Mode, Flags, Access, Defaults, Inheritance, Auditing, Server }

/// <summary>An action offered in one of the inspector's sections. Choosing it ends the dialog with <see cref="Result"/>.</summary>
/// <param name="IsAvailable">Whether it acts on the subject at this index: cheap and side-effect free, asked again while the
/// dialog is open.</param>
internal sealed record PermissionInspectorAction([DisplayText] string Text, [Technical] string Result, PermissionInspectorArea Area,
    Func<int, bool> IsAvailable)
{
    internal LocalizedText? HelpText { get; init; }
}

/// <summary>
/// The permissions inspector: what the item is, then its ownership, mode, flags, access rules, inheritance and auditing,
/// each in its own section with the actions that change it. Rules are tables with plain-language columns (Explorer's names
/// for rights and scopes) and the exact entry beside the chosen rule; account names are looked up as the dialog opens.
/// </summary>
internal sealed class PermissionInspectorView : StackPanel
{
    // Names looked up when the dialog opens. The resolver queues 25 requests at most and serves two at once (plan §4).
    private const int NameLookupLimit = 24, NameLookupsAtOnce = 6;

    // The protocol, and its request that reads an item's own facts without following a link.
    [Technical] private const string SftpRequest = "SFTP LSTAT";

    private static readonly LocalizedText[] RuleColumns = [PermissionsUiMsg.TypeColumnText, PermissionsUiMsg.AccountColumnText,
        PermissionsUiMsg.AccessColumnText, PermissionsUiMsg.ReachColumnText, PermissionsUiMsg.SourceColumnText];
    private static readonly TableShape EntryShape = new(RuleColumns,
        [0.9, 2.2, 1.5, 2.4, 1.0], [3.5, 6, 6, 7.5, 4.5], SourceColumn: 4);
    private static readonly TableShape AuditShape = new(RuleColumns,
        [1.6, 2.0, 1.4, 2.2, 1.0], [7, 6, 6, 7.5, 4.5], SourceColumn: 4);
    private static readonly TableShape PosixShape = new([PermissionsUiMsg.EntryColumnText, PermissionsUiMsg.AccountColumnText,
            PermissionsUiMsg.RightsColumnText, PermissionsUiMsg.EffectiveColumnText],
        [1.6, 2.6, 0.9, 0.9], [7, 7, 3.5, 4.5], SourceColumn: -1);

    private readonly StackPanel _subject = new() { Spacing = 12 };
    private readonly Func<string, Task>? _copy;
    private readonly LocalizedText?[]? _editRefusals;
    private readonly PermissionPrincipalNames? _principalNames;
    private readonly IReadOnlyList<PermissionInspectorAction> _actions;
    private readonly DialogCloser? _closer;
    private readonly LocalizedText? _notice;
    private readonly List<(Button Button, PermissionInspectorAction Action)> _actionButtons = [];
    private readonly HashSet<PermissionInspectorAction> _placed = [];
    private readonly Dictionary<Principal, PrincipalName> _names = [];
    private readonly List<Action> _nameListeners = [];
    private readonly List<Principal> _wanted = [];
    private PermissionAuthority? _authority;
    private DispatcherTimer? _requery;
    private CancellationTokenSource? _lookup;
    private CancellationTokenSource? _nameLookups;
    private bool _attached;

    /// <param name="actions">Actions offered in the sections they change; they end the dialog through <paramref name="closer"/>.</param>
    /// <param name="notice">A note shown under the summary for every subject (an administrator window's read-only view).</param>
    internal PermissionInspectorView((string Name, PermissionSnapshot Snapshot)[] subjects, Func<string, Task>? copy,
        LocalizedText?[]? editRefusals = null, PermissionPrincipalNames? principalNames = null,
        IReadOnlyList<PermissionInspectorAction>? actions = null, DialogCloser? closer = null, LocalizedText? notice = null)
    {
        _copy = copy;
        _editRefusals = editRefusals;
        _principalNames = principalNames;
        _actions = actions ?? [];
        _closer = closer;
        _notice = notice;
        Spacing = 12;
        if (subjects.Length > 1)
        {
            Children.Add(Label(PermissionsMsg.SelectedObjectsText(subjects.Length)));
            var target = new ComboBox { ItemsSource = subjects.Select(item => Formatters.SafeName(item.Name)).ToArray(), SelectedIndex = 0 };
            AutomationProperties.SetName(target, PermissionsUiMsg.SubjectBox);
            target.SelectionChanged += (_, _) =>
            {
                if (target.SelectedIndex < 0) return;
                SelectedSubject = target.SelectedIndex;
                Render(subjects[SelectedSubject].Snapshot);
            };
            Children.Add(target);
        }
        Children.Add(_subject);
        Render(subjects[0].Snapshot);
    }

    internal int SelectedSubject { get; private set; }

    /// <summary>
    /// Why the selected subject could not be read (its binding problem, as the note shows it), or null once it was read.
    /// The note is visual only, so the dialog's Close button speaks it too: Orca read just the dialog's title and "Close
    /// button" (R2-22, Ubuntu 26.04 ARM64, 20 December 2026).
    /// </summary>
    internal LocalizedText? Unreadable { get; private set; }

    /// <summary>Raised when <see cref="Unreadable"/> changes with the selected subject.</summary>
    internal event Action? UnreadableChanged;

    /// <summary>The inspector dialog's Close button; while the selected subject could not be read, it also says why.</summary>
    internal DialogButton CloseButton()
    {
        DialogButtonSnapshot Text() => new(DialogContractsMsg.Close,
            HelpText: Unreadable is { } reason ? Fmt.Sentences(PermissionsUiMsg.NotReadText, reason) : null);
        var presentation = new DialogButtonPresentation(Text());
        UnreadableChanged += () => presentation.Update(Text());
        return new(DialogContractsMsg.Close, "close", IsDefault: true, IsCancel: true) { Presentation = presentation };
    }

    private void SetUnreadable(LocalizedText? reason)
    {
        if (reason == Unreadable) return;
        Unreadable = reason;
        UnreadableChanged?.Invoke();
    }

    /// <summary>One rule of a shown ACL: its cells in plain language and its exact entry.</summary>
    internal sealed class AclRow
    {
        /// <summary>The row's cells; the account column shows the account's name (see <see cref="Principal"/>).</summary>
        internal required LocalizedText[] Cells { get; init; }
        internal Principal? Principal { get; init; }
        /// <summary>What the account column says for a row without a principal (a POSIX mask, Others).</summary>
        internal LocalizedText AccountFallback { get; init; } = LocalizedText.Empty;
        /// <summary>The entry's exact form: type, ID, mask or rights and flags.</summary>
        internal required LocalizedText Exact { get; init; }
        /// <summary>The row in one line of plain language, for the chosen rule's details.</summary>
        internal required LocalizedText Summary { get; init; }
        internal IReadOnlyList<LocalizedText> Rights { get; init; } = [];
        internal bool Deny { get; init; }
        internal bool Inherited { get; init; }
        internal Action? Refresh { get; set; }
    }

    private sealed record TableShape(LocalizedText[] Columns, double[] Weights, double[] MinimumEms, int SourceColumn);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        UpdateRequery();
        StartNameLookups();
    }

    // The section actions show whether they would act, as the dialog's own buttons do (re-asked every 200 ms).
    private void UpdateRequery()
    {
        RequeryActions();
        if (!_attached || _actionButtons.Count == 0)
        {
            _requery?.Stop();
            return;
        }
        if (_requery is null)
        {
            _requery = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _requery.Tick += OnRequery;
        }
        _requery.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        _lookup?.Cancel();
        _nameLookups?.Cancel();
        _requery?.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnRequery(object? sender, EventArgs e) => RequeryActions();

    private void RequeryActions()
    {
        foreach (var (button, action) in _actionButtons) button.IsEnabled = action.IsAvailable(SelectedSubject);
    }

    private void Render(PermissionSnapshot snapshot)
    {
        _lookup?.Cancel();
        _nameLookups?.Cancel();
        _subject.Children.Clear();
        _actionButtons.Clear();
        _placed.Clear();
        _nameListeners.Clear();
        _wanted.Clear();
        _authority = snapshot.Subject.Authority;
        RenderSubject(snapshot);
        AddRemainingActions();
        UpdateRequery();
        if (_attached) StartNameLookups();
    }

    private void RenderSubject(PermissionSnapshot snapshot)
    {
        var kind = snapshot.Binding?.Identity.Kind ?? snapshot.Subject.Kind;
        bool directory = kind is PermissionObjectKind.Directory or PermissionObjectKind.VolumeRoot;
        _subject.Children.Add(Summary(snapshot));
        // The window-wide note (an administrator window's read-only view) holds even when this item could not be read.
        if (_notice is not null) _subject.Children.Add(Note([_notice], warning: false));
        if (snapshot.BindingProblem is { } problem)
        {
            var lines = new List<LocalizedText> { problem };
            if (snapshot.Subject.LastMountObservation is { } observedAt)
                lines.Add(snapshot.Subject.Authority.Kind == PermissionAuthorityKind.MountedServer
                    ? PermissionsUiMsg.LastSeenByClientText(observedAt.ToLocalTime().DateTime)
                    : PermissionsUiMsg.LastSeenByFileSystemText(observedAt.ToLocalTime().DateTime));
            _subject.Children.Add(Note(lines, warning: true));
            SetUnreadable(Fmt.Sentences([.. lines]));
            return;
        }
        SetUnreadable(null);
        if (snapshot.Ftp is { } ftp)
        {
            _subject.Children.Add(FtpSection(snapshot, ftp));
            return;
        }
        if (snapshot.Sftp is { } sftp)
        {
            _subject.Children.Add(SftpSection(snapshot, sftp));
            return;
        }
        if (snapshot.Mount is { } mount) _subject.Children.Add(MountNote(snapshot, mount));
        else if (_editRefusals is null && snapshot.Binding?.ReadOnly == true) _subject.Children.Add(Note([PermissionsUiMsg.VolumeReadOnlyText], warning: false));
        else if (_editRefusals?[SelectedSubject] is { } refusal) _subject.Children.Add(Note([refusal], warning: false));
        if (snapshot.Model == PermissionModel.DarwinAcl && snapshot.Flags.Value is { } darwinFlags &&
            (darwinFlags.Bits & MacMaterializationPolicy.DatalessFlag) != 0)
            _subject.Children.Add(Note([PermissionsUiMsg.DatalessItemText], warning: false));
        // The ways to read more (authorization, an administrator window) sit with what this read could not show: under the
        // unread audit rules, or in a note at the top when part of the item itself is unreadable.
        bool denied = snapshot.Owner.Status == PermissionReadStatus.Denied || snapshot.Group.Status == PermissionReadStatus.Denied ||
            snapshot.Access.Status == PermissionReadStatus.Denied || snapshot.Defaults.Status == PermissionReadStatus.Denied;
        bool auditShown = snapshot.Model == PermissionModel.WindowsDescriptor && snapshot.Audit.Status != PermissionReadStatus.Unloaded;
        if ((denied || !auditShown) && AuthorizationNote(snapshot, denied) is { } authorization) _subject.Children.Add(authorization);
        _subject.Children.Add(OwnershipSection(snapshot));
        if (snapshot.Mode.Value is ushort mode) _subject.Children.Add(ModeSection(snapshot, mode));
        if (FlagsSection(snapshot) is { } flags) _subject.Children.Add(flags);
        _subject.Children.Add(AclSection(PermissionsUiMsg.AccessNow, snapshot.Access, snapshot, directory, PermissionInspectorArea.Access));
        if (snapshot.Binding?.Identity.Kind is PermissionObjectKind.Directory or PermissionObjectKind.VolumeRoot && snapshot.Model == PermissionModel.PosixAcl)
            _subject.Children.Add(AclSection(PermissionsUiMsg.DefaultsForChildren, snapshot.Defaults, snapshot, directory, PermissionInspectorArea.Defaults));
        if (snapshot.Inheritance.Value is { } control) _subject.Children.Add(InheritanceSection(snapshot, control, kind, directory));
        if (snapshot.Model == PermissionModel.WindowsDescriptor && snapshot.Audit.Status != PermissionReadStatus.Unloaded)
            _subject.Children.Add(AclSection(PermissionsUiMsg.Auditing, snapshot.Audit, snapshot, directory, PermissionInspectorArea.Auditing));
    }

    // ---- Summary and notes ----

    private Control Summary(PermissionSnapshot snapshot)
    {
        var lines = new StackPanel { Spacing = 2 };
        lines.Children.Add(new TextBlock
        {
            Text = Formatters.SafeName(snapshot.Subject.DisplayPath), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap
        });
        if (snapshot.Binding is { } binding)
        {
            lines.Children.Add(Muted(Fmt.Parts(PermissionsUiMsg.ObjectKindText(binding.Identity.Kind),
                LocalizedText.Of(MessageArg.Code(binding.FileSystem)), PermissionsUiMsg.PermissionModelNameText(snapshot.Model))));
            if (snapshot.Mount is null) lines.Children.Add(Small(Muted(PermissionsUiMsg.AuthorityText(binding.Identity.Authority.Id))));
        }
        var times = Fmt.Parts(
            snapshot.Times?.Value?.Modified is { } modified ? PermissionsUiMsg.ModifiedAtText(modified.ToLocalTime().DateTime) : null,
            snapshot.Times?.Value?.Created is { } created ? PermissionsUiMsg.CreatedAtText(created.ToLocalTime().DateTime) : null);
        if (!times.IsEmpty) lines.Children.Add(Small(Muted(times)));
        if (_editRefusals is null && _notice is null && snapshot.Mount is null && snapshot.BindingProblem is null && snapshot.Binding?.ReadOnly != true)
            lines.Children.Add(Small(Muted(PermissionsUiMsg.OnlyObservedText)));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        grid.Children.Add(lines);
        if (_copy is not null)
        {
            var copy = CopyButton(PermissionsUiMsg.CopyPath, snapshot.Subject.DisplayPath);
            copy.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(copy, 1);
            grid.Children.Add(copy);
        }
        return new Border { Classes = { "permissionSummary" }, Child = grid };
    }

    private static Border Note(IEnumerable<LocalizedText> lines, bool warning, Control? trailing = null)
    {
        var stack = new StackPanel { Spacing = 3 };
        foreach (var line in lines) stack.Children.Add(Label(line));
        if (trailing is not null) stack.Children.Add(trailing);
        var note = new Border { Classes = { "permissionNote" }, Child = stack };
        if (warning) note.Classes.Add("warning");
        return note;
    }

    private static Control MountNote(PermissionSnapshot snapshot, PermissionMountObservation mount)
    {
        var lines = new List<LocalizedText> { PermissionsUiMsg.MountPermissionsText(mount.Presentation) };
        if (mount.Source is { } source) lines.Add(PermissionsUiMsg.MountSourceText(PathValue.Shown(source)));
        if (mount.Root != "/") lines.Add(PermissionsUiMsg.MountRootText(PathValue.Shown(mount.Root)));
        if (mount.Protocol is { } protocol) lines.Add(protocol);
        if (mount.ClientPolicy is { } policyNote) lines.Add(policyNote);
        if (mount.IsServerProjection)
            lines.Add(PermissionsUiMsg.ReadFromClientText(snapshot.Mode.ObservedAt.ToLocalTime().DateTime));
        if (snapshot.Binding?.ReadOnly == true) lines.Add(PermissionsUiMsg.MountReadOnlyText);
        lines.Add(mount.ChangeRefusal);
        var note = Note(lines, warning: false);
        if (note.Child is StackPanel stack && stack.Children.Count > 0 && stack.Children[0] is TextBlock first) first.FontWeight = FontWeight.SemiBold;
        return note;
    }

    // "Inspect with authorization…": what it adds, with the button.
    private Control? AuthorizationNote(PermissionSnapshot snapshot, bool denied)
    {
        var buttons = ActionButtons(PermissionInspectorArea.Summary);
        if (buttons is null) return null;
        var text = denied ? PermissionsUiMsg.PartUnreadableText
            : snapshot.Model == PermissionModel.WindowsDescriptor ? PermissionsUiMsg.AuditNeedsAdministratorText
                : PermissionsUiMsg.AuthorizedReadsMoreText;
        return Note([text], warning: denied, buttons);
    }

    // ---- Ownership, mode and flags ----

    private Control OwnershipSection(PermissionSnapshot snapshot)
    {
        bool projectsOwnership = snapshot.Mount is not null || snapshot.VolumePolicy.Value is { HonorsOwnership: false };
        var section = Section(PermissionsUiMsg.Ownership, out var content);
        if (snapshot.VolumePolicy.Value is { } policy)
            content.Children.Add(Muted(policy.HonorsOwnership ? PermissionsUiMsg.HonorsOwnership : PermissionsUiMsg.IgnoresOwnership));
        // Label, name and copy button in columns, or flowing onto lines in a narrow dialog.
        var rows = new StackPanel { Spacing = 8 };
        rows.Children.Add(projectsOwnership
            ? PrincipalRow(PermissionsUiMsg.PresentedOwner, PermissionsUiMsg.CopyPresentedOwnerId, snapshot.Owner)
            : PrincipalRow(PermissionsUiMsg.OwnerOfItem, PermissionsUiMsg.CopyOwnerId, snapshot.Owner));
        rows.Children.Add(projectsOwnership
            ? PrincipalRow(PermissionsUiMsg.PresentedPrimaryGroup, PermissionsUiMsg.CopyPresentedPrimaryGroupId, snapshot.Group)
            : PrincipalRow(PermissionsUiMsg.PrimaryGroup, PermissionsUiMsg.CopyPrimaryGroupId, snapshot.Group));
        content.Children.Add(rows);
        AddActions(content, PermissionInspectorArea.Ownership);
        return section;
    }

    private Control PrincipalRow(string label, string copyText, PermissionObservation<Principal> principal)
    {
        var row = new PermissionTablePanel([0.8, 3.2, 1.8], [6, 10, 13]);
        row.Children.Add(Muted(label));
        if (principal.Value is not { } value)
        {
            row.Children.Add(Label(ObservationText(principal.Status, principal.Reason)));
            row.Children.Add(new TextBlock());
            return row;
        }
        var title = new TextBlock { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var subtitle = Small(Muted(""));
        void Show()
        {
            title.Text = PrincipalTitle(value);
            ShowOrHide(subtitle, PrincipalSubtitle(value));
        }
        Show();
        _nameListeners.Add(Show);
        Want(value);
        row.Children.Add(new StackPanel { Spacing = 1, Children = { title, subtitle } });
        if (_copy is null)
        {
            row.Children.Add(new TextBlock());
            return row;
        }
        var copy = CopyButton(copyText, value.Id);
        copy.ContentTemplate = DialogLayout.WrappingText;
        copy.HorizontalAlignment = HorizontalAlignment.Right;
        copy.VerticalAlignment = VerticalAlignment.Top;
        row.Children.Add(copy);
        return row;
    }

    private Control ModeSection(PermissionSnapshot snapshot, ushort mode)
    {
        var bits = (UnixFileMode)mode;
        var section = Section(snapshot.Mount is null ? PermissionsUiMsg.ModeHeading(UnixPermissions.Octal(bits), UnixPermissions.Format(bits))
            : PermissionsUiMsg.PresentedModeHeading(UnixPermissions.Octal(bits), UnixPermissions.Format(bits)), out var content);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12, RowSpacing = 2 };
        AddFact(grid, PermissionsUiMsg.OwnerClass, PermissionPresentation.UnixClassRights(mode, 6));
        AddFact(grid, PermissionsUiMsg.GroupClass, PermissionPresentation.UnixClassRights(mode, 3));
        AddFact(grid, PermissionsUiMsg.OthersClass, PermissionPresentation.UnixClassRights(mode, 0));
        if (PermissionPresentation.UnixSpecialBits(mode) is { Count: > 0 } special)
            AddFact(grid, PermissionsUiMsg.SpecialBits, Fmt.List(special, ListKind.Plain));
        content.Children.Add(grid);
        AddActions(content, PermissionInspectorArea.Mode);
        return section;
    }

    private Control? FlagsSection(PermissionSnapshot snapshot)
    {
        var set = new List<LocalizedText>();
        var details = new List<LocalizedText>();
        if (snapshot.Model == PermissionModel.DarwinAcl && snapshot.Flags.Value is { } flags)
        {
            if ((flags.Bits & DarwinPermissionService.UserLocked) != 0) set.Add(PermissionsUiMsg.FlagFinderLockedText);
            if ((flags.Bits & DarwinPermissionService.UserAppendOnly) != 0) set.Add(PermissionsUiMsg.FlagUserAppendOnlyText);
            if ((flags.Bits & DarwinPermissionService.SystemImmutable) != 0) set.Add(PermissionsUiMsg.FlagSystemImmutableText);
            if ((flags.Bits & DarwinPermissionService.SystemAppendOnly) != 0) set.Add(PermissionsUiMsg.FlagSystemAppendOnlyText);
            if ((flags.Bits & 0x8000) != 0) set.Add(PermissionsUiMsg.FlagFinderHiddenText);
            details.Add(PermissionsUiMsg.BsdFlagsText(PermissionPresentation.Hex(flags.Bits, 8)));
        }
        else if (snapshot.Model is PermissionModel.PosixAcl or PermissionModel.UnixMode && snapshot.Flags.Status != PermissionReadStatus.Unloaded)
        {
            if (snapshot.Flags.Value is { } inode)
            {
                if ((inode.Bits & LinuxPermissionService.ImmutableInode) != 0) set.Add(PermissionsUiMsg.FlagImmutableText);
                if ((inode.Bits & LinuxPermissionService.AppendOnlyInode) != 0) set.Add(PermissionsUiMsg.FlagAppendOnlyText);
                if (inode.KnownBits == uint.MaxValue) details.Add(PermissionsUiMsg.InodeFlagsText(PermissionPresentation.Hex(inode.Bits, 8)));
            }
            if (snapshot.Flags.Reason is { } reason) details.Add(reason);
        }
        bool offered = _actions.Any(action => action.Area == PermissionInspectorArea.Flags);
        if (set.Count == 0 && details.Count == 0 && !offered) return null;
        var section = Section(PermissionsUiMsg.FileFlags, out var content);
        // "None set" only from a read that succeeded; otherwise the reason below says why nothing is known.
        if (set.Count == 0 && snapshot.Flags.Value is not null) content.Children.Add(Label(PermissionsUiMsg.NoFlags));
        else if (set.Count > 0)
        {
            var chosen = new WrapPanel { ItemSpacing = 12, LineSpacing = 2 };
            foreach (var flag in set) chosen.Children.Add(new TextBlock { Text = flag, FontWeight = FontWeight.SemiBold });
            content.Children.Add(chosen);
        }
        foreach (var detail in details) content.Children.Add(Small(Muted(detail)));
        AddActions(content, PermissionInspectorArea.Flags);
        return section;
    }

    // ---- ACL tables ----

    private Control AclSection(string title, PermissionObservation<PermissionAclValue> observation, PermissionSnapshot snapshot, bool directory,
        PermissionInspectorArea area)
    {
        var acl = observation.Value?.Acl;
        var (shape, rows) = acl switch
        {
            WindowsDacl { Form: WindowsDaclForm.Entries, Entries.IsEmpty: false } windows =>
                (EntryShape, windows.Entries.Select(entry => WindowsRow(entry, directory)).ToList()),
            WindowsSacl { Present: true, Revision: not null, Entries.IsEmpty: false } audit =>
                (AuditShape, audit.Entries.Select(entry => AuditRow(entry, directory)).ToList()),
            PosixAcl { Entries.IsEmpty: false } posix => (PosixShape, PosixRows(posix, snapshot)),
            DarwinAcl { Entries.IsEmpty: false } darwin => (EntryShape, darwin.Entries.Select(entry => DarwinRow(entry, directory)).ToList()),
            _ => ((TableShape?)null, new List<AclRow>())
        };
        var section = Section(title, out var content,
            shape is null ? null : acl is PosixAcl ? PermissionsUiMsg.EntryCount(rows.Count) : PermissionsUiMsg.RuleCount(rows.Count));
        if (acl is DarwinAcl darwinAcl)
            content.Children.Add(Small(Muted(PermissionsUiMsg.ExtendedAclFlags(PermissionPresentation.Hex(darwinAcl.Flags, 8)))));
        if (acl is WindowsSacl { Present: true } sacl)
            content.Children.Add(Small(Muted(PermissionsUiMsg.SystemAclFlags(PermissionPresentation.Hex(sacl.Control.Flags, 4)))));
        if (shape is null)
        {
            var (text, warning) = acl switch
            {
                WindowsDacl { Form: WindowsDaclForm.Null } => (PermissionsUiMsg.NullDaclText, true),
                WindowsDacl { Form: WindowsDaclForm.Absent } => (PermissionsUiMsg.AbsentDaclText, true),
                WindowsDacl => (PermissionsUiMsg.EmptyDaclText, false),
                WindowsSacl { Present: false } => (PermissionsUiMsg.AbsentSaclText, false),
                WindowsSacl { Revision: null } => (PermissionsUiMsg.NullSaclText, false),
                WindowsSacl => (PermissionsUiMsg.EmptySaclText, false),
                DarwinAcl => (PermissionsUiMsg.EmptyExtendedAclText, false),
                PosixAcl => (PermissionsUiMsg.NoAclEntriesText, false),
                OpaquePermissionAcl => (PermissionsUiMsg.UnknownAclFormatText, false),
                _ => (ObservationText(observation.Status, observation.Reason), false)
            };
            var line = Label(text);
            if (warning) line.Classes.Add("warning");
            content.Children.Add(line);
            AddSectionActions(content, area);
        }
        else
        {
            // Above a table, the section's actions stay in view, ahead of a long list and the chosen rule's details.
            AddSectionActions(content, area);
            content.Children.Add(Table(title, shape, rows, snapshot.Subject.Authority));
        }
        return section;
    }

    // Every row of these bounded ACL lists exists, so a screen reader hears the true count and each row's position. A
    // virtualizing panel exposes only the rows in view: Orca said "List with 2 items" for a five-entry ACL.
    internal static FuncTemplate<Panel?> AllRows() => new(() => new StackPanel());

    private Control Table(string name, TableShape shape, List<AclRow> rows, PermissionAuthority authority, bool details = true)
    {
        var table = new StackPanel { Spacing = 4 };
        // The heading row sits where the rows' cells do: past the list's frame, a row's frame and its padding.
        var heading = new PermissionTablePanel(shape.Weights, shape.MinimumEms, heading: true) { Margin = new Thickness(10, 0, 10, 0) };
        foreach (var column in shape.Columns)
            heading.Children.Add(new TextBlock
            {
                Text = column, Classes = { "muted", "small" }, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis
            });
        table.Children.Add(heading);
        var list = new CountedListBox
        {
            ItemsSource = rows, MaxHeight = 300, ItemsPanel = AllRows(),
            ItemTemplate = new FuncDataTemplate<AclRow>((row, _) => row is null ? new TextBlock() : RowView(row, shape)),
        };
        list.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(TemplatedControl.PaddingProperty, new Thickness(8, 4)),
                new Setter(Layoutable.MinHeightProperty, 0d),
            }
        });
        AutomationProperties.SetName(list, name);
        // Each rule is announced as one sentence; a name looked up later is spoken from then on.
        list.ContainerPrepared += (_, e) =>
        {
            if (e.Index >= 0 && e.Index < rows.Count) AutomationProperties.SetName(e.Container, Spoken(rows[e.Index], shape));
        };
        _nameListeners.Add(() =>
        {
            foreach (var row in rows) row.Refresh?.Invoke();
            for (int index = 0; index < rows.Count; index++)
                if (list.ContainerFromIndex(index) is { } container) AutomationProperties.SetName(container, Spoken(rows[index], shape));
        });
        foreach (var row in rows)
            if (row.Principal is { } principal) Want(principal);
        table.Children.Add(list);
        if (details)
        {
            table.Children.Add(Details(list, authority));
            list.SelectedIndex = 0;
        }
        return table;
    }

    private Control RowView(AclRow row, TableShape shape)
    {
        var panel = new PermissionTablePanel(shape.Weights, shape.MinimumEms);
        for (int column = 0; column < row.Cells.Length; column++)
        {
            var cell = new TextBlock
            {
                Text = column == 1 ? AccountText(row) : row.Cells[column], TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (column == 0 && row.Deny)
            {
                // A deny rule stands out by weight and color; the word itself says it.
                cell.Classes.Add("error");
                cell.FontWeight = FontWeight.SemiBold;
            }
            if (column == shape.SourceColumn && row.Inherited) cell.Classes.Add("muted");
            if (column == 1)
            {
                void Refresh()
                {
                    cell.Text = AccountText(row);
                    ToolTip.SetTip(cell, row.Principal is { } principal ? AccountTip(principal) : null);
                }
                Refresh();
                row.Refresh = Refresh;
            }
            panel.Children.Add(cell);
        }
        return panel;
    }

    private string Spoken(AclRow row, TableShape shape)
    {
        var account = AccountText(row);
        var cells = row.Cells;
        if (!ReferenceEquals(shape, PosixShape)) return PermissionsUiMsg.SpokenRule(cells[0], account, cells[2], cells[3], cells[4]);
        bool limited = cells[3] != cells[2];
        return account.IsEmpty
            ? limited ? PermissionsUiMsg.SpokenEntryEffective(cells[0], cells[2], cells[3]) : PermissionsUiMsg.SpokenEntry(cells[0], cells[2])
            : limited ? PermissionsUiMsg.SpokenEntryEffectiveOf(cells[0], account, cells[2], cells[3]) : PermissionsUiMsg.SpokenEntryOf(cells[0], account, cells[2]);
    }

    // The chosen rule: its account, plain-language summary, every right, and the exact entry, with the account actions.
    private Control Details(ListBox list, PermissionAuthority authority)
    {
        var title = new TextBlock { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var subtitle = Small(Muted(""));
        var summary = Label("");
        var rights = Label("");
        var exact = Small(Muted(""));
        var stack = new StackPanel { Spacing = 3, Children = { title, subtitle, summary, rights, exact } };
        AclRow? Selected() => list.SelectedItem as AclRow;
        void Show()
        {
            var row = Selected();
            title.Text = row is null ? PermissionsUiMsg.NoRuleText : Fmt.Parts(row.Cells[0], AccountText(row));
            ShowOrHide(subtitle, row?.Principal is { } principal ? PrincipalSubtitle(principal) : null);
            ShowOrHide(summary, row?.Summary);
            ShowOrHide(rights, row is { Rights.Count: > 0 } ? Fmt.LabelValue(PermissionsUiMsg.RightsText, Fmt.List(row.Rights, ListKind.Plain)) : null);
            ShowOrHide(exact, row is null ? null : Fmt.LabelValue(PermissionsUiMsg.ExactEntryText, row.Exact));
        }
        _nameListeners.Add(Show);
        list.SelectionChanged += (_, _) => Show();
        Show();
        AddAccountActions(stack, authority, () => Selected()?.Principal, list);
        return new Border { Classes = { "permissionDetails" }, Child = stack };
    }

    private void AddAccountActions(Panel target, PermissionAuthority authority, Func<Principal?> selected, ListBox list)
    {
        bool canLookUp = _principalNames is not null && authority.Kind == PermissionAuthorityKind.Local;
        if (_copy is null && !canLookUp) return;
        var actions = DialogLayout.Actions();
        var status = Label(string.Empty);
        status.IsVisible = false;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var copy = new Button { Content = PermissionsUiMsg.CopyAccountId, IsVisible = _copy is not null };
        copy.Click += async (_, _) => { if (_copy is not null && selected() is { } principal) await _copy(principal.Id); };
        var lookup = new Button { Content = PermissionsUiMsg.LookUpAccount, IsVisible = canLookUp };
        CancellationTokenSource? activeForControls = null;
        lookup.Click += async (_, _) =>
        {
            if (!lookup.IsEnabled || _principalNames is null || selected() is not { } principal) return;
            _lookup?.Cancel();
            using var request = new CancellationTokenSource();
            _lookup = request;
            activeForControls = request;
            lookup.IsEnabled = false;
            status.Text = PermissionsUiMsg.LookingUpAccount;
            status.IsVisible = true;
            try
            {
                var answer = await _principalNames.ResolveAsync(authority, principal, request.Token);
                if (request.IsCancellationRequested || selected() != principal) return;
                status.Text = answer.Status switch
                {
                    NameStatus.Resolved when answer.Name is { } name => Fmt.Parts(answer.Type ?? PermissionsUiMsg.AccountText, DialogText.WholeName(name)),
                    NameStatus.NotFound => PermissionsUiMsg.NoNameFoundText,
                    _ => answer.Reason ?? PermissionsUiMsg.NameUnavailableText
                };
                if (answer.Status is NameStatus.Resolved or NameStatus.NotFound)
                {
                    _names[principal] = answer;
                    NotifyNames();
                }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            finally
            {
                if (ReferenceEquals(_lookup, request)) _lookup = null;
                if (ReferenceEquals(activeForControls, request))
                {
                    activeForControls = null;
                    if (request.IsCancellationRequested) status.IsVisible = false;
                    lookup.IsEnabled = selected().HasValue;
                }
            }
        };
        void UpdateSelection()
        {
            _lookup?.Cancel();
            copy.IsEnabled = lookup.IsEnabled = selected().HasValue;
            status.IsVisible = false;
        }
        list.SelectionChanged += (_, _) => UpdateSelection();
        UpdateSelection();
        actions.Children.Add(copy);
        actions.Children.Add(lookup);
        target.Children.Add(actions);
        target.Children.Add(status);
    }

    private static AclRow WindowsRow(WindowsAce entry, bool directory)
    {
        bool inherited = (entry.Flags & 0x10) != 0;
        var access = entry.Mask is uint mask ? PermissionPresentation.WindowsAccess(mask, entry.Flags, directory) : PermissionsUiMsg.NotInterpretedText;
        return new AclRow
        {
            Cells = [PermissionPresentation.WindowsType(entry), LocalizedText.Empty, access, AppliesTo(entry.Flags, directory),
                PermissionPresentation.Source(inherited)],
            Principal = entry.Principal,
            AccountFallback = PermissionsUiMsg.NotInterpretedText,
            Exact = WindowsRule(entry),
            Summary = RuleSummary(access, entry.Flags, directory, inherited),
            Rights = entry.Mask is uint rights ? PermissionPresentation.WindowsRights(rights, directory) : [],
            Deny = entry.Kind == WindowsAceKind.Deny,
            Inherited = inherited,
        };
    }

    private static AclRow AuditRow(WindowsAuditAce entry, bool directory)
    {
        bool inherited = (entry.Flags & 0x10) != 0;
        var access = entry switch
        {
            { Type: 0x11, Mask: uint policy, Principal: { } label } => PermissionPresentation.IntegrityLabel(label.Id, policy),
            { Type: 2, Mask: uint mask } => PermissionPresentation.WindowsAccess(mask, entry.Flags, directory),
            _ => PermissionsUiMsg.NotInterpretedText
        };
        return new AclRow
        {
            Cells = [PermissionPresentation.AuditType(entry), LocalizedText.Empty, access, AppliesTo(entry.Flags, directory),
                PermissionPresentation.Source(inherited)],
            Principal = entry.Principal,
            AccountFallback = PermissionsUiMsg.NotInterpretedText,
            Exact = WindowsAuditEditor.Describe(entry),
            Summary = RuleSummary(access, entry.Flags, directory, inherited),
            Rights = entry is { Type: 2, Mask: uint rights } ? PermissionPresentation.WindowsRights(rights, directory) : [],
            Inherited = inherited,
        };
    }

    private static LocalizedText RuleSummary(LocalizedText access, byte flags, bool directory, bool inherited) =>
        Fmt.Parts(access, PermissionPresentation.Words(Reach(flags, directory), PermissionsUiMsg.RuleAppliesToPartText),
            PermissionPresentation.SourcePart(inherited));

    private static List<AclRow> PosixRows(PosixAcl acl, PermissionSnapshot snapshot)
    {
        byte mask = PosixAccessDraft.Mask(acl.Entries);
        return acl.Entries.Select(entry =>
        {
            bool groupClass = entry.Tag is PosixAclTag.OwningGroup or PosixAclTag.NamedUser or PosixAclTag.NamedGroup;
            byte given = groupClass ? PosixAccessDraft.EffectiveRights(entry, mask) : entry.Rights;
            return new AclRow
            {
                Cells =
                [
                    entry.Tag switch
                    {
                        PosixAclTag.Owner => PermissionsUiMsg.EntryOwnerText,
                        PosixAclTag.NamedUser => PermissionsUiMsg.EntryUserText,
                        PosixAclTag.OwningGroup => PermissionsUiMsg.EntryOwningGroupText,
                        PosixAclTag.NamedGroup => PermissionsUiMsg.EntryGroupText,
                        PosixAclTag.Mask => PermissionsUiMsg.EntryLimitText,
                        _ => PermissionsUiMsg.EntryOthersText
                    }, LocalizedText.Empty, LocalizedText.Of(MessageArg.Code(Rwx(entry.Rights))), LocalizedText.Of(MessageArg.Code(Rwx(given)))
                ],
                Principal = entry.Tag switch
                {
                    PosixAclTag.NamedUser or PosixAclTag.NamedGroup => entry.Principal,
                    PosixAclTag.Owner => snapshot.Owner.Value,
                    PosixAclTag.OwningGroup => snapshot.Group.Value,
                    _ => null
                },
                AccountFallback = entry.Tag switch
                {
                    PosixAclTag.Owner => PermissionsUiMsg.FileOwnerText,
                    PosixAclTag.OwningGroup => PermissionsUiMsg.FileGroupText,
                    _ => LocalizedText.Empty
                },
                Exact = Fmt.Parts(PosixAccessEditor.PrincipalLabel(entry), PosixAccessEditor.DescribeRights(entry, mask)),
                Summary = entry.Tag switch
                {
                    PosixAclTag.Mask => PermissionsUiMsg.MostRightsText(InSentence(entry.Rights)),
                    PosixAclTag.Other => PermissionsUiMsg.EveryoneElseText(InSentence(entry.Rights)),
                    _ when (given & 7) != (entry.Rights & 7) => PermissionsUiMsg.ConfiguredAndEffectiveText(InSentence(entry.Rights), InSentence(given)),
                    _ => PermissionsUiMsg.UnixRightsLineText((UnixRights)(entry.Rights & 7))
                },
            };
        }).ToList();
    }

    private static AclRow DarwinRow(DarwinAce entry, bool directory)
    {
        var names = DarwinRights(directory).Where(right => (entry.Rights & right.Bit) != 0).Select(right => right.Label).ToList();
        if ((entry.Rights & ~DarwinPermissionAcl.EditableRights) is uint other and not 0)
            names.Add(PermissionsUiMsg.OtherRightsText(PermissionPresentation.Hex(other, 8)));
        var access = names.Count switch
        {
            0 => PermissionsUiMsg.RightsNumberText(PermissionPresentation.Hex(entry.Rights, 8)),
            1 or 2 => Fmt.List(names, ListKind.Plain),
            _ => PermissionsUiMsg.TwoRightsAndMoreText(names[0], names[1], names.Count - 2)
        };
        // Darwin's inheritance flags as Windows' (file → object, directory → container, limit → no propagation, only).
        byte flags = (byte)(((entry.Flags & 0x20) != 0 ? 1 : 0) | ((entry.Flags & 0x40) != 0 ? 2 : 0) |
            ((entry.Flags & 0x80) != 0 ? 4 : 0) | ((entry.Flags & 0x100) != 0 ? 8 : 0));
        bool inherited = (entry.Flags & 0x10) != 0;
        return new AclRow
        {
            Cells = [PermissionPresentation.DarwinType(entry.Kind), LocalizedText.Empty, access, AppliesTo(flags, directory),
                PermissionPresentation.Source(inherited)],
            Principal = entry.Principal,
            Exact = DarwinRule(entry, directory),
            Summary = Fmt.Parts(PermissionPresentation.Words(Reach(flags, directory), PermissionsUiMsg.RuleAppliesToText),
                PermissionPresentation.SourcePart(inherited)),
            Rights = names,
            Deny = entry.Kind == DarwinAceKind.Deny,
            Inherited = inherited,
        };
    }

    // An inherit-only rule on a file reaches nothing: a file has no children.
    private static (RuleReach Reach, bool OneLevel) Reach(byte flags, bool directory) =>
        !directory && (flags & 8) != 0 ? (RuleReach.NothingOnFile, false) : PermissionPresentation.WindowsReach(flags, directory);

    private static LocalizedText AppliesTo(byte flags, bool directory) =>
        PermissionPresentation.Words(Reach(flags, directory), PermissionsUiMsg.ReachNameText);

    [return: Technical]
    internal static string Rwx(int bits) => $"{((bits & 4) != 0 ? 'r' : '-')}{((bits & 2) != 0 ? 'w' : '-')}{((bits & 1) != 0 ? 'x' : '-')}";

    private static LocalizedText InSentence(int bits) => PermissionsUiMsg.UnixRightsInSentenceText((UnixRights)(bits & 7));

    // ---- Inheritance ----

    private Control InheritanceSection(PermissionSnapshot snapshot, WindowsAclControl control, PermissionObjectKind kind, bool directory)
    {
        bool legacy = snapshot.Model == PermissionModel.WindowsDescriptor && !control.IsAutoInherited;
        var section = Section(PermissionsUiMsg.InheritanceHeading((control.IsProtected, legacy) switch
        {
            (true, false) => InheritanceState.Protected,
            (true, true) => InheritanceState.ProtectedLegacy,
            (false, true) => InheritanceState.EnabledLegacy,
            _ => InheritanceState.Enabled
        }), out var content);
        var item = directory ? InspectedItem.Folder : InspectedItem.File;
        if (kind == PermissionObjectKind.VolumeRoot) content.Children.Add(Muted(PermissionsUiMsg.RootHasNoParent));
        else if (!legacy)
            content.Children.Add(Muted(control.IsProtected ? PermissionsUiMsg.ParentRulesStop(item) : PermissionsUiMsg.ParentRulesReach(item)));
        if (legacy) content.Children.Add(Muted(LegacyDaclNote(control, kind)));
        // Beside the stored entries: how Windows tools read them against the parent (WindowsInheritedReading).
        if (legacy && snapshot.WindowsReading is { } reading)
        {
            string title = reading.Control.IsProtected ? PermissionsUiMsg.ToolsReadProtected : PermissionsUiMsg.ToolsRead;
            var rows = reading.Acl.Entries.Select(entry => WindowsRow(entry, directory)).ToList();
            var shown = new StackPanel { Spacing = 6, IsVisible = false };
            var readingTitle = new TextBlock { Text = title, Classes = { "permissionHeading" }, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetHeadingLevel(readingTitle, 3);
            shown.Children.Add(readingTitle);
            if (rows.Count == 0) shown.Children.Add(Label(PermissionsUiMsg.NoEntries));
            else shown.Children.Add(Table(title, EntryShape, rows, snapshot.Subject.Authority, details: false));
            var toggle = new CheckBox { Content = PermissionsUiMsg.ShowToolsRead };
            toggle.IsCheckedChanged += (_, _) => shown.IsVisible = toggle.IsChecked == true;
            content.Children.Add(toggle);
            content.Children.Add(shown);
        }
        AddActions(content, PermissionInspectorArea.Inheritance);
        return section;
    }

    // A DACL stored without SE_DACL_AUTO_INHERITED. FileCat reads and writes the stored form; Explorer and other Windows tools
    // read and rewrite it differently (see WindowsPermissionService.ReadSecurityDescriptor and HasLegacyDacl).
    internal static LocalizedText LegacyDaclNote(WindowsAclControl control, PermissionObjectKind kind) => kind switch
    {
        PermissionObjectKind.VolumeRoot => PermissionsUiMsg.LegacyRootText,
        PermissionObjectKind.Directory => control.IsProtected ? PermissionsUiMsg.LegacyProtectedFolderText : PermissionsUiMsg.LegacyFolderText,
        _ => control.IsProtected ? PermissionsUiMsg.LegacyProtectedFileText : PermissionsUiMsg.LegacyFileText
    };

    // ---- Remote servers ----

    private Control FtpSection(PermissionSnapshot snapshot, FtpPermissionObservation ftp)
    {
        var section = Section(PermissionsUiMsg.ServerPermissions, out var content);
        content.Children.Add(Muted(Fmt.Parts(RemoteProtocols.Describe(ftp.Protocol), LocalizedText.Of(MessageArg.Code(ftp.Source)),
            PermissionsUiMsg.ObservedAtServerPathText(ftp.ObservedAt.ToLocalTime().DateTime))));
        AddServerPrincipal(content, PermissionsUiMsg.ServerOwnerIdText, PermissionsUiMsg.CopyServerOwnerId, snapshot.Owner);
        AddServerPrincipal(content, PermissionsUiMsg.ServerGroupIdText, PermissionsUiMsg.CopyServerGroupId, snapshot.Group);
        if (ftp.OwnerName is { } owner) AddServerName(content, PermissionsUiMsg.ServerOwnerNameText, PermissionsUiMsg.CopyServerOwnerName, owner);
        if (ftp.GroupName is { } group) AddServerName(content, PermissionsUiMsg.ServerGroupNameText, PermissionsUiMsg.CopyServerGroupName, group);
        content.Children.Add(Label(ServerMode(snapshot)));
        content.Children.Add(Label(Fmt.Parts(PermissionsUiMsg.FtpActionCodesText, ftp.TransferRights switch
        {
            null => PermissionsUiMsg.CodesUnreportedText,
            "" => PermissionsUiMsg.NoCodesText,
            { } rights => LocalizedText.Of(MessageArg.Code(rights))
        })));
        if (ftp.Unique is { } unique) AddServerName(content, PermissionsUiMsg.ServerIdentifierText, PermissionsUiMsg.CopyServerIdentifier, unique);
        content.Children.Add(Label(PermissionsUiMsg.NoChangesOverFtp));
        AddActions(content, PermissionInspectorArea.Server);
        return section;
    }

    private Control SftpSection(PermissionSnapshot snapshot, SftpPermissionObservation sftp)
    {
        var section = Section(PermissionsUiMsg.ServerPermissions, out var content);
        content.Children.Add(Muted(Fmt.Parts(sftp.ObjectType, LocalizedText.Of(MessageArg.Code(SftpRequest)),
            PermissionsUiMsg.ObservedAtServerPathText(sftp.ObservedAt.ToLocalTime().DateTime))));
        if (sftp.Connection is { } connection) content.Children.Add(Muted(PermissionEditorMsg.Connection(connection)));
        AddServerPrincipal(content, PermissionsUiMsg.ServerOwnerIdText, PermissionsUiMsg.CopyServerOwnerId, snapshot.Owner);
        AddServerPrincipal(content, PermissionsUiMsg.ServerGroupIdText, PermissionsUiMsg.CopyServerGroupId, snapshot.Group);
        if (sftp.UserName is { } ownerName) AddServerName(content, PermissionsUiMsg.ServerOwnerNameText, PermissionsUiMsg.CopyServerOwnerName, ownerName);
        if (sftp.GroupName is { } groupName) AddServerName(content, PermissionsUiMsg.ServerGroupNameText, PermissionsUiMsg.CopyServerGroupName, groupName);
        content.Children.Add(Label(ServerMode(snapshot)));
        if (sftp.ChangeRefusal is { } serverRefusal) content.Children.Add(Label(serverRefusal));
        else if (sftp.ModeChangeRefusal is { } modeRefusal) content.Children.Add(Label(modeRefusal));
        AddActions(content, PermissionInspectorArea.Server);
        return section;
    }

    private static LocalizedText ServerMode(PermissionSnapshot snapshot) => snapshot.Mode.Value is ushort mode
        ? Fmt.Parts(PermissionsUiMsg.ServerModeText, LocalizedText.Of(MessageArg.Code(UnixPermissions.Octal((UnixFileMode)mode))),
            LocalizedText.Of(MessageArg.Code(UnixPermissions.Format((UnixFileMode)mode))))
        : Fmt.Parts(PermissionsUiMsg.ServerModeText, ObservationText(snapshot.Mode.Status, snapshot.Mode.Reason));

    private void AddServerPrincipal(Panel target, LocalizedText label, string copyText, PermissionObservation<Principal> principal)
    {
        if (principal.Value is { } value) AddServerValue(target, Fmt.LabelValue(label, DialogText.WholeName(value.Id)), copyText, value.Id);
        else target.Children.Add(Label(Fmt.LabelValue(label, ObservationText(principal.Status, principal.Reason))));
    }

    private void AddServerName(Panel target, LocalizedText label, string copyText, string name) =>
        AddServerValue(target, Fmt.Parts(label, DialogText.WholeName(name)), copyText, name);

    private void AddServerValue(Panel target, LocalizedText text, string copyText, string value)
    {
        var line = Label(text);
        if (_copy is null)
        {
            target.Children.Add(line);
            return;
        }
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        row.Children.Add(line);
        var copy = CopyButton(copyText, value);
        Grid.SetColumn(copy, 1);
        row.Children.Add(copy);
        target.Children.Add(row);
    }

    // ---- Actions ----

    private WrapPanel? ActionButtons(PermissionInspectorArea area)
    {
        var mine = _actions.Where(action => action.Area == area && _placed.Add(action)).ToList();
        if (mine.Count == 0) return null;
        var row = DialogLayout.Actions();
        foreach (var action in mine) row.Children.Add(ActionButton(action));
        return row;
    }

    private void AddActions(Panel content, PermissionInspectorArea area)
    {
        if (ActionButtons(area) is { } row) content.Children.Add(row);
    }

    // Unread audit rules carry the ways to read them, unless a note at the top already offers those.
    private void AddSectionActions(Panel content, PermissionInspectorArea area)
    {
        AddActions(content, area);
        if (area == PermissionInspectorArea.Auditing) AddActions(content, PermissionInspectorArea.Summary);
    }

    // Actions whose section this item does not show (an unreadable item) stay offered, together at the end.
    private void AddRemainingActions()
    {
        var rest = _actions.Where(action => !_placed.Contains(action)).ToList();
        if (rest.Count == 0) return;
        var section = Section(PermissionsUiMsg.Actions, out var content);
        var row = DialogLayout.Actions();
        foreach (var action in rest)
        {
            _placed.Add(action);
            row.Children.Add(ActionButton(action));
        }
        content.Children.Add(row);
        _subject.Children.Add(section);
    }

    private Button ActionButton(PermissionInspectorAction action)
    {
        var button = new Button { Content = action.Text, ContentTemplate = DialogLayout.WrappingText, IsEnabled = action.IsAvailable(SelectedSubject) };
        if (action.HelpText is { IsEmpty: false } help) AutomationProperties.SetHelpText(button, help);
        button.Click += (_, _) =>
        {
            if (action.IsAvailable(SelectedSubject)) _closer?.Close(action.Result);
        };
        _actionButtons.Add((button, action));
        return button;
    }

    // ---- Account names ----

    private void Want(Principal principal) => _wanted.Add(principal);

    private void NotifyNames()
    {
        foreach (var listener in _nameListeners.ToArray()) listener();
    }

    // Names of the accounts shown, looked up as the dialog opens: a bounded number, a few at a time, from the same local
    // resolver as "Look up account". Late answers for another subject or a closed dialog are dropped.
    private void StartNameLookups()
    {
        _nameLookups?.Cancel();
        if (_principalNames is not { } names || _authority is not { Kind: PermissionAuthorityKind.Local } authority) return;
        var pending = _wanted.Where(principal => principal.Authority == authority.Id && !_names.ContainsKey(principal))
            .Distinct().Take(NameLookupLimit).ToArray();
        if (pending.Length == 0) return;
        var cancellation = new CancellationTokenSource();
        _nameLookups = cancellation;
        _ = ResolveNamesAsync(names, authority, pending, cancellation.Token);
    }

    private async Task ResolveNamesAsync(PermissionPrincipalNames names, PermissionAuthority authority, Principal[] pending, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(NameLookupsAtOnce);
        async Task One(Principal principal)
        {
            try { await gate.WaitAsync(ct); }
            catch (OperationCanceledException) { return; }
            try
            {
                var answer = await names.ResolveAsync(authority, principal, ct);
                if (ct.IsCancellationRequested || answer.Status is not (NameStatus.Resolved or NameStatus.NotFound)) return;
                _names[principal] = answer;
                NotifyNames();
            }
            catch (OperationCanceledException) { }
            // A name is only shown beside the ID: a failed lookup (the resolver gone with the window) leaves the ID.
            catch (Exception error) when (error is ObjectDisposedException or InvalidOperationException) { }
            finally { gate.Release(); }
        }
        await Task.WhenAll(pending.Select(One));
    }

    private static LocalizedText IdText(Principal principal) => principal.Kind switch
    {
        PrincipalKind.UnixUser => PermissionsUiMsg.UserIdText(principal.Id),
        PrincipalKind.UnixGroup => PermissionsUiMsg.GroupIdText(principal.Id),
        _ => LocalizedText.Of(MessageArg.Code(principal.Id))
    };

    private static string ShortName(Principal principal, string name) =>
        principal.Kind == PrincipalKind.WindowsSid && name.LastIndexOf('\\') is int slash and >= 0 && slash < name.Length - 1 ? name[(slash + 1)..] : name;

    private LocalizedText PrincipalTitle(Principal principal)
    {
        if (_names.TryGetValue(principal, out var answer) && answer is { Status: NameStatus.Resolved, Name: { Length: > 0 } name })
            return DialogText.WholeName(ShortName(principal, name));
        if (principal.Kind != PrincipalKind.WindowsSid) return IdText(principal);
        return PermissionPresentation.WellKnownWindowsName(principal.Id) is { } known ? DialogText.WholeName(known)
            : LocalizedText.Of(MessageArg.Code(principal.DisplayId));
    }

    private LocalizedText PrincipalSubtitle(Principal principal)
    {
        var parts = new List<LocalizedText>();
        if (_names.TryGetValue(principal, out var answer))
        {
            if (answer is { Status: NameStatus.Resolved, Name: { Length: > 0 } name })
            {
                if (ShortName(principal, name) != name) parts.Add(DialogText.WholeName(name));
                if (answer.Type is { } type) parts.Add(type);
            }
            else if (answer.Status == NameStatus.NotFound) parts.Add(PermissionsUiMsg.NoNameFoundPartText);
        }
        var id = IdText(principal);
        if (id != PrincipalTitle(principal)) parts.Add(id);
        return Fmt.Parts([.. parts]);
    }

    private LocalizedText AccountText(AclRow row) => row.Principal is { } principal ? PrincipalTitle(principal) : row.AccountFallback;

    private string AccountTip(Principal principal) => Fmt.Parts(PrincipalTitle(principal), PrincipalSubtitle(principal));

    // ---- Exact entries (also used by the editors and reviews) ----

    internal static LocalizedText WindowsRule(WindowsAce entry)
    {
        bool inherited = (entry.Flags & 0x10) != 0;
        return Fmt.Parts(entry.Kind == WindowsAceKind.Opaque ? PermissionsUiMsg.OpaqueAceText(PermissionPresentation.Hex(entry.Type, 2))
                : PermissionPresentation.WindowsType(entry),
            entry.Principal is { } principal ? LocalizedText.Of(MessageArg.Code(principal.Id)) : null,
            entry.Mask is uint mask ? PermissionsUiMsg.AccessMaskText(PermissionPresentation.Hex(mask, 8)) : null,
            PermissionPresentation.SourcePart(inherited),
            inherited ? PermissionsUiMsg.SourceUnknownText : null,
            (entry.Flags & 1) != 0 ? PermissionsUiMsg.FilesInheritText : null,
            (entry.Flags & 2) != 0 ? PermissionsUiMsg.SubfoldersInheritText : null,
            (entry.Flags & 4) != 0 ? PermissionsUiMsg.ImmediateChildrenOnlyText : null,
            (entry.Flags & 8) != 0 ? PermissionsUiMsg.InheritOnlyPartText : null,
            PermissionsUiMsg.RuleFlagsText(PermissionPresentation.Hex(entry.Flags, 2)));
    }

    internal static IEnumerable<(uint Bit, LocalizedText Label)> DarwinRights(bool directory)
    {
        LocalizedText[] labels = [LocalizedText.Empty,
            directory ? PermissionsUiMsg.RightListDirectoryText : PermissionsUiMsg.RightReadDataText,
            directory ? PermissionsUiMsg.RightAddFileText : PermissionsUiMsg.RightWriteDataText,
            directory ? PermissionsUiMsg.RightSearchText : PermissionsUiMsg.RightExecuteText,
            PermissionsUiMsg.RightDeleteText,
            directory ? PermissionsUiMsg.RightAddSubdirectoryText : PermissionsUiMsg.RightAppendDataText,
            PermissionsUiMsg.RightDeleteChildText, PermissionsUiMsg.RightReadAttributesText, PermissionsUiMsg.RightWriteAttributesText,
            PermissionsUiMsg.RightReadExtendedAttributesText, PermissionsUiMsg.RightWriteExtendedAttributesText,
            PermissionsUiMsg.RightReadSecurityText, PermissionsUiMsg.RightWriteSecurityText, PermissionsUiMsg.RightChangeOwnerText];
        for (int bit = 1; bit < labels.Length; bit++) yield return (1u << bit, labels[bit]);
        yield return (1u << 20, PermissionsUiMsg.RightSynchronizeText);
    }

    internal static LocalizedText DarwinRule(DarwinAce entry, bool directory)
    {
        var rights = DarwinRights(directory).Where(right => (entry.Rights & right.Bit) != 0).Select(right => right.Label).ToList();
        if ((entry.Rights & ~DarwinPermissionAcl.EditableRights) != 0 || rights.Count == 0)
            rights.Add(PermissionsUiMsg.RightsNumberText(PermissionPresentation.Hex(entry.Rights, 8)));
        var flags = new List<LocalizedText> { PermissionPresentation.Source((entry.Flags & 0x10) != 0) };
        if ((entry.Flags & 0x20) != 0) flags.Add(PermissionsUiMsg.FileInheritText);
        if ((entry.Flags & 0x40) != 0) flags.Add(PermissionsUiMsg.DirectoryInheritText);
        if ((entry.Flags & 0x80) != 0) flags.Add(PermissionsUiMsg.LimitInheritanceText);
        if ((entry.Flags & 0x100) != 0) flags.Add(PermissionsUiMsg.InheritOnlyText);
        if (entry.Kind == DarwinAceKind.Opaque || (entry.Flags & ~0x1ffu) != 0)
            flags.Add(PermissionsUiMsg.DarwinFlagsText(PermissionPresentation.Hex(entry.Flags, 8)));
        return Fmt.Parts(entry.Kind == DarwinAceKind.Opaque ? PermissionsUiMsg.RuleOpaqueText : PermissionPresentation.DarwinType(entry.Kind),
            LocalizedText.Of(MessageArg.Code(entry.Principal.Id)), Fmt.List(rights, ListKind.Plain), Fmt.List(flags, ListKind.Plain));
    }

    // ---- Small parts ----

    private static Border Section(string title, out StackPanel content, string? aside = null)
    {
        content = new StackPanel { Spacing = 8 };
        var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        var titleText = new TextBlock { Text = title, Classes = { "permissionHeading" }, TextWrapping = TextWrapping.Wrap };
        // A real heading: a screen reader can move from section to section (the dialog's title is the first level).
        AutomationProperties.SetHeadingLevel(titleText, 2);
        heading.Children.Add(titleText);
        if (aside is not null)
        {
            var count = Muted(aside);
            count.TextWrapping = TextWrapping.NoWrap;
            count.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(count, 1);
            heading.Children.Add(count);
        }
        content.Children.Add(heading);
        return new Border { Classes = { "permissionSection" }, Child = content };
    }

    private static void AddFact(Grid grid, string label, string value)
    {
        int row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var caption = Muted(label);
        Grid.SetRow(caption, row);
        grid.Children.Add(caption);
        var text = Label(value);
        Grid.SetRow(text, row);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
    }

    private Button CopyButton(string text, string value)
    {
        var button = new Button { Content = text };
        // The value itself is plain text a keyboard never reaches: the copy button carries it, so a screen reader
        // tabbing through the inspector hears which item, owner or group the button copies. The button's name already
        // says which: Orca drops a description it finds similar to the name, as "Primary group: 1000" was.
        AutomationProperties.SetHelpText(button, Formatters.SafeName(value));
        button.Click += async (_, _) => { if (_copy is not null) await _copy(value); };
        return button;
    }

    private static void ShowOrHide(TextBlock block, LocalizedText? text)
    {
        block.Text = text;
        block.IsVisible = text is { IsEmpty: false };
    }

    private static TextBlock Label(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Muted(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };

    private static TextBlock Small(TextBlock text)
    {
        text.Classes.Add("small");
        return text;
    }

    private static LocalizedText ObservationText(PermissionReadStatus status, LocalizedText? reason) =>
        reason ?? PermissionsUiMsg.ReadStatusText(status);
}
