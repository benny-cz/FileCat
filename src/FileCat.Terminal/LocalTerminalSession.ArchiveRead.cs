using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Interactions;

namespace FileCat.Terminal;

/// <summary>One terminal-owned, in-memory read view for each protected archive in the active tab's container chain.</summary>
internal sealed partial class LocalTerminalSession
{
    private sealed class ArchiveReadAttempt(Location location, PanelTab tab)
    {
        internal Location Location { get; } = location;
        internal PanelTab Tab { get; } = tab;
        internal CancellationTokenSource Stop { get; } = new();
        internal TaskCompletionSource<ArchiveJobPassword?>? Answer;
        internal bool Retry;
    }

    private ArchiveReadAttempt? _archiveRead;
    internal int RetainedArchiveIndexes => _archives?.RetainedIndexes ?? 0;
    private readonly TerminalSecretField _archiveSecret = new();
    private LocalizedText? _archiveSecretProblem;

    private void PruneArchiveViews(Location location)
    {
        var tab = _tabs[_active][_tabIndex[_active]];
        var stillInside = new HashSet<Location>();
        for (Location? part = location; part is not null; part = part.Container)
            if (part.Scheme == Schemes.Archive) stillInside.Add(part.WithPath(""));
        foreach (var (root, view) in tab.ArchiveViews.ToArray())
            if (!stillInside.Contains(root)) { tab.ArchiveViews.Remove(root); view.Dispose(); }
    }

    private void BeginArchiveRead(Location location)
    {
        if (_archives is null || location.Scheme != Schemes.Archive || !_archives.HasPasswordPreparation(location) ||
            _exitWhenIdle || _foregroundLost) return;
        var tab = _tabs[_active][_tabIndex[_active]];
        if (tab.ArchiveViews.ContainsKey(location.WithPath(""))) return;
        if (_archiveRead is not null) CancelArchiveRead(goBack: false);
        var attempt = new ArchiveReadAttempt(location, tab);
        _archiveRead = attempt;
        _page = Page.ArchiveOpening;
        _status = OpeningArchiveReader;
        _ = PrepareArchiveReadAsync(attempt);
    }

    private bool CurrentArchiveRead(ArchiveReadAttempt attempt) =>
        !_disposed && !_foregroundLost && ReferenceEquals(_archiveRead, attempt) &&
        ReferenceEquals(_tabs[_active][_tabIndex[_active]], attempt.Tab) && Active.Location == attempt.Location;

    private async Task PrepareArchiveReadAsync(ArchiveReadAttempt attempt)
    {
        ArchiveJobPassword? password = null;
        try
        {
            while (!attempt.Stop.IsCancellationRequested)
            {
                try
                {
                    var ready = await _io.RunOwned(_archives!.GetDeviceKey(attempt.Location), IoPriority.Interactive,
                        token => _archives.OpenReadView(attempt.Location, password, token), attempt.Stop.Token);
                    if (!_owner.TryPost(() => CompleteArchiveRead(attempt, ready), ready.Dispose)) ready.Dispose();
                    return;
                }
                catch (ArchiveReadPasswordRequiredException) { }
                catch (InvalidDataException) when (password is not null) { }
                password?.Dispose();
                password = null;
                attempt.Stop.Token.ThrowIfCancellationRequested();
                var answer = new TaskCompletionSource<ArchiveJobPassword?>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!_owner.TryPost(() => ShowArchivePassword(attempt, answer), () => answer.TrySetResult(null))) return;
                password = await answer.Task.WaitAsync(attempt.Stop.Token);
                if (password is null) return;
                attempt.Retry = true;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            _owner.Post(() => { if (CurrentArchiveRead(attempt)) _status = ArchivesMsg.CannotOpenArchiveDetailText(ErrorText.ForPeople(error)); });
        }
        finally
        {
            password?.Dispose();
            if (!_owner.TryPost(() => FinishArchiveRead(attempt), attempt.Stop.Dispose)) attempt.Stop.Dispose();
        }
    }

    private void CompleteArchiveRead(ArchiveReadAttempt attempt, PreparedLocation ready)
    {
        if (!CurrentArchiveRead(attempt)) { ready.Dispose(); return; }
        var root = attempt.Location.WithPath("");
        if (attempt.Tab.ArchiveViews.Remove(root, out var old)) old.Dispose();
        attempt.Tab.ArchiveViews.Add(root, ready);
        _archiveRead = null;
        ClearArchiveSecret();
        _page = Page.Panels;
        _status = ArchivesMsg.ArchiveReaderReadyItsPasswordStaysText;
        Active.Refresh();
        Changed?.Invoke();
    }

    private void FinishArchiveRead(ArchiveReadAttempt attempt)
    {
        if (CurrentArchiveRead(attempt))
        {
            _archiveRead = null;
            ClearArchiveSecret();
            _page = Page.Panels;
            if (_status == OpeningArchiveReader) _status = ArchivesMsg.ArchiveOpeningStoppedCurrentFolderKeptText;
            Changed?.Invoke();
        }
        attempt.Stop.Dispose();
    }

    private void ShowArchivePassword(ArchiveReadAttempt attempt, TaskCompletionSource<ArchiveJobPassword?> answer)
    {
        if (!CurrentArchiveRead(attempt)) { answer.TrySetResult(null); return; }
        attempt.Answer = answer;
        ClearArchiveSecret();
        _archiveSecretProblem = null;
        _page = Page.ArchivePassword;
        Changed?.Invoke();
    }

