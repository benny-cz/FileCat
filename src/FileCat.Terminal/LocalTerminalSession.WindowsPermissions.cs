using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Records;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Platform.Windows;
using FileCat.Platform.Windows.Permissions;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private PermissionSnapshot? _windowsPermission;
    private LocalizedText? _windowsPermissionProblem;
    private CancellationTokenSource? _windowsPermissionStop;
    private CancellationTokenSource? _windowsNamesStop;
    private PermissionPrincipalNames? _windowsNames;
    private readonly Dictionary<Principal, PrincipalName> _windowsAccountNames = [];
    private readonly HashSet<Principal> _windowsNamesAsked = [];
    private bool _windowsPermissionBusy;
    private int _windowsPermissionGeneration;

    private void OpenWindowsPermissionInspection() => OpenWindowsPermissionInspection(pathChecked: false);

    private void OpenWindowsPermissionInspection(bool pathChecked)
    {
        if (_windowsProperties?.Summary is not { } properties || _propertiesSource is not { } source ||
            _propertiesPath is not { } path)
        { _status = PermissionsMsg.WaitLocalPropertiesToFinishReadingText(); return; }
        // The path's refusal stats it: read off the loop, and the page opens when it passes (review round 4, #7).
        if (!pathChecked) { WhenPathAllowed(path, PageAsNow(), () => OpenWindowsPermissionInspection(pathChecked: true)); return; }
        CloseWindowsPermissionInspection();
        _page = Page.PermissionInspect;
        _detailOffset = 0;
        _windowsPermissionBusy = true;
        int generation = ++_windowsPermissionGeneration;
        var stop = _windowsPermissionStop = new CancellationTokenSource();
        _ = ReadWindowsPermissionAsync(source, properties, path, generation, stop);
    }

    private async Task ReadWindowsPermissionAsync(ItemRef source, FileDetailsSnapshot properties, string path,
        int generation, CancellationTokenSource stop)
    {
        PermissionSnapshot? snapshot = null;
        LocalizedText? problem = null;
        try
        {
            snapshot = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive, ct =>
            {
                using var inspection = WindowsTerminalPermissionReader.Inspect(source, properties, ct);
                return inspection.Snapshot;
            }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            problem = ex is IOException or UnauthorizedAccessException or NotSupportedException ? ErrorText.ForPeople(ex)
                : PermissionsMsg.WindowsPermissionsNotReadText;
        }
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.PermissionInspect) || generation != _windowsPermissionGeneration)
            { stop.Dispose(); return; }
            _windowsPermission = snapshot;
            _windowsPermissionProblem = problem ?? snapshot?.BindingProblem;
            _windowsPermissionBusy = false;
            if (snapshot?.Binding is not null) BeginWindowsNameResolution(snapshot, generation);
            if (ReferenceEquals(_windowsPermissionStop, stop)) _windowsPermissionStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, stop.Dispose)) stop.Dispose();
    }

    private void WindowsPermissionInspectKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        switch (key.Key)
        {
            case "Escape": CloseWindowsPermissionInspection(); break;
            case "G": OpenWindowsAccessGrant(); break;
            case "U": OpenWindowsAccessGrant(remove: true); break;
            case "R":
                CloseWindowsPermissionInspection();
                RefreshProperties();
                _status = PermissionsMsg.ReadingCurrentMetadataPressMAgainText();
                break;
            case "PageDown": _detailOffset += DetailStep(_height - 6); break;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - DetailStep(_height - 6)); break;
            case "Down": _detailOffset++; break;
            case "Up": _detailOffset = Math.Max(0, _detailOffset - 1); break;
        }
    }

    private void CloseWindowsPermissionInspection()
    {
        CloseWindowsAccessGrant();
        ++_windowsPermissionGeneration;
        CancelWork(_windowsPermissionStop);
        _windowsPermissionStop = null;
        CancelWork(_windowsNamesStop);
        _windowsNamesStop?.Dispose();
        _windowsNamesStop = null;
        _windowsNames?.Dispose();
        _windowsNames = null;
        _windowsAccountNames.Clear();
        _windowsNamesAsked.Clear();
        _windowsPermission = null;
        _windowsPermissionProblem = null;
        _windowsPermissionBusy = false;
        Become(Page.PermissionInspect, Page.Properties);
    }

    private void BeginWindowsNameResolution(PermissionSnapshot snapshot, int generation) =>
        RequestWindowsNames(snapshot.Subject.Authority, new[] { snapshot.Owner.Value, snapshot.Group.Value }
            .Concat(snapshot.Access.Value?.Acl is WindowsDacl acl
                ? acl.Entries.Take(24).Select(entry => entry.Principal) : [])
            .OfType<Principal>(), generation, limit: 26);

    /// <summary>
    /// Look up the names of up to <paramref name="limit"/> accounts this inspection has not asked for yet: the permissions
    /// page asks for its owner, group and first rules, the removal form for the rules of its own capture (H-16).
    /// </summary>
    private void RequestWindowsNames(PermissionAuthority authority, IEnumerable<Principal> principals, int? generation = null,
        int limit = 24)
    {
        var asked = new List<Principal>();
        foreach (var principal in principals)
        {
            if (asked.Count == limit) break;
            if (_windowsNamesAsked.Add(principal)) asked.Add(principal);
        }
        if (asked.Count == 0) return;
        var resolver = _windowsNames ??= PermissionPrincipalNames.ForLocal(new WindowsOwnership());
        var stop = _windowsNamesStop ??= new CancellationTokenSource();
        foreach (var principal in asked)
            _ = ResolveWindowsNameAsync(resolver, authority, principal, generation ?? _windowsPermissionGeneration, stop.Token);
    }

    private async Task ResolveWindowsNameAsync(PermissionPrincipalNames resolver, PermissionAuthority authority,
        Principal principal, int generation, CancellationToken stop)
    {
        PrincipalName? answer = null;
        try { answer = await resolver.ResolveAsync(authority, principal, stop).ConfigureAwait(false); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!stop.IsCancellationRequested)
                answer = new(NameStatus.Unavailable, Reason: PermissionsMsg.AccountNameLookupFailedText);
        }
        if (answer is not null)
            _owner.TryPost(() =>
            {
                if (_disposed || !IsLive(page => page is Page.PermissionInspect or Page.PermissionGrantForm or Page.PermissionGrantReview) ||
                    generation != _windowsPermissionGeneration) return;
                _windowsAccountNames[principal] = answer;
                Changed?.Invoke();
            });
    }

    private void DrawWindowsPermissionInspection(TerminalFrame frame)
    {
        PutPermissionsHead(frame, PermissionsMsg.WindowsPermissionsTitleText);
        var details = new List<(TextSegments, FrameTone)>();
        void Say(LocalizedText fact, FrameTone tone) => details.Add((fact.ToSegments(), tone));
        if (_windowsPermission is { } snapshot)
        {
            if (snapshot.Binding is { } binding)
            {
                Say(Fmt.Gap(PermissionsMsg.ExactPathLabelText, TerminalEvidence.Path(_propertiesPath ?? "")), FrameTone.Target);
                Say(Gaps(PermissionsMsg.BoundLabelText, TerminalEvidence.OutsideText(binding.FileSystem),
                    TerminalEvidence.OutsideText(binding.Identity.Object.ToString())), FrameTone.Muted);
                Say(Fmt.Gap(SessionMsg.OwnerLabelText, PrincipalObservation(snapshot.Owner)), FrameTone.Default);
                Say(Fmt.Gap(PermissionsMsg.GroupLabelText, PrincipalObservation(snapshot.Group)), FrameTone.Default);
                Say(Fmt.Gap(PermissionsMsg.InheritanceLabelText, snapshot.Inheritance.Value is { } control
                    ? control.IsProtected ? PermissionsMsg.ParentRulesKeptOutText : PermissionsMsg.ParentRulesFlowInText
                    : ObservationProblem(snapshot.Inheritance.Status, snapshot.Inheritance.Reason)), FrameTone.Default);
                if (snapshot.Access.Value?.Acl is WindowsDacl acl)
                {
                    switch (acl.Form)
                    {
                        case WindowsDaclForm.Absent:
                            Say(PermissionsMsg.DaclAbsentUnrestrictedDiscretionaryAccessText, FrameTone.Warning); break;
                        case WindowsDaclForm.Null:
                            Say(PermissionsMsg.NullDaclUnrestrictedDiscretionaryAccessText, FrameTone.Warning); break;
                        case WindowsDaclForm.Entries when acl.Entries.IsEmpty:
                            Say(PermissionsMsg.EmptyDaclNoDiscretionaryGrantsText, FrameTone.Warning); break;
                        case WindowsDaclForm.Entries:
                            Say(Dotted(Fmt.Gap(PermissionsMsg.AccessRulesLabelText, NumberAlone(acl.Entries.Length)),
                                acl.Revision is { } revision ? PermissionsMsg.DaclRevisionText(revision) : null), FrameTone.Accent);
                            for (int i = 0; i < acl.Entries.Length; i++)
                            {
                                var rule = acl.Entries[i];
                                details.Add((HintRow.Led(RuleNumberCell(i + 1), Gaps(WindowsRuleKind(rule),
                                    WindowsRuleAccount(rule.Principal), WindowsRuleOrigin(rule.Flags))),
                                    rule.Kind == WindowsAceKind.Deny || rule.Kind == WindowsAceKind.Opaque
                                        ? FrameTone.Warning : FrameTone.Default));
                                details.Add((HintRow.Indented(6, rule.Mask is { } mask
                                    ? Dotted(WindowsTerminalPermissionReader.AccessKind(mask, rule.Flags,
                                        binding.Identity.Kind == PermissionObjectKind.Directory).DisplayName(), RuleMask(mask), RuleFlags(rule.Flags))
                                    : Dotted(PermissionsMsg.RuleAccessNotInterpretedText, RuleFlags(rule.Flags))), FrameTone.Muted));
                            }
                            break;
                    }
                }
                else Say(Fmt.Gap(PermissionsMsg.AccessRulesLabelText, ObservationProblem(snapshot.Access.Status, snapshot.Access.Reason)),
                    FrameTone.Warning);
                Say(PermissionsMsg.SnapshotOnlyRReadsCurrentNameText(), FrameTone.Muted);
            }
            else Say(_windowsPermissionProblem ?? PermissionsMsg.OriginalObjectCouldNotBoundText, FrameTone.Warning);
        }
        else Say(_windowsPermissionBusy ? PermissionsMsg.BindingOriginalFileIdReadingItsText
                : _windowsPermissionProblem ?? PermissionsMsg.NoQualifiedWindowsPermissionsReadText,
            _windowsPermissionBusy ? FrameTone.Muted : FrameTone.Warning);
        var grantRefusal = _windowsPermission?.Binding is not null
            ? WindowsAccessGrantReview.GrantRefusal(_windowsPermission) : null;
        if (grantRefusal is not null && _windowsPermission?.Binding?.Identity.Kind is
            PermissionObjectKind.File or PermissionObjectKind.Directory)
            Say(Fmt.Gap(PermissionsMsg.GrantUnavailableText, grantRefusal), FrameTone.Warning);
        DrawDetails(frame, details, 3, _height - 2);
        bool grant = grantRefusal is null &&
            _windowsPermission?.Binding?.Identity.Kind is PermissionObjectKind.File or PermissionObjectKind.Directory;
        bool remove = grant && _windowsPermission?.Access.Value?.Acl is WindowsDacl rules &&
            rules.Entries.Any(entry => entry is { Kind: WindowsAceKind.Allow, Flags: 0 });
        frame.Put(_height - 2, 0, _windowsPermissionProblem is { } problem && !_windowsPermissionBusy
            ? problem : grant
                ? FitKeys(_width, PermissionsMsg.ChangeNeedsSecondBoundReviewThis())
                : FitKeys(_width, PermissionsMsg.ThisAclInspectionOnlyHereDesktop()),
            limit: _width, tone: _windowsPermissionProblem is null ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 1, 0, grant
            ? remove
                ? FitKeys(_width, PermissionsMsg.GGrantRuleURemoveRule())
                : FitKeys(_width, PermissionsMsg.GGrantRuleUpDownPgUp())
            : FitKeys(_width, PermissionsMsg.UpDownPgUpPgDnScrollRRead()), tone: FrameTone.Accent);
    }

    private LocalizedText PrincipalObservation(PermissionObservation<Principal> observation) =>
        observation.Value is { } principal ? AccountText(principal) :
            ObservationProblem(observation.Status, observation.Reason);

    /// <summary>
    /// An account's name and SID once the name is known. "DOMAIN\name" shows its separator as itself, as Windows paths do
    /// (H-17): neither part of a Windows account name can hold '\', and each part is shown as evidence.
    /// </summary>
    private LocalizedText AccountText(Principal principal)
    {
        var id = TerminalEvidence.OutsideText(principal.Id);
        return _windowsAccountNames.TryGetValue(principal, out var answer) &&
            answer is { Status: NameStatus.Resolved, Name: { } name }
            ? PermissionsMsg.AccountNameAndIdText(TerminalEvidence.Escaped(TerminalText.BarePathEvidence(name, TerminalText.PathStyle.Windows)), id) : id;
    }

    private static LocalizedText ObservationProblem(PermissionReadStatus status, LocalizedText? reason) => reason ?? ReadStatus(status);
}
