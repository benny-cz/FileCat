using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Permissions;
using FileCat.Core.Resources;
using FileCat.Core.Threading;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private IUnixModeChangeReview? _permissionReview;
    private CancellationTokenSource? _permissionStop;
    private string? _permissionProblem;
    private bool _permissionBusy;
    /// <summary>The mode typed before Esc returned from the review (M-56): the next read keeps it, not the observed mode.</summary>
    private string? _permissionKeptMode;
    private int _permissionGeneration;

    private void OpenPermissionMode()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            _status = "This terminal mode editor requires Linux or macOS.";
            return;
        }
        if (_properties is not { } facts || _propertiesSource is not { } source || _propertiesPath is not { } path)
        {
            _status = "Read the entry first, then press M to review its mode.";
            return;
        }
        if (facts.Stat.IsLink || source.Kind is not (EntryKind.File or EntryKind.Directory))
        {
            _status = "A link or special entry is not an admitted mode target.";
            return;
        }
        // The path's refusal stats it: read off the loop, and the page opens when it passes, while the properties it was
        // asked from is still the page in front (review round 3, pages #3).
        var identity = facts.Stat.Identity;
        WhenPathAllowed(path, PageAsNow(), () => OpenPermissionModeAllowed(source, identity, path));
    }

    private void OpenPermissionModeAllowed(ItemRef source, FileIdentity identity, string path)
    {
        ClosePermissionMode();
        _page = Page.PermissionModeEdit;
        _detailOffset = 0;
        _permissionBusy = true;
        _permissionProblem = null;
        _field.Set("", 4);
        int generation = ++_permissionGeneration;
        var stop = _permissionStop = new CancellationTokenSource();
        _ = CapturePermissionModeAsync(source, identity, path, generation, stop);
    }

    private async Task CapturePermissionModeAsync(ItemRef source, FileIdentity identity, string path, int generation,
        CancellationTokenSource stop)
    {
        IUnixModeChangeReview? captured = null;
        string? problem = null;
        try
        {
            captured = await _io.RunOwned<IUnixModeChangeReview>(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                ct => OperatingSystem.IsLinux()
                    ? LinuxModeChangeReview.Capture(source, identity, ct)
                    : DarwinModeChangeReview.Capture(source, identity,
                        Environment.GetEnvironmentVariable("FILECAT_QUALIFY_MAC_PARENT_WRITES") == "1",
                        Environment.GetEnvironmentVariable("FILECAT_QUALIFY_MAC_DESCRIPTOR_WRITES") == "1", ct),
                stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
        var review = captured;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.PermissionModeEdit) || generation != _permissionGeneration)
            { review?.Dispose(); stop.Dispose(); return; }
            _permissionBusy = false;
            _permissionReview = review;
            _permissionProblem = problem ?? review?.Refusal ?? (review is null ? "The original object could not be bound." : null);
            if (_permissionKeptMode is { } kept) _field.Set(kept, 4);
            else if (review?.CurrentMode is { } mode)
            {
                string octal = ModeOctal(mode);
                _field.Set(octal, 4, 0, octal.Length);
            }
            _permissionKeptMode = null;
            if (ReferenceEquals(_permissionStop, stop)) _permissionStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, () => { review?.Dispose(); stop.Dispose(); })) { review?.Dispose(); stop.Dispose(); }
    }

    private void PermissionModeEditKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { ClosePermissionMode(); return; }
        if (_permissionBusy || _permissionReview is null || _permissionReview.Refusal is not null) return;
        if (key == new KeyChord("Enter", KeyMods.None)) { PreparePermissionMode(); return; }
        if (Edit(key, text)) _permissionProblem = null;
    }

    private void PreparePermissionMode()
    {
        string typed = FieldText;
        if (typed.Length is < 3 or > 4 || typed.Any(c => c is < '0' or > '7'))
        { _permissionProblem = "Enter three or four octal digits, such as 0640."; return; }
        ushort desired = Convert.ToUInt16(typed, 8);
        if (_permissionReview is not { } review || _propertiesPath is not { } path) return;
        _permissionReview = null; // The background task owns this native binding until it posts its result.
        _permissionBusy = true;
        _permissionProblem = null;
        int generation = _permissionGeneration;
        var stop = _permissionStop = new CancellationTokenSource();
        _ = PreparePermissionModeAsync(review, desired, path, generation, stop);
    }

    private async Task PreparePermissionModeAsync(IUnixModeChangeReview review, ushort desired, string path, int generation,
        CancellationTokenSource stop)
    {
        string? problem = null;
        try
        {
            await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                ct => review.Prepare(desired, ct), stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
        bool prepared = review.IsPrepared;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.PermissionModeEdit) || generation != _permissionGeneration)
            { review.Dispose(); stop.Dispose(); return; }
            _permissionBusy = false;
            _permissionReview = review;
            _permissionProblem = problem;
            if (prepared) { EntryOf(Page.PermissionModeEdit)!.DetailOffset = 0; Become(Page.PermissionModeEdit, Page.PermissionModeReview); }
            if (ReferenceEquals(_permissionStop, stop)) _permissionStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, () => { review.Dispose(); stop.Dispose(); })) { review.Dispose(); stop.Dispose(); }
    }

    private void PermissionModeReviewKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        // Esc goes back one level (M-56): to the mode field, with the mode typed. A prepared review cannot be prepared again,
        // so the entry is read again; the field takes keys when the read lands.
        if (key.Key == "Escape")
        {
            string typed = FieldText;
            OpenPermissionMode();
            if (VisiblePage == Page.PermissionModeEdit) { _permissionKeptMode = typed; _field.Set(typed, 4); }
            else ClosePermissionMode(); // The entry could not be read again.
            return;
        }
        switch (key.Key)
        {
            // The details start lower when the set-ID warning takes two rows, so a page is the rows drawn, not a fixed count.
            case "PageDown": _detailOffset += _detailRows; return;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - _detailRows); return;
            case "Down": _detailOffset++; return;
            case "Up": _detailOffset = Math.Max(0, _detailOffset - 1); return;
        }
        if (key.Key != "Y" || !CanAccept || _permissionReview is not { IsPrepared: true } review) return;
        lock (_admission)
        {
            if (_exitWhenIdle || _foregroundLost) { _permissionProblem = "The session is closing; no change was submitted."; return; }
            try
            {
                var job = review.Submit(_jobs);
                ClosePermissionMode(Page.Panels);
                _status = $"{job.ShortId} mode change accepted; F12 shows its journaled outcome.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                ClosePermissionMode(Page.Panels);
                _status = "Mode change was not admitted: " + ex.Message;
            }
        }
    }

    private void ClosePermissionMode(Page returnPage = Page.Properties)
    {
        ++_permissionGeneration;
        CancelWork(_permissionStop);
        _permissionStop = null;
        _permissionReview?.Dispose();
        _permissionReview = null;
        _permissionBusy = false;
        _permissionProblem = null;
        _permissionKeptMode = null;
        ClosePage(page => page is Page.PermissionModeEdit or Page.PermissionModeReview, returnPage);
    }

    private void DrawPermissionModeEdit(TerminalFrame frame)
    {
        frame.Put(0, 0, OperatingSystem.IsMacOS() ? "=^.^=  PERMISSIONS / MAC MODE" :
            "=^.^=  PERMISSIONS / LINUX MODE", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "ORIGINAL  " + TerminalText.TailCell(TerminalText.PathEvidence(_propertiesPath ?? ""), Math.Max(10, _width - 11)),
            tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        if (_permissionReview is { } review)
        {
            if (review.CurrentMode is { } mode)
            {
                frame.Put(4, 0, "Observed  " + ModeOctal(mode) + "   " + ModeRights(mode), tone: FrameTone.Default);
                frame.Put(5, 0, "Owner     " + TerminalText.Evidence(review.Snapshot.Owner.Value?.Id ?? "unavailable") +
                    "   Group " + TerminalText.Evidence(review.Snapshot.Group.Value?.Id ?? "unavailable"), tone: FrameTone.Muted);
                frame.Put(6, 0, "Binding   " + TerminalText.Evidence(review.Snapshot.Binding?.FileSystem ?? "unavailable") +
                    "   " + TerminalText.Evidence(review.Snapshot.Binding?.Identity.Object.ToString() ?? "unavailable"), tone: FrameTone.Muted);
            }
        }
        else frame.Put(4, 0, "Binding the original object and reading its ACL…", tone: FrameTone.Muted);
        if (_permissionProblem is { } problem)
            frame.Put(_height - 7, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        // Enter acts only on a bound, admitted object: a refused one (the Mac's writer awaiting qualification) offered a
        // review that Enter never opened.
        bool editable = !_permissionBusy && _permissionReview is { Refusal: null };
        if (editable)
            PutField(frame, _height - 5, "New octal mode > ");
        else frame.Put(_height - 5, 0, _permissionBusy || _permissionReview is null && _permissionProblem is null
                ? "Checking the original binding…" : "Editing is unavailable; the warning above says why.",
            tone: _permissionBusy || _permissionReview is null && _permissionProblem is null ? FrameTone.Muted : FrameTone.Warning);
        if (editable)
        {
            frame.Put(_height - 3, 0, OperatingSystem.IsMacOS()
                ? "The review names the native call and its original binding."
                : FitKeys(_width, "Mode edits keep the original inode and mount bound through review.",
                    "The original inode and mount stay bound through review."), tone: FrameTone.Muted);
            frame.Put(_height - 2, 0, FitKeys(_width, "Set-ID effects are shown in the next review and require Y to accept.",
                "The review shows set-ID effects; Y must accept them."), tone: FrameTone.Muted);
        }
        frame.Put(_height - 1, 0, editable ? "Enter Review proposed mode   Esc Back" : "Esc Back", tone: FrameTone.Accent);
    }

    private void DrawPermissionModeReview(TerminalFrame frame)
    {
        var review = _permissionReview;
        frame.Put(0, 0, "=^.^=  REVIEW MODE CHANGE", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "ORIGINAL  " + TerminalText.TailCell(TerminalText.PathEvidence(_propertiesPath ?? ""), Math.Max(10, _width - 11)),
            tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        int detailsTop = 13;
        if (review?.CurrentMode is { } before && review.ExpectedMode is { } after)
        {
            frame.Put(4, 0, "Before   " + ModeOctal(before) + "   " + ModeRights(before), tone: FrameTone.Default);
            frame.Put(5, 0, "After    " + ModeOctal(after) + "   " + ModeRights(after), tone: FrameTone.Target);
            frame.Put(7, 0, "Scope    Exactly one bound local file or folder", tone: FrameTone.Muted);
            frame.Put(8, 0, "Call     " + review.NativeCall, tone: FrameTone.Muted);
            frame.Put(9, 0, "Check    Original mount, inode, ACL, security revision", tone: FrameTone.Muted);
            frame.Put(10, 0, "Receipt  Private journal; read-back or uncertainty", tone: FrameTone.Muted);
            if (OperatingSystem.IsMacOS())
                frame.Put(11, 0, review.NativeCall.StartsWith("fchmodat", StringComparison.Ordinal)
                    ? "Parent route: name replacement can make outcome uncertain."
                    : "Descriptor route: the original object stays open.",
                    tone: review.NativeCall.StartsWith("fchmodat", StringComparison.Ordinal) ? FrameTone.Warning : FrameTone.Muted);
            if ((before & 0xc00 & ~after) != 0)
            {
                // The bits by name, and the acceptance whole on its own row when one row cannot hold both.
                string cleared = SetIdBits(before & ~after) + " will be cleared.";
                const string accept = "Y explicitly accepts this effect.";
                // Linux leaves row 11 free (the Mac's route note is there), so a two-row warning there keeps the details two
                // rows at 60x18 (the eighteenth review: the exact path was cut at its folder).
                int warnTop = OperatingSystem.IsMacOS() ? 12 : 11;
                if (TerminalText.Width(cleared + " " + accept) <= _width)
                    frame.Put(warnTop, 0, cleared + " " + accept, tone: FrameTone.Warning);
                else
                {
                    frame.Put(warnTop, 0, cleared, tone: FrameTone.Warning);
                    frame.Put(warnTop + 1, 0, accept, tone: FrameTone.Warning);
                    detailsTop = Math.Max(13, warnTop + 2);
                }
            }
        }
        DrawDetails(frame, ["Exact original path  " + TerminalText.PathEvidence(_propertiesPath ?? ""),
            "Native call  " + TerminalText.Evidence(review?.NativeCall ?? "unavailable"),
            "Binding note  " + TerminalText.Evidence(review?.BindingNotice ?? "unavailable")], detailsTop, _height - 3);
        if (_permissionProblem is { } problem)
            frame.Put(_height - 3, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, "Y submits this reviewed call; Esc writes nothing.", tone: FrameTone.Warning);
        frame.Put(_height - 2, 0, "Up/Down and PgUp/PgDn scroll path and binding details.", tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Y Apply   Up/Down Path   Esc Back", tone: FrameTone.Accent);
    }

    private static string ModeOctal(ushort bits) => Convert.ToString(bits, 8)!.PadLeft(4, '0');

    /// <summary>The set-ID bits (04000 set-user-ID, 02000 set-group-ID) that <paramref name="cleared"/> holds, by name.</summary>
    private static string SetIdBits(int cleared) => (cleared & 0xc00) switch
    {
        0xc00 => "The set-user-ID and set-group-ID bits",
        0x800 => "The set-user-ID bit",
        _ => "The set-group-ID bit",
    };

    private static string ModeRights(ushort bits)
    {
        static string Triplet(int value) => "" + ((value & 4) != 0 ? 'r' : '-') + ((value & 2) != 0 ? 'w' : '-') +
            ((value & 1) != 0 ? 'x' : '-');
        return "u=" + Triplet((bits >> 6) & 7) + " g=" + Triplet((bits >> 3) & 7) + " o=" + Triplet(bits & 7) +
            ((bits & 0x800) != 0 ? " setuid" : "") + ((bits & 0x400) != 0 ? " setgid" : "") +
            ((bits & 0x200) != 0 ? " sticky" : "");
    }
}
