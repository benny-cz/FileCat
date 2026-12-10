using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Permissions;
using FileCat.Core.Resources;
using FileCat.Core.Threading;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private PermissionSnapshot? _darwinAcl;
    private CancellationTokenSource? _darwinAclStop;
    private string? _darwinAclProblem;
    private bool _darwinAclBusy;
    private int _darwinAclGeneration;

    private void OpenDarwinAcl()
    {
        if (!OperatingSystem.IsMacOS()) { _status = "Extended ACL inspection requires macOS."; return; }
        if (_properties is not { } facts || _propertiesSource is not { } source || _propertiesPath is not { } path)
        { _status = "Read the entry first, then press L to inspect its access rules."; return; }
        if (facts.Stat.IsLink || source.Kind is not (EntryKind.File or EntryKind.Directory))
        { _status = "A link or special entry is not an admitted ACL target."; return; }
        // The path's refusal stats it: read off the loop, and the page opens when it passes, while the properties it was
        // asked from is still the page in front (review round 3, pages #3).
        var identity = facts.Stat.Identity;
        WhenPathAllowed(path, PageAsNow(), () => OpenDarwinAclAllowed(source, identity, path));
    }

    private void OpenDarwinAclAllowed(ItemRef source, FileIdentity identity, string path)
    {
        CloseDarwinAcl();
        _page = Page.DarwinAclInspect;
        _detailOffset = 0;
        _darwinAclBusy = true;
        _darwinAclProblem = null;
        int generation = ++_darwinAclGeneration;
        var stop = _darwinAclStop = new CancellationTokenSource();
        _ = CaptureDarwinAclAsync(source, identity, path, generation, stop);
    }

    private async Task CaptureDarwinAclAsync(ItemRef source, FileIdentity identity, string path, int generation,
        CancellationTokenSource stop)
    {
        PermissionSnapshot? captured = null;
        string? problem = null;
        try
        {
            captured = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                ct => DarwinAclInspection.Capture(source, identity, ct), stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.DarwinAclInspect) || generation != _darwinAclGeneration)
            { stop.Dispose(); return; }
            _darwinAcl = captured;
            _darwinAclProblem = problem ?? captured?.BindingProblem ??
                (captured is null ? "The selected object's ACL could not be read." : null);
            _darwinAclBusy = false;
            if (ReferenceEquals(_darwinAclStop, stop)) _darwinAclStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, stop.Dispose)) stop.Dispose();
    }

    private void DarwinAclInspectKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        switch (key.Key)
        {
            case "Escape": CloseDarwinAcl(); return;
            case "R": OpenDarwinAcl(); return;
            case "PageDown": _detailOffset += Math.Max(1, _height - 6); return;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - Math.Max(1, _height - 6)); return;
            case "Down": _detailOffset++; return;
            case "Up": _detailOffset = Math.Max(0, _detailOffset - 1); return;
        }
    }

    private void CloseDarwinAcl()
    {
        ++_darwinAclGeneration;
        CancelWork(_darwinAclStop);
        _darwinAclStop = null;
        _darwinAcl = null;
        _darwinAclProblem = null;
        _darwinAclBusy = false;
        Become(Page.DarwinAclInspect, Page.Properties);
    }

    private void DrawDarwinAclInspect(TerminalFrame frame)
    {
        frame.Put(0, 0, "=^.^=  ACCESS RULES / MAC", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "ORIGINAL  " + TerminalText.TailCell(TerminalText.PathEvidence(_propertiesPath ?? ""), Math.Max(10, _width - 11)),
            tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(string, FrameTone)>
        {
            ("Exact original path  " + TerminalText.PathEvidence(_propertiesPath ?? ""), FrameTone.Target),
        };
        if (_darwinAcl is { } snapshot)
        {
            if (snapshot.Binding is { } binding)
            {
                details.Add(("Binding  " + TerminalText.Evidence(binding.FileSystem) + "  ·  " +
                    TerminalText.Evidence(binding.Identity.Object.ToString()), FrameTone.Muted));
                details.Add(("Mode  " + (snapshot.Mode.Value is { } bits ? ModeOctal(bits) + "  " + ModeRights(bits) :
                    TerminalText.Evidence(snapshot.Mode.Reason ?? snapshot.Mode.Status.ToString())), FrameTone.Default));
                details.Add(("Owner UID  " + TerminalText.Evidence(snapshot.Owner.Value?.Id ?? "unavailable") +
                    "  ·  Group GID  " + TerminalText.Evidence(snapshot.Group.Value?.Id ?? "unavailable"), FrameTone.Muted));
                if (snapshot.Access.Status == PermissionReadStatus.Absent)
                    details.Add(("No extended ACL. Mode bits govern access.", FrameTone.Muted));
                else if (snapshot.Access is { Status: PermissionReadStatus.Present, Value.Acl: DarwinAcl acl })
                {
                    details.Add(($"ORDERED EXTENDED ACL  ·  {Many(acl.Entries.Length, "rule")}", FrameTone.Accent));
                    if (acl.Entries.IsEmpty) details.Add(("The ACL is present but has no rules.", FrameTone.Muted));
                    for (int i = 0; i < acl.Entries.Length; i++)
                    {
                        DarwinAce rule = acl.Entries[i];
                        details.Add(($"{UiCount(i + 1)}. {rule.Kind.ToString().ToUpperInvariant()}  " +
                            DescribeDarwinPrincipal(rule.Principal), rule.Kind == DarwinAceKind.Deny ? FrameTone.Warning :
                            rule.Kind == DarwinAceKind.Opaque ? FrameTone.Warning : FrameTone.Target));
                        details.Add(("    Rights  " + DescribeDarwinRights(rule.Rights,
                            binding.Identity.Kind == PermissionObjectKind.Directory), FrameTone.Default));
                        details.Add(("    Inheritance  " + DescribeDarwinFlags(rule.Flags), FrameTone.Muted));
                    }
                    details.Add(("Stored order and inheritance flags matter. Mode bits also apply.", FrameTone.Muted));
                }
                else details.Add(("Extended ACL unavailable  " + TerminalText.Evidence(
                    snapshot.Access.Reason ?? snapshot.Access.Status.ToString()), FrameTone.Warning));
            }
            else details.Add(("Original binding unavailable  " + TerminalText.Evidence(
                _darwinAclProblem ?? "Read Properties again before inspecting this path."), FrameTone.Warning));
        }
        else details.Add((TerminalText.Evidence(_darwinAclProblem ?? "Reading the selected object's ACL…"),
            _darwinAclProblem is null ? FrameTone.Muted : FrameTone.Warning));
        DrawDetails(frame, details, 3, _height - 2);
        frame.Put(_height - 2, 0, _darwinAclBusy ? "Reading without changing this object…" :
            "Read-only snapshot. R rechecks the same listed identity.", tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, FitKeys(_width,
            "R Read again   Up/Down & PgUp/PgDn Scroll   Esc Properties",
            "R Again  Up/Down PgUp/PgDn Scroll  Esc Properties",
            "R Again  Up/Down Scroll  Esc Properties"), tone: FrameTone.Accent);
    }

    private static string DescribeDarwinRights(uint rights, bool directory)
    {
        string[] labels = ["", directory ? "list" : "read", directory ? "add file" : "write",
            directory ? "search" : "execute", "delete", directory ? "add folder" : "append", "delete child",
            "read attrs", "write attrs", "read xattrs", "write xattrs", "read security", "write security", "change owner"];
        var names = new List<string>();
        uint known = 1u << 20;
        for (int bit = 1; bit < labels.Length; bit++)
        {
            uint mask = 1u << bit;
            known |= mask;
            if ((rights & mask) != 0) names.Add(labels[bit]);
        }
        if ((rights & (1u << 20)) != 0) names.Add("synchronize");
        if ((rights & ~known) != 0) names.Add($"other 0x{rights & ~known:X8}");
        return (names.Count == 0 ? "none recognized" : string.Join(", ", names)) + $"  [0x{rights:X8}]";
    }

    private static string DescribeDarwinPrincipal(Principal principal)
    {
        string id = TerminalText.Evidence(principal.Id);
        // Darwin's well-known everyone UUID is stable; retain its exact identity for review.
        return principal.Kind == PrincipalKind.DarwinUuid &&
            principal.Id.Equals("abcdefab-cdef-abcd-efab-cdef0000000c", StringComparison.OrdinalIgnoreCase)
            ? "everyone  ·  " + id : id;
    }

    private static string DescribeDarwinFlags(uint flags)
    {
        var names = new List<string> { (flags & 0x10) != 0 ? "inherited" : "explicit" };
        if ((flags & 0x20) != 0) names.Add("files inherit");
        if ((flags & 0x40) != 0) names.Add("folders inherit");
        if ((flags & 0x80) != 0) names.Add("limit inheritance");
        if ((flags & 0x100) != 0) names.Add("inherit only");
        if ((flags & ~0x1ffu) != 0) names.Add($"other 0x{flags & ~0x1ffu:X8}");
        return string.Join(", ", names) + $"  ·  ACE flags 0x{flags:X8}";
    }
}