    private void CancelArchiveRead(bool goBack)
    {
        if (_archiveRead is not { } attempt) return;
        _archiveRead = null;
        CancelWork(attempt.Stop);
        attempt.Answer?.TrySetResult(null);
        attempt.Answer = null;
        ClearArchiveSecret();
        _page = Page.Panels;
        _status = ArchivesMsg.ArchiveUnlockCanceledSourceArchiveNotText;
        if (goBack && !_disposed) StepHistory(forward: false);
    }

    private void ArchiveOpeningKey(KeyChord key)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) CancelArchiveRead(goBack: true);
    }

    private void ArchivePasswordKey(KeyChord key, string? text)
    {
        if (_archiveRead is not { } attempt) { _page = Page.Panels; return; }
        if (key == new KeyChord("Escape", KeyMods.None)) { CancelArchiveRead(goBack: true); return; }
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            if (_archiveSecret.Length == 0) { _archiveSecretProblem = ArchivesMsg.EnterPasswordEscToLeaveThisText(); return; }
            var answer = attempt.Answer;
            if (answer is null) return;
            ArchiveJobPassword? secret = null;
            try
            {
                var request = new ProviderSecretRequest(ProviderSecretKind.ArchiveReadPassword,
                    _archives!.GetDisplayName(attempt.Location), Retry: attempt.Retry);
                // The worker is already parked on an asynchronous answer; this key does not synchronously call it.
                var gated = ProviderPromptGate.Ask<ArchiveJobPassword?>(request, userInitiated: true,
                    synchronousOwnerThread: false, () => CurrentArchiveRead(attempt),
                    () => new ArchiveJobPassword(_archiveSecret.Span), null);
                secret = gated.Presented ? gated.Value : null;
                attempt.Answer = null;
                _page = Page.ArchiveOpening;
                if (!answer.TrySetResult(secret)) secret?.Dispose();
            }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or ArchiveWriteException)
            { _archiveSecretProblem = ArchivesMsg.ThatPasswordCannotUsedDetailText(ErrorText.ForPeople(error)); }
            finally { ClearArchiveSecret(); }
            return;
        }
        // The shared secret field (H-06): Backspace, Ctrl+U, and text typed with Shift or AltGr (H-15).
        switch (_archiveSecret.Key(key, text))
        {
            case TerminalSecretField.Outcome.Changed: _archiveSecretProblem = null; break;
            case TerminalSecretField.Outcome.Refused: _archiveSecretProblem = ArchivesMsg.PasswordInputMustOneLineAtText(1_024); break;
        }
    }

    private void AppendArchiveSecret(string value)
    {
        if (!_archiveSecret.Append(value))
        { _archiveSecretProblem = ArchivesMsg.PasswordInputMustOneLineAtText(1_024); return; }
        _archiveSecretProblem = null;
    }

    private void PasteArchivePassword(string value)
    {
        string line = value.TrimEnd('\r', '\n');
        if (line.Contains('\r') || line.Contains('\n'))
        { _archiveSecretProblem = ArchivesMsg.OnlyOnePasswordLineCanPastedText; return; }
        AppendArchiveSecret(line);
    }

    private void ClearArchiveSecret()
    {
        _archiveSecret.Clear();
    }

    /// <summary>
    /// The status while an archive reader opens, with FileCat's own ellipsis as this terminal draws it; compared with the
    /// same expression, never with a literal that the console's dot no longer matches (review round 4, #10).
    /// </summary>
    private static LocalizedText OpeningArchiveReader => ArchivesMsg.OpeningArchiveReaderText;

    private void DrawArchiveOpening(TerminalFrame frame)
    {
        frame.PutTitle(ArchivesMsg.OpeningArchiveTitleText);
        if (_archiveRead is { } attempt)
            frame.Put(2, 0, TerminalText.TailCell(("\"" + ShownLocationPath(attempt.Location, _archives) + "\""), _width),
                tone: FrameTone.Target);
        frame.Put(4, 0, ArchivesMsg.CheckingArchiveItsPrivateReadViewText, tone: FrameTone.Muted);
        if (_status != OpeningArchiveReader && StatusShown is { } status)
            frame.Put(_height - 2, 0, status, tone: FrameTone.Warning);
        frame.Put(_height - 1, 0, ArchivesMsg.EscCancelOpeningText(), tone: FrameTone.Accent);
    }

    private void DrawArchivePassword(TerminalFrame frame)
    {
        frame.PutTitle(ArchivesMsg.UnlockArchiveTitleText);
        if (_archiveRead is { } attempt)
        {
            frame.Put(2, 0, TerminalText.TailCell(("\"" + ShownLocationPath(attempt.Location, _archives) + "\""), _width),
                tone: FrameTone.Target);
            frame.Put(4, 0, attempt.Retry ? FitKeys(_width, ArchivesMsg.ThatPasswordDidNotOpenArchive()) :
                ArchivesMsg.ThisArchiveNeedsPasswordToReadText, tone: attempt.Retry ? FrameTone.Warning : FrameTone.Default);
        }
        PutSecretField(frame, 6, ArchivesMsg.ArchivePasswordLabelText, _archiveSecret);
        frame.Put(8, 0, FitKeys(_width, ArchivesMsg.PasswordHiddenHeldOnlyThisArchive()),
            tone: FrameTone.Muted);
        if (_archiveSecretProblem is { } note) frame.Put(_height - 2, 0, note, tone: FrameTone.Warning);
        frame.Put(_height - 1, 0, FitKeys(_width, ArchivesMsg.ArchivePasswordKeys()), tone: FrameTone.Accent);
    }
}
