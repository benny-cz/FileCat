using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Resources;
using FileCat.Core.Threading;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private PermissionSnapshot? _darwinAcl;
    private CancellationTokenSource? _darwinAclStop;
    private LocalizedText? _darwinAclProblem;
    private bool _darwinAclBusy;
    private int _darwinAclGeneration;

    private void OpenDarwinAcl()
    {
        if (!OperatingSystem.IsMacOS()) { _status = PermissionsMsg.ExtendedAclInspectionRequiresMacOSText; return; }
        if (_properties is not { } facts || _propertiesSource is not { } source || _propertiesPath is not { } path)
        { _status = PermissionsMsg.ReadEntryFirstThenPressLText(); return; }
        if (facts.Stat.IsLink || source.Kind is not (EntryKind.File or EntryKind.Directory))
        { _status = PermissionsMsg.LinkSpecialEntryNotAdmittedAclText; return; }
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
        LocalizedText? problem = null;
        try
        {
            captured = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                ct => DarwinAclInspection.Capture(source, identity, ct), stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ErrorText.ForPeople(ex); }
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.DarwinAclInspect) || generation != _darwinAclGeneration)
            { stop.Dispose(); return; }
            _darwinAcl = captured;
            _darwinAclProblem = problem ?? captured?.BindingProblem ??
                (captured is null ? PermissionsMsg.SelectedObjectsAclCouldNotReadText : null);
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
            case "PageDown": _detailOffset += DetailStep(_height - 6); return;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - DetailStep(_height - 6)); return;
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
        PutPermissionsHead(frame, PermissionsMsg.MacAclTitleText);
        var details = new List<(TextSegments, FrameTone)>();
        void Say(LocalizedText fact, FrameTone tone) => details.Add((fact.ToSegments(), tone));
        Say(ExactOriginalPath, FrameTone.Target);
        if (_darwinAcl is { } snapshot)
        {
            if (snapshot.Binding is { } binding)
            {
                Say(Dotted(Fmt.Gap(PermissionsMsg.BindingLabelText, TerminalEvidence.OutsideText(binding.FileSystem)),
                    TerminalEvidence.OutsideText(binding.Identity.Object.ToString())), FrameTone.Muted);
                Say(Fmt.Gap(SessionMsg.ModeLabelText, snapshot.Mode.Value is { } bits
                    ? Fmt.Gap(TerminalText.Code(ModeOctal(bits)), TerminalText.Code(ModeRights(bits)))
                    : ObservationProblem(snapshot.Mode.Status, snapshot.Mode.Reason)), FrameTone.Default);
                Say(Dotted(Fmt.Gap(PermissionsMsg.OwnerUidLabelText, KnownOr(snapshot.Owner.Value?.Id)),
                    Fmt.Gap(PermissionsMsg.GroupGidLabelText, KnownOr(snapshot.Group.Value?.Id))), FrameTone.Muted);
                if (snapshot.Access.Status == PermissionReadStatus.Absent)
                    Say(PermissionsMsg.NoExtendedAclModeBitsGovernText, FrameTone.Muted);
                else if (snapshot.Access is { Status: PermissionReadStatus.Present, Value.Acl: DarwinAcl acl })
                {
                    Say(Dotted(PermissionsMsg.OrderedAclHeadingText, PermissionsMsg.RuleCountText(acl.Entries.Length)), FrameTone.Accent);
                    if (acl.Entries.IsEmpty) Say(PermissionsMsg.AclPresentButHasNoRulesText, FrameTone.Muted);
                    for (int i = 0; i < acl.Entries.Length; i++)
                    {
                        DarwinAce rule = acl.Entries[i];
                        details.Add((HintRow.Led(RuleNumber(i + 1) + ". ", Fmt.Gap(DescribeDarwinKind(rule.Kind), DescribeDarwinPrincipal(rule.Principal))),
                            rule.Kind is DarwinAceKind.Deny or DarwinAceKind.Opaque ? FrameTone.Warning : FrameTone.Target));
                        details.Add((HintRow.Indented(4, Fmt.Gap(PermissionsMsg.RightsLabelText, DescribeDarwinRights(rule.Rights,
                            binding.Identity.Kind == PermissionObjectKind.Directory))), FrameTone.Default));
                        details.Add((HintRow.Indented(4, Fmt.Gap(PermissionsMsg.InheritanceLabelText, DescribeDarwinFlags(rule.Flags))), FrameTone.Muted));
                    }
                    Say(PermissionsMsg.StoredOrderInheritanceFlagsMatterModeText, FrameTone.Muted);
                }
                else Say(Fmt.Gap(PermissionsMsg.ExtendedAclUnavailableText,
                    ObservationProblem(snapshot.Access.Status, snapshot.Access.Reason)), FrameTone.Warning);
            }
            else Say(Fmt.Gap(PermissionsMsg.OriginalBindingUnavailableText, _darwinAclProblem ?? PermissionsMsg.ReadPropertiesAgainText), FrameTone.Warning);
        }
        else Say(_darwinAclProblem ?? PermissionsMsg.ReadingSelectedObjectsAclText,
            _darwinAclProblem is null ? FrameTone.Muted : FrameTone.Warning);
        DrawDetails(frame, details, 3, _height - 2);
        frame.Put(_height - 2, 0, _darwinAclBusy ? PermissionsMsg.ReadingWithoutChangingThisObjectText :
            PermissionsMsg.ReadOnlySnapshotRRechecksSameText(), tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, FitKeys(_width,
            PermissionsMsg.RReadAgainUpDownPgUp()), tone: FrameTone.Accent);
    }

    private static LocalizedText DescribeDarwinKind(DarwinAceKind kind) => kind switch
    {
        DarwinAceKind.Allow => PermissionsMsg.RuleAllowsText,
        DarwinAceKind.Deny => PermissionsMsg.RuleDeniesText,
        _ => PermissionsMsg.RuleIsOpaqueText,
    };

    /// <summary>The rights that a rule names, in words, and all of its bits as a number.</summary>
    private static LocalizedText DescribeDarwinRights(uint rights, bool directory)
    {
        // The rights of the bits 1 to 13. The first three and the fifth mean something else for a folder.
        ReadOnlySpan<MacRight> meanings = [directory ? MacRight.List : MacRight.Read, directory ? MacRight.AddFile : MacRight.Write,
            directory ? MacRight.Search : MacRight.Execute, MacRight.Delete, directory ? MacRight.AddFolder : MacRight.Append,
            MacRight.DeleteChild, MacRight.ReadAttributes, MacRight.WriteAttributes, MacRight.ReadExtendedAttributes,
            MacRight.WriteExtendedAttributes, MacRight.ReadSecurity, MacRight.WriteSecurity, MacRight.ChangeOwner];
        var names = new List<LocalizedText>();
        uint known = 1u << 20;
        for (int i = 0; i < meanings.Length; i++)
        {
            uint mask = 1u << (i + 1);
            known |= mask;
            if ((rights & mask) != 0) names.Add(PermissionsMsg.MacRightWordsText(meanings[i]));
        }
        if ((rights & (1u << 20)) != 0) names.Add(PermissionsMsg.MacRightWordsText(MacRight.Synchronize));
        if ((rights & ~known) != 0) names.Add(PermissionsMsg.OtherRightsText("0x" + (rights & ~known).ToString("X8", CultureInfo.InvariantCulture)));
        return Fmt.Gap(names.Count == 0 ? PermissionsMsg.NoRightRecognizedText : Fmt.List(names, ListKind.Plain),
            DisplayMsg.InBracketsText(TerminalText.Code("0x" + rights.ToString("X8", CultureInfo.InvariantCulture))));
    }

    private static LocalizedText DescribeDarwinPrincipal(Principal principal)
    {
        var id = TerminalEvidence.OutsideText(principal.Id);
        // Darwin's well-known everyone UUID is stable; retain its exact identity for review.
        return principal.Kind == PrincipalKind.DarwinUuid &&
            principal.Id.Equals("abcdefab-cdef-abcd-efab-cdef0000000c", StringComparison.OrdinalIgnoreCase)
            ? Dotted(PermissionsMsg.MacEveryoneText, id) : id;
    }

    private static LocalizedText DescribeDarwinFlags(uint flags) => Dotted(PlainList(
        (flags & 0x10) != 0 ? PermissionsMsg.RuleInheritedText : PermissionsMsg.RuleExplicitText,
        (flags & 0x20) != 0 ? PermissionsMsg.FilesInheritText : null,
        (flags & 0x40) != 0 ? PermissionsMsg.FoldersInheritText : null,
        (flags & 0x80) != 0 ? PermissionsMsg.LimitInheritanceText : null,
        (flags & 0x100) != 0 ? PermissionsMsg.InheritOnlyText : null,
        (flags & ~0x1ffu) != 0 ? PermissionsMsg.OtherFlagsText("0x" + (flags & ~0x1ffu).ToString("X8", CultureInfo.InvariantCulture)) : null),
        PermissionsMsg.AceFlagsText("0x" + flags.ToString("X8", CultureInfo.InvariantCulture)));
}
