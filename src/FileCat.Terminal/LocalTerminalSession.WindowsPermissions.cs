using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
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
    private string? _windowsPermissionProblem;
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
        { _status = "Wait for the local properties to finish reading, then press M."; return; }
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
        string? problem = null;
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
        { problem = ex is IOException or UnauthorizedAccessException or NotSupportedException ? ex.Message :
            "Could not inspect the original Windows permissions."; }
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
                _status = "Reading current metadata; press M again for its access rules.";
                break;
            case "PageDown": _detailOffset += Math.Max(1, _height - 6); break;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - Math.Max(1, _height - 6)); break;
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
                answer = new(NameStatus.Unavailable, Reason: "Account name lookup failed.");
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
        frame.Put(0, 0, "=^.^=  PERMISSIONS / WINDOWS NTFS", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "ORIGINAL  " + TerminalText.TailCell(TerminalText.PathEvidence(_propertiesPath ?? ""), Math.Max(10, _width - 11)),
            tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(string, FrameTone)>();
        if (_windowsPermission is { } snapshot)
        {
            if (snapshot.Binding is { } binding)
            {
                details.Add(("Exact path  " + TerminalText.PathEvidence(_propertiesPath ?? ""), FrameTone.Target));
                details.Add(("Bound  " + TerminalText.Evidence(binding.FileSystem) + "  " +
                    TerminalText.Evidence(binding.Identity.Object.ToString()), FrameTone.Muted));
                details.Add(("Owner  " + PrincipalObservation(snapshot.Owner), FrameTone.Default));
                details.Add(("Group  " + PrincipalObservation(snapshot.Group), FrameTone.Default));
                details.Add(("Inheritance  " + (snapshot.Inheritance.Value is { } control
                    ? control.IsProtected ? "protected; parent rules do not flow in" : "enabled; parent rules may flow in"
                    : ObservationProblem(snapshot.Inheritance.Status, snapshot.Inheritance.Reason)), FrameTone.Default));
                if (snapshot.Access.Value?.Acl is WindowsDacl acl)
                {
                    switch (acl.Form)
                    {
                        case WindowsDaclForm.Absent:
                            details.Add(("DACL absent · unrestricted discretionary access", FrameTone.Warning)); break;
                        case WindowsDaclForm.Null:
                            details.Add(("NULL DACL · unrestricted discretionary access", FrameTone.Warning)); break;
                        case WindowsDaclForm.Entries when acl.Entries.IsEmpty:
                            details.Add(("Empty DACL · no discretionary grants", FrameTone.Warning)); break;
                        case WindowsDaclForm.Entries:
                            details.Add(($"Access rules  {UiCount(acl.Entries.Length)}  ·  revision {acl.Revision}", FrameTone.Accent));
                            for (int i = 0; i < acl.Entries.Length; i++)
                            {
                                var rule = acl.Entries[i];
                                string kind = rule.Kind switch { WindowsAceKind.Allow => "ALLOW", WindowsAceKind.Deny => "DENY",
                                    _ => $"OTHER 0x{rule.Type:X2}" };
                                string account = rule.Principal is { } principal ? AccountText(principal) : "uninterpreted account";
                                details.Add(($"{i + 1,3}. {kind}  {account}  " +
                                    ((rule.Flags & 0x10) != 0 ? "inherited" : "explicit"),
                                    rule.Kind == WindowsAceKind.Deny || rule.Kind == WindowsAceKind.Opaque
                                        ? FrameTone.Warning : FrameTone.Default));
                                details.Add(("      " + (rule.Mask is { } mask
                                    ? WindowsTerminalPermissionReader.DescribeAccess(mask, rule.Flags,
                                        binding.Identity.Kind == PermissionObjectKind.Directory) + $"  ·  mask 0x{mask:X8}"
                                    : "Access not interpreted") + $"  ·  flags 0x{rule.Flags:X2}", FrameTone.Muted));
                            }
                            break;
                    }
                }
                else details.Add(("Access rules  " + ObservationProblem(snapshot.Access.Status, snapshot.Access.Reason),
                    FrameTone.Warning));
                details.Add(("Snapshot only. R reads the current name again; a replacement needs a new inspection.",
                    FrameTone.Muted));
            }
            else details.Add((TerminalText.Evidence(_windowsPermissionProblem ?? "The original object could not be bound."),
                FrameTone.Warning));
        }
        else details.Add((_windowsPermissionBusy ? "Binding the original file ID and reading its NTFS descriptor…" :
            TerminalText.Evidence(_windowsPermissionProblem ?? "No qualified Windows permissions were read."),
            _windowsPermissionBusy ? FrameTone.Muted : FrameTone.Warning));
        string? grantRefusal = _windowsPermission?.Binding is not null
            ? WindowsAccessGrantReview.GrantRefusal(_windowsPermission) : null;
        if (grantRefusal is not null && _windowsPermission?.Binding?.Identity.Kind is
            PermissionObjectKind.File or PermissionObjectKind.Directory)
            details.Add(("Grant unavailable  " + TerminalText.Evidence(grantRefusal), FrameTone.Warning));
        DrawDetails(frame, details, 3, _height - 2);
        bool grant = grantRefusal is null &&
            _windowsPermission?.Binding?.Identity.Kind is PermissionObjectKind.File or PermissionObjectKind.Directory;
        bool remove = grant && _windowsPermission?.Access.Value?.Acl is WindowsDacl rules &&
            rules.Entries.Any(entry => entry is { Kind: WindowsAceKind.Allow, Flags: 0 });
        frame.Put(_height - 2, 0, _windowsPermissionProblem is { } problem && !_windowsPermissionBusy
            ? TerminalText.Evidence(problem) : grant
                ? FitKeys(_width, "A change needs a second bound review; this inspection writes nothing.",
                "Changes need a second bound review; this writes nothing.")
                : FitKeys(_width, "This ACL is inspection-only here; the desktop editor has wider routes.",
                "Inspection only here; the desktop editor has wider routes."),
            limit: _width, tone: _windowsPermissionProblem is null ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 1, 0, grant
            ? remove
                ? FitKeys(_width, "G Grant rule   U Remove rule   Up/Down & PgUp/PgDn Scroll   R Read again   Esc Properties",
                    "G Grant  U Remove  Up/Down PgUp/PgDn Scroll  R Again  Esc Properties",
                    "G Grant  U Remove  Up/Down Scroll  R Again  Esc Properties")
                : FitKeys(_width, "G Grant rule   Up/Down & PgUp/PgDn Scroll   R Read again   Esc Properties",
                    "G Grant  Up/Down PgUp/PgDn Scroll  R Again  Esc Properties")
            : FitKeys(_width, "Up/Down & PgUp/PgDn Scroll   R Read again   Esc Properties",
                "Up/Down PgUp/PgDn Scroll  R Again  Esc Properties"), tone: FrameTone.Accent);
    }

    private string PrincipalObservation(PermissionObservation<Principal> observation) =>
        observation.Value is { } principal ? AccountText(principal) :
            ObservationProblem(observation.Status, observation.Reason);

    /// <summary>
    /// An account's name and SID once the name is known. "DOMAIN\name" shows its separator as itself, as Windows paths do
    /// (H-17): neither part of a Windows account name can hold '\', and each part is shown as evidence.
    /// </summary>
    private string AccountText(Principal principal)
    {
        string id = TerminalText.Evidence(principal.Id);
        return _windowsAccountNames.TryGetValue(principal, out var answer) &&
            answer is { Status: NameStatus.Resolved, Name: { } name }
            ? TerminalText.BarePathEvidence(name, TerminalText.PathStyle.Windows) + " (" + id + ")" : id;
    }

    private static string ObservationProblem(PermissionReadStatus status, string? reason) =>
        TerminalText.Evidence(reason ?? status.ToString());
}
