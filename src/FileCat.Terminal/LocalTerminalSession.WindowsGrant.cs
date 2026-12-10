using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Permissions;
using FileCat.Core.Records;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Platform.Windows.Permissions;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private WindowsAccessGrantReview? _windowsGrant;
    private CancellationTokenSource? _windowsGrantStop;
    private string? _windowsGrantProblem;
    private bool _windowsGrantBusy;
    private int _windowsGrantGeneration;
    private WindowsGrantPreset _windowsGrantPreset;
    private bool _windowsGrantRemoving;

    /// <summary>
    /// What the removal form shows of its own capture (H-16), readable while a preparation owns the review: the DACL a
    /// removal is prepared against, whether the object is a folder, its hard links, the DACL's digest, and whether that
    /// DACL differs from the one the permissions page read.
    /// </summary>
    private sealed record WindowsRemovalList(WindowsDacl Rules, bool Folder, uint? Links, string Digest, bool Changed);

    private WindowsRemovalList? _windowsRemovalList;

    /// <summary>The digest and rule count of the DACL on the permissions page the removal form was opened from.</summary>
    private string? _windowsRemovalReadDigest;
    private int _windowsRemovalReadRules;

    /// <summary>
    /// The rule the list last brought into view, and whether it keeps it there: a new choice does, at any terminal size,
    /// until PgUp or PgDn scrolls the list away from it.
    /// </summary>
    private int _windowsRemovalShown;
    private bool _windowsRemovalFollows;

    private void OpenWindowsAccessGrant(bool remove = false)
    {
        if (_windowsPermission is not { Binding.Identity.Kind:
            FileCat.Core.Permissions.PermissionObjectKind.File or FileCat.Core.Permissions.PermissionObjectKind.Directory } current)
        { _windowsPermissionProblem = "Grant review needs a bound local NTFS file or folder."; return; }
        if (WindowsAccessGrantReview.GrantRefusal(current) is { } refusal)
        { _windowsPermissionProblem = refusal; return; }
        if (remove && current.Access.Value?.Acl is WindowsDacl acl &&
            !acl.Entries.Any(WindowsAccessGrantReview.IsRemovable))
        { _windowsPermissionProblem = "No explicit non-inheriting ALLOW rule is available on this object."; return; }
        if (_windowsProperties?.Summary is not { } properties || _propertiesSource is not { } source ||
            _propertiesPath is not { } path)
        { _windowsPermissionProblem = "Read this object's current properties again before reviewing a grant."; return; }
        CloseWindowsAccessGrant();
        _page = Page.PermissionGrantForm;
        _detailOffset = 0;
        _windowsGrantPreset = WindowsGrantPreset.Read;
        _windowsGrantRemoving = remove;
        if (remove)
        {
            // The form lists the rules of its own capture; what the permissions page read only tells whether they changed.
            _windowsRemovalReadDigest = WindowsAccessGrantReview.DigestOf(current);
            _windowsRemovalReadRules = (current.Access.Value?.Acl as WindowsDacl)?.Entries.Length ?? 0;
        }
        string sid = WindowsAccessGrantReview.CurrentAccountSid ?? "";
        if (remove) _field.Set("", 4);
        else _field.Set(sid, 184, 0, sid.Length);
        _windowsGrantBusy = true;
        int generation = ++_windowsGrantGeneration;
        var stop = _windowsGrantStop = new CancellationTokenSource();
        _ = CaptureWindowsGrantAsync(source, properties, path, generation, stop);
    }

    private async Task CaptureWindowsGrantAsync(ItemRef source, FileDetailsSnapshot properties, string path,
        int generation, CancellationTokenSource stop)
    {
        WindowsAccessGrantReview? captured = null;
        string? problem = null;
        try
        {
            captured = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                ct => WindowsAccessGrantReview.Capture(source, properties, ct), stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
        var review = captured;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.PermissionGrantForm) || generation != _windowsGrantGeneration)
            { review?.Dispose(); stop.Dispose(); return; }
            _windowsGrant = review;
            _windowsGrantProblem = problem ?? review?.Refusal ??
                (review is null ? "The original NTFS object could not be bound." : null);
            _windowsGrantBusy = false;
            if (_windowsGrantRemoving && review is { Refusal: null }) ListWindowsRemovalRules(review);
            if (ReferenceEquals(_windowsGrantStop, stop)) _windowsGrantStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, () => { review?.Dispose(); stop.Dispose(); })) { review?.Dispose(); stop.Dispose(); }
    }

    /// <summary>
    /// The removal form lists the rules of the capture the removal is prepared against (H-16), not the permissions page's
    /// older read, and says when the two differ. Account names are looked up for the rules it can remove first.
    /// </summary>
    private void ListWindowsRemovalRules(WindowsAccessGrantReview review)
    {
        if (review.BeforeDacl is not { Form: WindowsDaclForm.Entries } acl || review.DaclDigest is not { } digest)
        {
            _windowsGrantProblem = "The access rules of this object could not be listed; nothing can be chosen here.";
            return;
        }
        bool changed = _windowsRemovalReadDigest is { } read && !string.Equals(read, digest, StringComparison.Ordinal);
        _windowsRemovalList = new(acl, review.Snapshot.Binding?.Identity.Kind == PermissionObjectKind.Directory,
            review.Snapshot.Binding?.LinkCount, digest, changed);
        RequestWindowsNames(review.Snapshot.Subject.Authority, acl.Entries.Where(WindowsAccessGrantReview.IsRemovable)
            .Concat(acl.Entries).Select(entry => entry.Principal).OfType<Principal>());
    }

    private void WindowsGrantFormKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseWindowsAccessGrant(); return; }
        if (_windowsGrantBusy || _windowsGrant is not { Refusal: null, IsCaptured: true }) return;
        if (_windowsGrantRemoving && key.Mods == KeyMods.None)
        {
            switch (key.Key)
            {
                case "Up": ChooseWindowsRule(-1); return;
                case "Down": ChooseWindowsRule(1); return;
                case "PageDown":
                    _windowsRemovalFollows = false;
                    _detailOffset += Math.Max(1, _detailRows - 1);
                    return;
                case "PageUp":
                    _windowsRemovalFollows = false;
                    _detailOffset = Math.Max(0, _detailOffset - Math.Max(1, _detailRows - 1));
                    return;
            }
        }
        if (!_windowsGrantRemoving && key == new KeyChord("Tab", KeyMods.None))
        {
            _windowsGrantPreset = (WindowsGrantPreset)(((int)_windowsGrantPreset + 1) % 4);
            _windowsGrantProblem = null;
            return;
        }
        if (!_windowsGrantRemoving && key == new KeyChord("Tab", KeyMods.Shift))
        {
            _windowsGrantPreset = (WindowsGrantPreset)(((int)_windowsGrantPreset + 3) % 4);
            _windowsGrantProblem = null;
            return;
        }
        if (key == new KeyChord("Enter", KeyMods.None)) { PrepareWindowsGrant(); return; }
        if (Edit(key, text)) _windowsGrantProblem = null;
    }

    /// <summary>Up and Down choose the previous or next rule the form can remove; the field shows its number.</summary>
    private void ChooseWindowsRule(int step)
    {
        if (_windowsRemovalList is not { } list) return;
        int[] removable = Enumerable.Range(1, list.Rules.Entries.Length)
            .Where(number => WindowsAccessGrantReview.IsRemovable(list.Rules.Entries[number - 1])).ToArray();
        if (removable.Length == 0) return;
        int current = ChosenWindowsRule();
        int next = current == 0 ? removable[0] : step > 0
            ? removable.FirstOrDefault(number => number > current, removable[^1])
            : removable.LastOrDefault(number => number < current, removable[0]);
        _field.Set(RuleNumber(next), 4);
        _windowsGrantProblem = null;
    }

    /// <summary>The number of the listed rule the removal form's field names, or 0.</summary>
    private int ChosenWindowsRule() =>
        _windowsRemovalList is { } list && int.TryParse(FieldText, NumberStyles.None, CultureInfo.InvariantCulture, out int number) &&
        number >= 1 && number <= list.Rules.Entries.Length ? number : 0;

    private void PrepareWindowsGrant()
    {
        if (_windowsGrant is not { } review || _propertiesPath is not { } path) return;
        string input = FieldText;
        WindowsRuleChoice? choice = null;
        if (_windowsGrantRemoving)
        {
            int number = ChosenWindowsRule();
            if (_windowsRemovalList is not { } list || number == 0)
            { _windowsGrantProblem = "Type the number of a rule in the list, or choose one with Up/Down."; return; }
            if (WindowsRuleKept(list.Rules.Entries[number - 1]) is { } kept)
            {
                _windowsGrantProblem = $"Rule {RuleNumber(number)} {kept}; only an explicit ALLOW rule for this " +
                    $"{(list.Folder ? "folder" : "file")} alone can be removed here.";
                return;
            }
            // The choice binds the entry itself, not its number: account, mask, flags, which of the identical entries it is,
            // and the digest of the DACL listed here. The removal never resolves it against another DACL (H-16).
            try { choice = review.Choose(number); }
            catch (NotSupportedException error) { _windowsGrantProblem = error.Message; return; }
        }
        else if (input.Length is < 5 or > 184 || input.Contains(' ') ||
            !input.StartsWith("S-", StringComparison.OrdinalIgnoreCase))
        { _windowsGrantProblem = "Enter a complete SID (S-1-…), or paste one from whoami /user."; return; }
        _windowsGrant = null; // The worker owns the held native binding until its result reaches this loop.
        _windowsGrantBusy = true;
        _windowsGrantProblem = null;
        int generation = _windowsGrantGeneration;
        var stop = _windowsGrantStop = new CancellationTokenSource();
        _ = PrepareWindowsGrantAsync(review, input, choice, _windowsGrantPreset, path, generation, stop);
    }

    private async Task PrepareWindowsGrantAsync(WindowsAccessGrantReview review, string input, WindowsRuleChoice? choice,
        WindowsGrantPreset preset, string path, int generation, CancellationTokenSource stop)
    {
        string? problem = null;
        try
        {
            await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                ct => { if (choice is not null) review.PrepareRemove(choice, ct);
                    else review.Prepare(input, preset, ct); return true; }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
        bool prepared = review.IsPrepared;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.PermissionGrantForm) || generation != _windowsGrantGeneration)
            { review.Dispose(); stop.Dispose(); return; }
            _windowsGrant = review;
            _windowsGrantBusy = false;
            _windowsGrantProblem = problem;
            if (prepared) { EntryOf(Page.PermissionGrantForm)!.DetailOffset = 0; Become(Page.PermissionGrantForm, Page.PermissionGrantReview); }
            if (ReferenceEquals(_windowsGrantStop, stop)) _windowsGrantStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, () => { review.Dispose(); stop.Dispose(); })) { review.Dispose(); stop.Dispose(); }
    }

    private void WindowsGrantReviewKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        if (key.Key == "Escape") { ReturnToWindowsGrantForm(); return; }
        switch (key.Key)
        {
            case "PageDown": _detailOffset += Math.Max(1, _height - 6); return;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - Math.Max(1, _height - 6)); return;
            case "Down": _detailOffset++; return;
            case "Up": _detailOffset = Math.Max(0, _detailOffset - 1); return;
        }
        if (key.Key != "Y" || !CanAccept || _windowsGrant is not { IsPrepared: true } review) return;
        lock (_admission)
        {
            if (_exitWhenIdle || _foregroundLost)
            { _windowsGrantProblem = "The session is closing; no ACL change was submitted."; return; }
            try
            {
                var job = review.Submit(_jobs);
                CloseWindowsPermissionInspection();
                _page = Page.Panels;
                _status = $"{job.ShortId} access rule {(review.IsRemoval ? "removal" : "grant")} accepted; F12 shows its journaled outcome.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                CloseWindowsPermissionInspection();
                _page = Page.Panels;
                _status = "Access rule was not admitted: " + ex.Message;
            }
        }
    }

    /// <summary>
    /// Esc on a review goes back one level (M-56): to the form, with the SID or rule number typed and the rights chosen. A
    /// prepared review cannot be prepared again, so the object is read again; the form takes keys when the read lands.
    /// </summary>
    private void ReturnToWindowsGrantForm()
    {
        string typed = FieldText;
        var preset = _windowsGrantPreset;
        bool remove = _windowsGrantRemoving;
        OpenWindowsAccessGrant(remove);
        if (VisiblePage != Page.PermissionGrantForm) { CloseWindowsAccessGrant(); return; } // It could not be read again.
        _windowsGrantPreset = preset;
        _field.Set(typed, remove ? 4 : 184);
    }

    private void CloseWindowsAccessGrant()
    {
        ++_windowsGrantGeneration;
        CancelWork(_windowsGrantStop);
        _windowsGrantStop = null;
        _windowsGrant?.Dispose();
        _windowsGrant = null;
        _windowsGrantBusy = false;
        _windowsGrantProblem = null;
        _windowsGrantRemoving = false;
        _windowsRemovalList = null;
        _windowsRemovalReadDigest = null;
        _windowsRemovalReadRules = 0;
        _windowsRemovalShown = 0;
        _windowsRemovalFollows = false;
        Become(page => page is Page.PermissionGrantForm or Page.PermissionGrantReview, Page.PermissionInspect);
    }

    private void DrawWindowsGrantForm(TerminalFrame frame)
    {
        if (_windowsGrantRemoving) { DrawWindowsRemovalForm(frame); return; }
        frame.Put(0, 0, "=^.^=  NTFS / ADD ACCESS RULE", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "ORIGINAL  " + TerminalText.TailCell(TerminalText.PathEvidence(_propertiesPath ?? ""), Math.Max(10, _width - 11)),
            tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        if (_windowsGrant is { } review)
        {
            bool folder = review.Snapshot.Binding?.Identity.Kind == FileCat.Core.Permissions.PermissionObjectKind.Directory;
            frame.Put(4, 0, $"Bound NTFS {(folder ? "folder" : "file")}  ·  {Many(review.BeforeRuleCount, "existing access rule")}", tone: FrameTone.Default);
            if (review.Snapshot.Binding?.LinkCount is { } links and > 1)
                frame.Put(5, 0, FitKeys(_width, $"This file has {UiCount(links)} hard links; the rule affects every name for this object.",
                    $"This file has {UiCount(links)} hard links; the rule covers every name."), tone: FrameTone.Warning);
        }
        else frame.Put(4, 0, "Binding the original file ID and discretionary descriptor…", tone: FrameTone.Muted);
        frame.Put(7, 0, "RIGHTS  Tab / Shift+Tab chooses one", tone: FrameTone.Accent);
        for (int i = 0; i < 4; i++)
        {
            var choice = (WindowsGrantPreset)i;
            frame.Put(8 + i, 0, (choice == _windowsGrantPreset ? "  > " : "    ") + WindowsGrantLabel(choice),
                tone: choice == _windowsGrantPreset ? FrameTone.Target : FrameTone.Muted);
        }
        if (_height >= 22)
        {
            frame.Put(13, 0, "   /\\_/\\", tone: FrameTone.Accent);
            frame.Put(14, 0, _windowsGrant?.Snapshot.Binding?.Identity.Kind == FileCat.Core.Permissions.PermissionObjectKind.Directory
                ? "  ( o.o )  One folder. One rule. No children."
                : "  ( o.o )  One file. One rule. One review.", tone: FrameTone.Muted);
            frame.Put(15, 0, "   > ^ <   F12 keeps the native outcome.", tone: FrameTone.Muted);
        }
        if (_windowsGrantProblem is { } problem)
            frame.Put(_height - 6, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        if (!_windowsGrantBusy && _windowsGrant is { Refusal: null, IsCaptured: true })
            PutField(frame, _height - 5, "Account SID > ");
        else frame.Put(_height - 5, 0, _windowsGrantBusy ? "Checking the original binding…" :
            "Editing unavailable on this object; Esc returns to its ACL.",
            tone: _windowsGrantBusy ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 3, 0, FitKeys(_width, "Default SID is this account; typing or paste replaces the selected SID.",
                "Default SID: this account; typing or paste replaces it."),
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 2, 0, FitKeys(_width, "One explicit non-inheriting ALLOW rule; no write before review and Y.",
                "One explicit non-inheriting ALLOW rule; only Y writes."),
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, FitKeys(_width, "Tab Rights   Enter Review exact rule   Esc Back to ACL",
                "Tab Rights  Enter Review  Esc ACL"), tone: FrameTone.Accent);
    }

    /// <summary>
    /// The removal form (H-16): every rule of the captured DACL, numbered as the permissions page numbers them, with its
    /// account, rights in words and inheritance; the rule the field names is marked and kept in view.
    /// </summary>
    private void DrawWindowsRemovalForm(TerminalFrame frame)
    {
        frame.Put(0, 0, "=^.^=  NTFS / REMOVE ACCESS RULE", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "ORIGINAL  " + TerminalText.TailCell(TerminalText.PathEvidence(_propertiesPath ?? ""), Math.Max(10, _width - 11)),
            tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        int row = 3;
        if (_windowsRemovalList is { } list)
        {
            string noun = list.Folder ? "folder" : "file";
            int removable = list.Rules.Entries.Count(WindowsAccessGrantReview.IsRemovable);
            frame.Put(row++, 0, $"Bound NTFS {noun}  ·  {Many(list.Rules.Entries.Length, "access rule")}  ·  " +
                $"{UiCount(removable)} removable here", limit: _width, tone: FrameTone.Default);
            if (list.Links is { } links and > 1)
                frame.Put(row++, 0, FitKeys(_width, $"This file has {UiCount(links)} hard links; the removal affects every name for this object.",
                    $"This file has {UiCount(links)} hard links; the removal covers every name."), limit: _width, tone: FrameTone.Warning);
            if (list.Changed)
                frame.Put(row++, 0, FitKeys(_width,
                    $"Changed since the permissions page read it ({Many(_windowsRemovalReadRules, "rule")} then); this list is current.",
                    "Changed since the permissions page read it; this list is current.",
                    "Changed since it was read; this list is current."), limit: _width, tone: FrameTone.Warning);
            DrawWindowsRuleList(frame, list, row, _height - 6);
        }
        else if (_windowsGrantBusy)
            frame.Put(row, 0, "Binding the original file ID and discretionary descriptor…", tone: FrameTone.Muted);
        if (_windowsGrantProblem is { } problem)
            frame.Put(_height - 6, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        if (!_windowsGrantBusy && _windowsGrant is { Refusal: null, IsCaptured: true })
            PutField(frame, _height - 5, "Rule number > ");
        else frame.Put(_height - 5, 0, _windowsGrantBusy
                ? _windowsRemovalList is null ? "Checking the original binding…" :
                    $"Binding rule {RuleNumber(ChosenWindowsRule())} to the original object for review…"
                : "Editing unavailable on this object; Esc returns to its ACL.",
            limit: _width, tone: _windowsGrantBusy ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 3, 0, FitKeys(_width,
                "Type a rule's number or choose one with Up/Down; its review names it before anything changes.",
                "Type a number or choose with Up/Down; the review names it first.",
                "Number or Up/Down; the review names it first."),
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 2, 0, FitKeys(_width, "Only one explicit non-inheriting ALLOW rule; no write before review and Y.",
                "One explicit non-inheriting ALLOW rule; only Y removes it."),
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, FitKeys(_width, "Up/Down Choose   Enter Review   PgUp/PgDn Scroll   Esc Back to ACL",
                "Up/Down Choose  Enter Review  PgUp/PgDn  Esc ACL", "Up/Dn Choose  Enter Review  Esc ACL"),
            tone: FrameTone.Accent);
    }

    private void DrawWindowsRuleList(TerminalFrame frame, WindowsRemovalList list, int start, int end)
    {
        int chosen = ChosenWindowsRule();
        var paragraphs = new List<(string Text, FrameTone Tone)>(2 * list.Rules.Entries.Length);
        int chosenAt = -1;
        for (int i = 0; i < list.Rules.Entries.Length; i++)
        {
            var rule = list.Rules.Entries[i];
            bool removable = WindowsAccessGrantReview.IsRemovable(rule), isChosen = i + 1 == chosen;
            if (isChosen) chosenAt = paragraphs.Count;
            paragraphs.Add(((isChosen ? "> " : "  ") + WindowsRuleHead(rule, i + 1) + (removable ? "" : "  ·  not removable here"),
                isChosen ? FrameTone.Target : removable ? FrameTone.Default : FrameTone.Muted));
            paragraphs.Add(("      " + WindowsRuleRights(rule, list.Folder, maskToo: true) + "  ·  " +
                WindowsRuleInheritance(rule.Flags, list.Folder), isChosen ? FrameTone.Target : FrameTone.Muted));
        }
        // A new choice (typed, pasted or Up/Down) brings its rule into view and keeps it there, also when the terminal
        // is resized, until PgUp or PgDn scrolls the list.
        if (chosen != _windowsRemovalShown)
        {
            _windowsRemovalShown = chosen;
            _windowsRemovalFollows = true;
        }
        if (_windowsRemovalFollows && chosenAt >= 0)
        {
            int width = Math.Max(1, _width - 1), rows = Math.Max(1, end - start);
            int first = paragraphs.Take(chosenAt).Sum(paragraph => TerminalText.WordWrap(paragraph.Text, width).Count());
            int last = first + paragraphs.Skip(chosenAt).Take(2).Sum(paragraph => TerminalText.WordWrap(paragraph.Text, width).Count()) - 1;
            if (first < _detailOffset) _detailOffset = first;
            else if (last >= _detailOffset + rows) _detailOffset = Math.Min(first, last - rows + 1);
        }
        DrawDetails(frame, paragraphs, start, end);
    }

    private void DrawWindowsGrantReview(TerminalFrame frame)
    {
        if (_windowsGrantRemoving) { DrawWindowsRemovalReview(frame); return; }
        frame.Put(0, 0, "=^.^=  REVIEW NTFS ACCESS RULE", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "ORIGINAL  " + TerminalText.TailCell(TerminalText.PathEvidence(_propertiesPath ?? ""), Math.Max(10, _width - 11)),
            tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var review = _windowsGrant;
        bool folder = review?.Snapshot.Binding?.Identity.Kind == FileCat.Core.Permissions.PermissionObjectKind.Directory;
        var details = new List<(string, FrameTone)>
        {
            ("Exact original path  " + TerminalText.PathEvidence(_propertiesPath ?? ""), FrameTone.Target),
            ("Account SID  " + TerminalText.Evidence(review?.GrantedSid ?? "unavailable"), FrameTone.Target),
            ($"Allow  {(review?.GrantedRights is { } rights ? WindowsGrantLabel(rights) : "unavailable")}  ·  mask 0x{review?.GrantedMask:X8}  ·  flags 0", FrameTone.Default),
            ($"Access rules  {UiCount(review?.BeforeRuleCount)} before  {TerminalText.Arrow}  {UiCount(review?.ExpectedRuleCount)} after", FrameTone.Default),
            (folder ? "Scope  This bound NTFS folder only; no child or parent ACL" :
                "Scope  This bound NTFS file only; no child or parent ACL", FrameTone.Muted),
            ("Check  File ID, parent, token and ACL before NtSetSecurityObject", FrameTone.Muted),
            ($"Receipt  Private journal + native read-back of this {(folder ? "folder" : "file")}", FrameTone.Muted),
        };
        if (review?.Snapshot.Binding?.LinkCount is { } links and > 1)
            details.Add(($"This object has {UiCount(links)} hard links. All names share this ACL.", FrameTone.Warning));
        DrawDetails(frame, details, 3, _height - 3);
        frame.Put(_height - 3, 0, _windowsGrantProblem is { } problem ? TerminalText.Evidence(problem) :
            "Y submits this bound rule; Esc writes nothing.",
            limit: _width, tone: FrameTone.Warning);
        frame.Put(_height - 2, 0, "Up/Down and PgUp/PgDn scroll the full SID and original path.",
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Y Apply   Up/Down Evidence   Esc Back", tone: FrameTone.Accent);
    }

    /// <summary>
    /// The removal's approval (H-16): the bound entry by account, rights in words and inheritance, where it is among
    /// identical entries, and the whole DACL before and after, so Y can only remove the rule shown.
    /// </summary>
    private void DrawWindowsRemovalReview(TerminalFrame frame)
    {
        frame.Put(0, 0, "=^.^=  REVIEW REMOVE NTFS RULE", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "ORIGINAL  " + TerminalText.TailCell(TerminalText.PathEvidence(_propertiesPath ?? ""), Math.Max(10, _width - 11)),
            tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var review = _windowsGrant;
        bool folder = _windowsRemovalList?.Folder ??
            review?.Snapshot.Binding?.Identity.Kind == FileCat.Core.Permissions.PermissionObjectKind.Directory;
        string noun = folder ? "folder" : "file";
        var details = new List<(string, FrameTone)>
        {
            ("Exact original path  " + TerminalText.PathEvidence(_propertiesPath ?? ""), FrameTone.Target),
        };
        if (review is { RemovedEntry: { } removed, Removal: { } choice, BeforeDacl: { } before, ExpectedDacl: { } after })
        {
            details.Add(("Remove  " + WindowsRuleKind(removed) + "  " + WindowsRuleAccount(removed.Principal, explain: true),
                FrameTone.Target));
            details.Add(("Rights  " + WindowsRuleRights(removed, folder, maskToo: true), FrameTone.Target));
            details.Add(("Inheritance  " + WindowsRuleInheritance(removed.Flags, folder) + $"  ·  flags 0x{removed.Flags:X2}",
                FrameTone.Default));
            details.Add(($"Position  rule {RuleNumber(choice.Number)} of {UiCount(before.Entries.Length)}  ·  " + (choice.Identical > 1
                ? $"identical entry {UiCount(choice.Ordinal)} of {UiCount(choice.Identical)}" : "no other entry is identical"),
                FrameTone.Default));
            if (_windowsRemovalList is { Changed: true })
                details.Add(("Changed  The access rules changed after the permissions page read them; this review shows them as they are now.",
                    FrameTone.Warning));
            details.Add(($"DACL before  {Many(before.Entries.Length, "rule")}", FrameTone.Accent));
            for (int i = 0; i < before.Entries.Length; i++)
            {
                bool goes = i + 1 == choice.Number;
                details.Add(((goes ? "- " : "  ") + WindowsRuleLine(before.Entries[i], i + 1, folder) + (goes ? "  ·  removed" : ""),
                    goes ? FrameTone.Warning : FrameTone.Muted));
            }
            details.Add(($"DACL after  {Many(after.Entries.Length, "rule")}", FrameTone.Accent));
            for (int i = 0; i < after.Entries.Length; i++)
                details.Add(("  " + WindowsRuleLine(after.Entries[i], i + 1, folder), FrameTone.Muted));
            details.Add(("Bound DACL  SHA-256 " + choice.DaclDigest, FrameTone.Muted));
        }
        else details.Add(("Remove  unavailable", FrameTone.Warning));
        details.Add(($"Scope  This bound NTFS {noun} only; no child or parent ACL", FrameTone.Muted));
        details.Add(("Check  File ID, parent, token and this DACL before NtSetSecurityObject; a changed DACL is refused",
            FrameTone.Muted));
        details.Add(($"Receipt  Private journal + native read-back of this {noun}", FrameTone.Muted));
        if (review?.Snapshot.Binding?.LinkCount is { } links and > 1)
            details.Add(($"This object has {UiCount(links)} hard links. All names share this ACL.", FrameTone.Warning));
        DrawDetails(frame, details, 3, _height - 3);
        frame.Put(_height - 3, 0, _windowsGrantProblem is { } problem ? TerminalText.Evidence(problem) :
            "Y removes only this rule; Esc writes nothing.",
            limit: _width, tone: FrameTone.Warning);
        frame.Put(_height - 2, 0, FitKeys(_width, "Up/Down and PgUp/PgDn scroll the rule and the DACL before and after.",
                "Up/Down and PgUp/PgDn scroll the DACL before and after."),
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Y Apply   Up/Down Evidence   Esc Back", tone: FrameTone.Accent);
    }

    /// <summary>Why the removal form keeps a rule, or null when it can remove it.</summary>
    private static string? WindowsRuleKept(WindowsAce rule) => rule switch
    {
        _ when WindowsAccessGrantReview.IsRemovable(rule) => null,
        { Kind: WindowsAceKind.Opaque } => "is a rule FileCat does not interpret",
        _ when (rule.Flags & 0x10) != 0 => "is inherited from a parent folder",
        { Kind: WindowsAceKind.Deny } => "is a DENY rule",
        _ when (rule.Flags & 0x0f) != 0 => "also reaches child objects",
        _ => $"has flags 0x{rule.Flags:X2}",
    };

    private static string WindowsRuleKind(WindowsAce rule) => rule.Kind switch
    {
        WindowsAceKind.Allow => "ALLOW",
        WindowsAceKind.Deny => "DENY",
        _ => $"OTHER 0x{rule.Type:X2}",
    };

    /// <summary>A rule's first line in a list: its number, as the permissions page numbers it, its kind and its account.</summary>
    private string WindowsRuleHead(WindowsAce rule, int number) =>
        $"{RuleNumber(number),3}. {WindowsRuleKind(rule)}  {WindowsRuleAccount(rule.Principal)}";

    /// <summary>A rule's number as the field takes it: digits only, never grouped.</summary>
    private static string RuleNumber(int number) => number.ToString(CultureInfo.InvariantCulture);

    /// <summary>One rule on one line, as the approval's DACL before and after lists it.</summary>
    private string WindowsRuleLine(WindowsAce rule, int number, bool folder) => WindowsRuleHead(rule, number) + "  ·  " +
        WindowsRuleRights(rule, folder, maskToo: false) + "  ·  " + WindowsRuleInheritance(rule.Flags, folder, compact: true);

    /// <summary>
    /// An account as a rule shows it: its name and SID once the name is known. <paramref name="explain"/> says why a name
    /// is missing, where the rule is the one being removed.
    /// </summary>
    private string WindowsRuleAccount(Principal? principal, bool explain = false)
    {
        if (principal is not { } known) return "uninterpreted account";
        if (!explain || _windowsAccountNames.TryGetValue(known, out var answer) && answer.Status == NameStatus.Resolved)
            return AccountText(known);
        string id = TerminalText.Evidence(known.Id);
        return answer is null ? id + " (looking up its name…)" :
            answer.Status == NameStatus.NotFound ? id + " (no account with this SID was found)" : id + " (its name is unavailable)";
    }

    /// <summary>
    /// Rights in words: Explorer's basic name, or for any other mask every right it grants. The mask follows where
    /// <paramref name="maskToo"/>; a list line names a special mask by its value instead of every right.
    /// </summary>
    private static string WindowsRuleRights(WindowsAce rule, bool folder, bool maskToo)
    {
        if (rule.Mask is not { } mask) return "access not interpreted";
        string name = WindowsTerminalPermissionReader.DescribeAccess(mask, rule.Flags, folder);
        if (name == WindowsTerminalPermissionReader.SpecialAccess)
            return maskToo ? name + ": " + string.Join(", ", WindowsTerminalPermissionReader.DescribeRights(mask, folder)) +
                $"  ·  mask 0x{mask:X8}" : $"{name} 0x{mask:X8}";
        return maskToo ? name + $"  ·  mask 0x{mask:X8}" : name;
    }

    /// <summary>
    /// Where a rule comes from and what it reaches: "explicit, this file only", "inherited, this folder, …". A
    /// <paramref name="compact"/> line says only where a file's rule comes from, as it reaches the file alone, unless it is
    /// inherit-only and reaches nothing.
    /// </summary>
    private static string WindowsRuleInheritance(byte flags, bool folder, bool compact = false)
    {
        string origin = (flags & 0x10) != 0 ? "inherited" : "explicit";
        return compact && !folder && (flags & 0x08) == 0 ? origin
            : origin + ", " + WindowsTerminalPermissionReader.DescribeAppliesTo(flags, folder);
    }

    private static string WindowsGrantLabel(WindowsGrantPreset preset) => preset switch
    {
        WindowsGrantPreset.Read => "Read",
        WindowsGrantPreset.ReadAndExecute => "Read and execute",
        WindowsGrantPreset.Modify => "Modify",
        WindowsGrantPreset.FullControl => "Full control",
        _ => "Unknown",
    };
}
