using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Permissions;
using FileCat.Core.Resources;
using FileCat.Core.Threading;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private LinuxAclGrantReview? _linuxAcl;
    private CancellationTokenSource? _linuxAclStop;
    private string? _linuxAclProblem;
    private bool _linuxAclBusy;
    private int _linuxAclGeneration;
    private bool _linuxAclGroup;
    private bool _linuxAclDefault;
    private bool _linuxAclRemoveNamed;
    private byte _linuxAclRights;
    /// <summary>Whether the prepared change came from the rule form (N, U, D) rather than from the ACL page itself (X).</summary>
    private bool _linuxAclFromForm;

    private void OpenLinuxAcl()
    {
        if (!OperatingSystem.IsLinux()) { _status = "POSIX ACL inspection is qualified on Linux only."; return; }
        if (_properties is not { } facts || _propertiesSource is not { } source || _propertiesPath is not { } path)
        { _status = "Read the entry first, then press L to inspect its ACLs."; return; }
        if (facts.Stat.IsLink || source.Kind is not (EntryKind.File or EntryKind.Directory))
        { _status = "A link or special entry is not an admitted ACL target."; return; }
        // The path's refusal stats it: read off the loop, and the page opens when it passes, while the properties it was
        // asked from is still the page in front (review round 3, pages #3).
        var identity = facts.Stat.Identity;
        WhenPathAllowed(path, PageAsNow(), () => OpenLinuxAclAllowed(source, identity, path));
    }

    private void OpenLinuxAclAllowed(ItemRef source, FileIdentity identity, string path)
    {
        CloseLinuxAcl();
        _page = Page.PosixAclInspect;
        _detailOffset = 0;
        _linuxAclBusy = true;
        int generation = ++_linuxAclGeneration;
        var stop = _linuxAclStop = new CancellationTokenSource();
        _ = CaptureLinuxAclAsync(source, identity, path, generation, stop);
    }

    private async Task CaptureLinuxAclAsync(ItemRef source, FileIdentity identity, string path, int generation,
        CancellationTokenSource stop)
    {
        LinuxAclGrantReview? captured = null;
        string? problem = null;
        try
        {
            captured = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                ct => LinuxAclGrantReview.Capture(source, identity, ct), stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
        var review = captured;
        if (!_owner.TryPost(() =>
        {
            // The rule form waits on this read too when Esc returned to it from a review (M-56).
            if (_disposed || !IsLive(page => page is Page.PosixAclInspect or Page.PosixAclGrantForm) ||
                generation != _linuxAclGeneration)
            { review?.Dispose(); stop.Dispose(); return; }
            _linuxAcl = review;
            _linuxAclProblem = problem ?? (review is null ? "The original POSIX ACL could not be read." : null);
            _linuxAclBusy = false;
            if (ReferenceEquals(_linuxAclStop, stop)) _linuxAclStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, () => { review?.Dispose(); stop.Dispose(); })) { review?.Dispose(); stop.Dispose(); }
    }

    private void LinuxAclInspectKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        switch (key.Key)
        {
            case "Escape": CloseLinuxAcl(); return;
            case "N": OpenLinuxAclGrantForm(isDefault: false); return;
            case "U": OpenLinuxAclGrantForm(isDefault: false, removeNamed: true); return;
            case "D": OpenLinuxAclGrantForm(isDefault: true); return;
            case "X": OpenLinuxAclRemove(); return;
            case "R": CloseLinuxAcl(); RefreshProperties(); return;
            case "PageDown": _detailOffset += Math.Max(1, _height - 6); return;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - Math.Max(1, _height - 6)); return;
            case "Down": _detailOffset++; return;
            case "Up": _detailOffset = Math.Max(0, _detailOffset - 1); return;
        }
    }

    private void OpenLinuxAclGrantForm(bool isDefault, bool removeNamed = false)
    {
        if (_linuxAcl is not { IsCaptured: true, Refusal: null } review)
        { _linuxAclProblem = _linuxAcl?.Refusal ?? "Read the ACL again before adding a rule."; return; }
        if (isDefault && review.Snapshot.Binding?.Identity.Kind != PermissionObjectKind.Directory)
        { _linuxAclProblem = "Default ACL rules require a bound directory."; return; }
        if (isDefault && review.DefaultStatus is not (PermissionReadStatus.Absent or PermissionReadStatus.Present) ||
            isDefault && review.DefaultStatus == PermissionReadStatus.Present && review.DefaultRows.IsEmpty)
        { _linuxAclProblem = "The original directory default ACL could not be established."; return; }
        if (removeNamed && !review.BeforeRows.Any(row => row.Tag is PosixAclTag.NamedUser or PosixAclTag.NamedGroup))
        { _linuxAclProblem = "No named access rule exists on this bound object."; return; }
        _page = Page.PosixAclGrantForm;
        _detailOffset = 0;
        _linuxAclProblem = null;
        _linuxAclGroup = false;
        _linuxAclDefault = isDefault;
        _linuxAclRemoveNamed = removeNamed;
        _linuxAclRights = 4;
        _field.Set("", 10);
    }

    private void OpenLinuxAclRemove()
    {
        if (_linuxAcl is not { IsCaptured: true, Refusal: null } review ||
            review.Snapshot.Binding?.Identity.Kind != PermissionObjectKind.Directory ||
            review.DefaultStatus != PermissionReadStatus.Present || review.DefaultRows.IsEmpty)
        { _linuxAclProblem = "Select a bound directory with a readable default ACL to remove."; return; }
        if (_propertiesPath is not { } path) return;
        _linuxAcl = null;
        _linuxAclBusy = true;
        _linuxAclProblem = null;
        _linuxAclFromForm = false;
        int generation = _linuxAclGeneration;
        var stop = _linuxAclStop = new CancellationTokenSource();
        _ = PrepareLinuxAclRemoveAsync(review, path, generation, stop);
    }

    private async Task PrepareLinuxAclRemoveAsync(LinuxAclGrantReview review, string path, int generation,
        CancellationTokenSource stop)
    {
        string? problem = null;
        try
        {
            await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                ct => { review.PrepareRemoveDefault(ct); return true; }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
        bool prepared = review.IsPrepared;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.PosixAclInspect) || generation != _linuxAclGeneration)
            { review.Dispose(); stop.Dispose(); return; }
            _linuxAcl = review;
            _linuxAclBusy = false;
            _linuxAclProblem = problem;
            if (prepared) { EntryOf(Page.PosixAclInspect)!.DetailOffset = 0; Become(Page.PosixAclInspect, Page.PosixAclGrantReview); }
            if (ReferenceEquals(_linuxAclStop, stop)) _linuxAclStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, () => { review.Dispose(); stop.Dispose(); })) { review.Dispose(); stop.Dispose(); }
    }

    private void LinuxAclGrantFormKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            // The ACL page shows the captured ACL, which a preparation (or the read after a review) holds while it runs: Esc
            // then cancels it and reads the ACL again, instead of leaving that page on "Reading…" (M-71).
            if (_linuxAclBusy || _linuxAcl is not { IsCaptured: true })
            {
                OpenLinuxAcl();
                if (VisiblePage == Page.PosixAclGrantForm) CloseLinuxAcl(); // The entry could not be read again.
                return;
            }
            _page = Page.PosixAclInspect;
            _linuxAclProblem = null;
            return;
        }
        if (_linuxAclBusy || _linuxAcl is not { IsCaptured: true, Refusal: null }) return;
        if (key == new KeyChord("Tab", KeyMods.None) || key == new KeyChord("Tab", KeyMods.Shift))
        { _linuxAclGroup = !_linuxAclGroup; _linuxAclProblem = null; return; }
        if (!_linuxAclRemoveNamed && key == new KeyChord("Up", KeyMods.None))
        { _linuxAclRights = (byte)((_linuxAclRights + 1) & 7); _linuxAclProblem = null; return; }
        if (!_linuxAclRemoveNamed && key == new KeyChord("Down", KeyMods.None))
        { _linuxAclRights = (byte)((_linuxAclRights + 7) & 7); _linuxAclProblem = null; return; }
        if (key == new KeyChord("Enter", KeyMods.None)) { PrepareLinuxAclGrant(); return; }
        if (Edit(key, text)) _linuxAclProblem = null;
    }

    private void PrepareLinuxAclGrant()
    {
        if (_linuxAcl is not { } review || _propertiesPath is not { } path) return;
        string id = FieldText;
        if (id.Length is < 1 or > 10 || !id.All(char.IsAsciiDigit) || !uint.TryParse(id, out uint value) || value == uint.MaxValue)
        { _linuxAclProblem = "Enter a numeric UID or GID from 0 to 4294967294."; return; }
        _linuxAcl = null;
        _linuxAclBusy = true;
        _linuxAclProblem = null;
        _linuxAclFromForm = true;
        int generation = _linuxAclGeneration;
        var stop = _linuxAclStop = new CancellationTokenSource();
        _ = PrepareLinuxAclGrantAsync(review, id, _linuxAclGroup, _linuxAclRights, _linuxAclDefault,
            _linuxAclRemoveNamed, path, generation, stop);
    }

    private async Task PrepareLinuxAclGrantAsync(LinuxAclGrantReview review, string id, bool group, byte rights, bool isDefault,
        bool removeNamed, string path, int generation, CancellationTokenSource stop)
    {
        string? problem = null;
        try
        {
            await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                ct => { if (removeNamed) review.PrepareRemoveAccess(id, group, ct);
                    else review.Prepare(id, group, rights, ct, isDefault); return true; }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
        bool prepared = review.IsPrepared;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.PosixAclGrantForm) || generation != _linuxAclGeneration)
            { review.Dispose(); stop.Dispose(); return; }
            _linuxAcl = review;
            _linuxAclBusy = false;
            _linuxAclProblem = problem;
            if (prepared) { EntryOf(Page.PosixAclGrantForm)!.DetailOffset = 0; Become(Page.PosixAclGrantForm, Page.PosixAclGrantReview); }
            if (ReferenceEquals(_linuxAclStop, stop)) _linuxAclStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, () => { review.Dispose(); stop.Dispose(); })) { review.Dispose(); stop.Dispose(); }
    }

    private void LinuxAclGrantReviewKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        if (key.Key == "Escape") { ReturnFromLinuxAclReview(); return; }
        switch (key.Key)
        {
            case "PageDown": _detailOffset += Math.Max(1, _height - 6); return;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - Math.Max(1, _height - 6)); return;
            case "Down": _detailOffset++; return;
            case "Up": _detailOffset = Math.Max(0, _detailOffset - 1); return;
        }
        if (key.Key != "Y" || !CanAccept || _linuxAcl is not { IsPrepared: true } review) return;
        lock (_admission)
        {
            if (_exitWhenIdle || _foregroundLost)
            { _linuxAclProblem = "The session is closing; no ACL change was submitted."; return; }
            try
            {
                var job = review.Submit(_jobs);
                CloseLinuxAcl(Page.Panels);
                _status = $"{job.ShortId} {(review.IsRemoval ? "default ACL removal" :
                    review.IsDefaultRule ? "default ACL rule" : review.IsNamedRemoval ? "access ACL removal" :
                    "access ACL rule")} accepted; F12 shows its journaled outcome.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                CloseLinuxAcl(Page.Panels);
                _status = "ACL change was not admitted: " + ex.Message;
            }
        }
    }

    /// <summary>
    /// Esc on the review goes back one level (M-56): to the rule form it came from, with the id typed and the kind, rights
    /// and scope chosen, or to the ACL page for a default ACL removal. A prepared review cannot be prepared again, so the
    /// object is read again; the form shows at once and takes keys when the read lands.
    /// </summary>
    private void ReturnFromLinuxAclReview()
    {
        string typed = FieldText;
        bool fromForm = _linuxAclFromForm, group = _linuxAclGroup, isDefault = _linuxAclDefault, removeNamed = _linuxAclRemoveNamed;
        byte rights = _linuxAclRights;
        OpenLinuxAcl();
        if (VisiblePage == Page.PosixAclGrantReview) { CloseLinuxAcl(); return; } // The entry could not be read again.
        if (VisiblePage != Page.PosixAclInspect || !fromForm) return;
        _page = Page.PosixAclGrantForm;
        _linuxAclGroup = group;
        _linuxAclDefault = isDefault;
        _linuxAclRemoveNamed = removeNamed;
        _linuxAclRights = rights;
        _field.Set(typed, 10);
    }

    private void CloseLinuxAcl(Page returnPage = Page.Properties)
    {
        ++_linuxAclGeneration;
        CancelWork(_linuxAclStop);
        _linuxAclStop = null;
        _linuxAcl?.Dispose();
        _linuxAcl = null;
        _linuxAclBusy = false;
        _linuxAclProblem = null;
        _linuxAclDefault = false;
        _linuxAclRemoveNamed = false;
        ClosePage(page => page is Page.PosixAclInspect or Page.PosixAclGrantForm or Page.PosixAclGrantReview, returnPage);
    }

    private void DrawLinuxAclInspect(TerminalFrame frame)
    {
        frame.Put(0, 0, "=^.^=  POSIX ACLs / LINUX", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "ORIGINAL  " + TerminalText.TailCell(TerminalText.PathEvidence(_propertiesPath ?? ""), Math.Max(10, _width - 11)),
            tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(string, FrameTone)>
        {
            ("Exact original path  " + TerminalText.PathEvidence(_propertiesPath ?? ""), FrameTone.Target),
        };
        if (_linuxAcl is { } review)
        {
            details.Add(($"Binding  {TerminalText.Evidence(review.Snapshot.Binding?.FileSystem ?? "unavailable")}  ·  " +
                TerminalText.Evidence(review.Snapshot.Binding?.Identity.Object.ToString() ?? "unavailable"), FrameTone.Muted));
            details.Add(($"Mode  {AclOctal(review.BeforeMode)}  ·  access mask {ObservedAclMask(review, false)}", FrameTone.Default));
            details.Add((review.Snapshot.Access.Status == PermissionReadStatus.Absent
                ? "No extended access ACL; these base entries come from mode bits."
                : "Current access entries · effective rights include the mask:", FrameTone.Muted));
            foreach (var row in review.BeforeRows)
            {
                byte effective = PosixEffective(row, review.BeforeMask);
                string label = AclLabel(row);
                details.Add(($"{label,-18} {AclRights(row.Rights)}" +
                    (effective != row.Rights ? $"  {TerminalText.Arrow} effective {AclRights(effective)}" : ""),
                    row.Tag == PosixAclTag.Mask ? FrameTone.Warning : FrameTone.Default));
            }
            if (review.Snapshot.Binding?.Identity.Kind == PermissionObjectKind.Directory)
            {
                details.Add(("DEFAULT ACL / FUTURE CHILDREN", FrameTone.Accent));
                if (review.DefaultStatus == PermissionReadStatus.Absent)
                    details.Add(("No default ACL. New children use the creating process's mode and umask.", FrameTone.Muted));
                else if (review.DefaultStatus == PermissionReadStatus.Present && review.DefaultRows.IsEmpty)
                    details.Add(("A default ACL exists in an unsupported format.", FrameTone.Warning));
                else if (review.DefaultStatus == PermissionReadStatus.Present)
                {
                    byte mask = review.DefaultRows.FirstOrDefault(row => row.Tag == PosixAclTag.Mask,
                        new(PosixAclTag.Mask, 7, null)).Rights;
                    foreach (var row in review.DefaultRows)
                    {
                        byte effective = PosixEffective(row, mask);
                        details.Add(($"default:{AclLabel(row),-18} {AclRights(row.Rights)}" +
                            (effective != row.Rights ? $"  {TerminalText.Arrow} effective {AclRights(effective)}" : ""),
                            row.Tag == PosixAclTag.Mask ? FrameTone.Warning : FrameTone.Default));
                    }
                    details.Add(("Default rules affect new children; existing children are unchanged.", FrameTone.Muted));
                }
                else details.Add(("Default ACL unavailable  " + TerminalText.Evidence(
                    review.Snapshot.Defaults.Reason ?? review.DefaultStatus.ToString()), FrameTone.Warning));
            }
            if (review.Refusal is { } refusal) details.Add(("Change unavailable  " + TerminalText.Evidence(refusal), FrameTone.Warning));
            else if (!review.IsCaptured) details.Add(("The bound capture expired. R reads the original object again.", FrameTone.Warning));
            else details.Add(((review.Snapshot.Binding?.Identity.Kind == PermissionObjectKind.Directory
                ? "N adds access; D adds defaults; X removes default inheritance."
                : "N adds one named access rule on this bound ext4 object.") +
                (review.BeforeRows.Any(row => row.Tag is PosixAclTag.NamedUser or PosixAclTag.NamedGroup)
                    ? " U removes one named access rule." : ""), FrameTone.Target));
            if (_linuxAclProblem is { } problem) details.Add((TerminalText.Evidence(problem), FrameTone.Warning));
        }
        else details.Add((TerminalText.Evidence(_linuxAclProblem ?? "Reading the bound access ACL" + TerminalGlyphs.Ellipsis),
            _linuxAclProblem is null ? FrameTone.Muted : FrameTone.Warning));
        DrawDetails(frame, details, 3, _height - 2);
        bool folder = _linuxAcl?.Snapshot.Binding?.Identity.Kind == PermissionObjectKind.Directory;
        bool removableDefaults = _linuxAcl is { DefaultStatus: PermissionReadStatus.Present } current &&
            !current.DefaultRows.IsEmpty;
        bool removableAccess = _linuxAcl?.BeforeRows.Any(row => row.Tag is PosixAclTag.NamedUser or PosixAclTag.NamedGroup) == true;
        frame.Put(_height - 2, 0, _linuxAclBusy ? "Reading without changing this object…" :
            _width < 70 ? "Access: this inode. Defaults: future children."
                : "Access rules affect this inode; default rules affect future children.",
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, LinuxAclKeyRow(_width, _linuxAcl is { IsCaptured: true, Refusal: null }, folder, removableDefaults,
            removableAccess), tone: FrameTone.Accent);
    }

    /// <summary>
    /// The ACL page's key row: each remove key says what it removes, access or default rules, at every width the page
    /// draws (L-64); "U Remove … X Remove" left that to guesswork.
    /// </summary>
    internal static string LinuxAclKeyRow(int width, bool captured, bool folder, bool removableDefaults, bool removableAccess) =>
        captured
            ? folder
                ? removableDefaults
                    ? removableAccess
                        ? FitKeysAsWritten(width, "N Add access   U Remove access   D Add default   X Remove default   Up/Down Scroll   R Again   Esc",
                            "N Add access  U Remove access  D Add default  X Remove default  R  Esc",
                            "N Add  U Remove access  D Default  X Remove default  R  Esc")
                        : FitKeysAsWritten(width, "N Add access   D Add default   X Remove default   Up/Down Scroll   R Again   Esc",
                            "N Add  D Default  X Remove default  Up/Down  R  Esc")
                    : removableAccess
                        ? FitKeysAsWritten(width, "N Add access   U Remove access   D Add default   Up/Down Scroll   R Again   Esc",
                            "N Add  U Remove access  D Default  Up/Down  R  Esc")
                        : FitKeysAsWritten(width, "N Access rule   D Add default   Up/Down Scroll   R Again   Esc Properties",
                            "N Access  D Default  Up/Down  R Again  Esc")
                : removableAccess
                    ? FitKeysAsWritten(width, "N Add access   U Remove access   Up/Down Scroll   R Again   Esc Properties",
                        "N Add  U Remove access  Up/Down  R  Esc")
                    : FitKeysAsWritten(width, "N Add access rule   Up/Down & PgUp/PgDn Scroll   R Read again   Esc Properties",
                        "N Add  Up/Down Scroll  R Again  Esc Properties")
            : FitKeysAsWritten(width, "Up/Down & PgUp/PgDn Scroll   R Read again   Esc Properties",
                "Up/Down Scroll  R Again  Esc Properties");

    private void DrawLinuxAclGrantForm(TerminalFrame frame)
    {
        frame.Put(0, 0, _linuxAclRemoveNamed ? "=^.^=  EXT4 / REMOVE ACCESS RULE" :
            _linuxAclDefault ? "=^.^=  EXT4 / ADD DEFAULT RULE" : "=^.^=  EXT4 / ADD ACCESS RULE", true,
            tone: FrameTone.Accent);
        frame.Put(1, 0, "ORIGINAL  " + TerminalText.TailCell(TerminalText.PathEvidence(_propertiesPath ?? ""), Math.Max(10, _width - 11)),
            tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        if (_linuxAcl is { } review)
        {
            int count = _linuxAclDefault ? review.DefaultRows.Length : review.BeforeRows.Length;
            // One entry, or several (L-63).
            string kind = _linuxAclDefault ? "default" : "access";
            frame.Put(4, 0, $"Bound ext4 object  ·  {UiCount(count)} current {kind} {(count == 1 ? "entry" : "entries")}",
                tone: FrameTone.Default);
            frame.Put(5, 0, $"Mode {AclOctal(review.BeforeMode)}  ·  current mask {ObservedAclMask(review, _linuxAclDefault)}", tone: FrameTone.Muted);
        }
        frame.Put(7, 0, "IDENTITY  Tab switches named user / named group", tone: FrameTone.Accent);
        frame.Put(8, 0, _linuxAclGroup ? "    Named user       > Named group" : "  > Named user         Named group",
            tone: FrameTone.Target);
        frame.Put(10, 0, _linuxAclRemoveNamed ? "RULE  Enter the exact UID or GID shown in the access ACL." :
            $"RIGHTS  Up/Down cycles  {AclRights(_linuxAclRights)} ({_linuxAclRights})", tone: FrameTone.Accent);
        frame.Put(11, 0, _linuxAclRemoveNamed ? "One named access entry is removed; base entries remain." :
            "0=---  1=--x  2=-w-  3=-wx  4=r--  5=r-x  6=rw-  7=rwx", tone: FrameTone.Muted);
        if (_height >= 22)
        {
            frame.Put(13, 0, "   /\\_/\\", tone: FrameTone.Accent);
            frame.Put(14, 0, _linuxAclDefault ? "  ( o.o )  Future children. One default rule." :
                _linuxAclRemoveNamed ? "  ( o.o )  One inode. One named rule goes." :
                "  ( o.o )  One inode. One access rule.", tone: FrameTone.Muted);
            frame.Put(15, 0, "   > ^ <   Review the mask before Y.", tone: FrameTone.Muted);
        }
        if (_linuxAclProblem is { } problem)
            frame.Put(_height - 6, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        if (!_linuxAclBusy && _linuxAcl is { IsCaptured: true, Refusal: null })
            PutField(frame, _height - 5, _linuxAclGroup ? "Numeric GID > " : "Numeric UID > ");
        else frame.Put(_height - 5, 0, _linuxAclBusy ? "Preparing the bound ACL…" :
            "Reopen L from Properties to read the original ACL again.", tone: FrameTone.Warning);
        frame.Put(_height - 3, 0, _width < 70
            ? "Use numeric ID (id/getent); names can change or vanish."
            : "Use a numeric ID from id/getent; names may change or be unavailable.",
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 2, 0, _width < 70
            ? _linuxAclDefault ? "Default rule only; existing children unchanged."
                : "Access rule only; defaults and children unchanged."
            : _linuxAclDefault
                ? "One default rule; this directory and existing children stay unchanged."
                : _linuxAclRemoveNamed ? "Only this inode's access ACL changes; defaults and children stay unchanged."
                : "One access rule; directory defaults and descendants stay unchanged.",
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, _linuxAclRemoveNamed ? "Tab Kind   Enter Review   Esc ACL" :
            "Tab Kind   Up/Down Rights   Enter Review   Esc ACL", tone: FrameTone.Accent);
    }

    private void DrawLinuxAclGrantReview(TerminalFrame frame)
    {
        var review = _linuxAcl;
        frame.Put(0, 0, review?.IsRemoval == true ? "=^.^=  REVIEW REMOVE DEFAULT ACL" :
            review?.IsNamedRemoval == true ? "=^.^=  REVIEW REMOVE ACCESS RULE" :
            review?.IsDefaultRule == true ? "=^.^=  REVIEW EXT4 DEFAULT RULE" :
            "=^.^=  REVIEW EXT4 ACCESS RULE", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "ORIGINAL  " + TerminalText.TailCell(TerminalText.PathEvidence(_propertiesPath ?? ""), Math.Max(10, _width - 11)),
            tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(string, FrameTone)>
        {
            ("Exact original path  " + TerminalText.PathEvidence(_propertiesPath ?? ""), FrameTone.Target),
        };
        if (review?.IsRemoval == true)
            details.Add(("Effect  New children stop inheriting this directory's default ACL.", FrameTone.Warning));
        else
        {
            details.Add(($"Named {(review?.GrantedPrincipal?.Kind == PrincipalKind.UnixGroup ? "group GID" : "user UID")}  " +
                TerminalText.Evidence(review?.GrantedPrincipal?.Id ?? "unavailable"), FrameTone.Target));
            details.Add(($"{(review?.IsNamedRemoval == true ? "Remove" : "Requested")}  {AclRights(review?.GrantedRights)}  ·  " +
                $"effective {(review?.IsNamedRemoval == true ? "before" : "after")} mask {AclRights(review?.EffectiveRights)}", FrameTone.Default));
        }
        details.Add(($"{(review?.IsDefaultRule == true ? "Default" : "Access")} entries  {review?.RuleBeforeRows.Length} before {TerminalText.Arrow} {review?.ExpectedRows.Length} after", FrameTone.Default));
        details.Add(($"Mask  {ObservedAclMask(review, review?.IsDefaultRule == true)} before {TerminalText.Arrow} " +
            (review?.IsRemoval == true ? "none" : AclRights(review?.ExpectedMask)) + " after", FrameTone.Default));
        details.Add(($"Mode  {AclOctal(review?.BeforeMode)} before {TerminalText.Arrow} {AclOctal(review?.ExpectedMode)} after", FrameTone.Default));
        details.Add((review?.IsDefaultRule == true
            ? "Scope  Directory default ACL; future children only, no existing child"
            : "Scope  This inode's access ACL; no directory default or child ACL", FrameTone.Muted));
        details.Add((review?.IsRemoval == true
            ? "Check  Mount, inode, owner, security revision before removexattr"
            : "Check  Mount, inode, owner, security revision before setxattr", FrameTone.Muted));
        details.Add(("Receipt  Private journal + native read-back of this object", FrameTone.Muted));
        if (review?.Snapshot.Binding?.LinkCount is { } links and > 1)
            details.Add(($"This inode has {UiCount(links)} hard links. All names share this ACL.", FrameTone.Warning));
        if (review?.BeforeMode is { } before && review.ExpectedMode is { } after && (before & 0xc00 & ~after) != 0)
            details.Add((SetIdBits(before & ~after) + " will be cleared on this object.", FrameTone.Warning));
        DrawDetails(frame, details, 3, _height - 3);
        frame.Put(_height - 3, 0, _linuxAclProblem is { } problem ? TerminalText.Evidence(problem) :
            "Y submits this bound rule; Esc writes nothing.", limit: _width, tone: FrameTone.Warning);
        frame.Put(_height - 2, 0, "Up/Down and PgUp/PgDn scroll the full ID and original path.",
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Y Apply   Up/Down Evidence   Esc Back", tone: FrameTone.Accent);
    }

    private static byte PosixEffective(PosixAclEntry row, byte mask) =>
        row.Tag is PosixAclTag.NamedUser or PosixAclTag.NamedGroup or PosixAclTag.OwningGroup
            ? (byte)(row.Rights & mask) : row.Rights;

    private static string AclLabel(PosixAclEntry row) => row.Tag switch
    {
        PosixAclTag.Owner => "owner::",
        PosixAclTag.NamedUser => "user:" + row.Principal?.Id,
        PosixAclTag.OwningGroup => "group::",
        PosixAclTag.NamedGroup => "group:" + row.Principal?.Id,
        PosixAclTag.Mask => "mask::",
        PosixAclTag.Other => "other::",
        _ => "unknown:",
    };

    private static string ObservedAclMask(LinuxAclGrantReview? review, bool isDefault)
    {
        if (review is null) return "???";
        var mask = (isDefault ? review.DefaultRows : review.BeforeRows).FirstOrDefault(row => row.Tag == PosixAclTag.Mask);
        return mask.Tag == PosixAclTag.Mask ? AclRights(mask.Rights) : "none";
    }

    private static string AclRights(byte? bits) => bits is { } value
        ? new string([(value & 4) != 0 ? 'r' : '-', (value & 2) != 0 ? 'w' : '-', (value & 1) != 0 ? 'x' : '-'])
        : "???";
    private static string AclOctal(ushort? bits) => bits is { } value ? Convert.ToString(value, 8)!.PadLeft(4, '0') : "????";
}
