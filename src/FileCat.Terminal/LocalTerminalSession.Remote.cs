using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FileCat.Core.Commands;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Remote.Sftp;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private TerminalRemoteHost? _remote;
    private TerminalRemoteQuestion? _remoteQuestion;
    private readonly TerminalSecretField _remoteSecret = new();
    private int _remotePromptStep, _remoteOffset;
    private readonly List<string> _remoteReplies = [];
    private string? _remoteProblem;

    /// <summary>Server questions that wait for the person (H-18): Operations lists them, the status line counts them.</summary>
    private readonly List<TerminalRemoteQuestion> _waitingQuestions = [];

    /// <summary>
    /// The server the person waits on, from the page whose call it is (Ctrl+L, entering or rereading a server folder,
    /// opening a server file): a question about that server shows at once while that page is in front and no input has
    /// arrived since the call began; every other question waits (H-18).
    /// </summary>
    /// <summary>A page's own call that waits on a server: it lasts while <see cref="Running"/> says the call runs, the page
    /// stays in front and no key comes (core review round 2, #5).</summary>
    private sealed record RemoteWait(string ProfileId, PageEntry Entry, Page Page, long InputSerial, Func<bool> Running);

    private RemoteWait? _remoteWait;
    private (string ProfileId, Func<bool> Running)? _pendingRemoteWait;
    /// <summary>Whether the viewer is still opening its file: the call a server's question may wait on.</summary>
    private bool _viewerOpening;

    /// <summary>For tests: the server profile of the active panel's location, if it is a server's.</summary>
    internal string? ActiveServerProfileForTests =>
        Active.Location is { } location && _remote?.Owns(location) == true ? location.Session : null;

    /// <summary>A listing's call runs while it loads or reads again.</summary>
    private static Func<bool> ListingRuns(ListingModel listing) =>
        () => listing.State == ListingState.Loading || listing.IsRefreshing;
    private long _inputSerial, _remoteShownAt;

    /// <summary>The selected waiting question's row in Operations, or -1 while a job's row is selected.</summary>
    private int _questionRow = -1;

    internal IReadOnlyList<TerminalRemoteQuestion> WaitingQuestionsForTests => _waitingQuestions;

    private void RegisterRemote()
    {
        if (_paths is not (InstalledTerminalPaths or MacTerminalPaths)) return;
        RegisterRemoteCore();
    }

    /// <summary>A private fixture can exercise the same provider with an in-memory server.</summary>
    internal void RegisterRemoteForTests(ISftpConnector connector)
    {
        if (_paths is not PrototypePaths || _remote is not null)
            throw new InvalidOperationException("Remote test injection requires a fresh private fixture.");
        RegisterRemoteCore(connector);
    }

    private void RegisterRemoteCore(ISftpConnector? connector = null)
    {
        _remote = new TerminalRemoteHost(_paths, _owner,
            () => !_disposed && !_foregroundLost && !_exitWhenIdle,
            ShowRemoteQuestion, message => { _status = message; Changed?.Invoke(); }, connector, Update);
        _providers.Register(_remote.Provider);
    }

    private void OpenRemoteViewer(bool hex)
    {
        if (Active.Location is not { } location || Active.Provider is not { } provider ||
            !Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.File ||
            entry.Has(EntryFlags.Link | EntryFlags.Unavailable))
        { _status = "Choose an available ordinary remote file for the read-only viewer."; return; }
        if (LocationRefusalShown(location) is { } refusal) { StatusEvidence(refusal); return; }
        AwaitServer(location, () => _viewerOpening);
        var item = provider.GetItemRef(location, entry);
        OpenViewerWith(() => new ArchiveMemberContent(provider.OpenContent(item) ??
                throw new IOException("The server did not open this file.")),
            hex, Page.Panels, "Opening remote file through its verified connection…", "Read-only remote file");
    }

    /// <summary>
    /// A question from a connection: shown at once while the person waits on that server from the page in front and has
    /// pressed nothing since; otherwise it waits, counted on the status line and listed in Operations (H-18).
    /// </summary>
    internal void ShowRemoteQuestion(TerminalRemoteQuestion question)
    {
        if (_disposed || _foregroundLost || _exitWhenIdle) { question.Cancel(); return; }
        // Forgotten once it is answered or given up elsewhere (its connection stopped, the session ended).
        _ = question.Answer.ContinueWith(_ => _owner.TryPost(() =>
        {
            if (_waitingQuestions.Remove(question)) Changed?.Invoke();
        }), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        if (_remoteQuestion is null && ShowsAtOnce(question)) PresentRemoteQuestion(question);
        else _waitingQuestions.Add(question);
        Changed?.Invoke();
    }

    /// <summary>Shows a question at once, as a page waiting on its server would, for tests of the question page itself.</summary>
    internal void PresentRemoteQuestionForTests(TerminalRemoteQuestion question)
    {
        if (_remoteQuestion is not null) throw new InvalidOperationException("A server question is already open.");
        PresentRemoteQuestion(question);
        Changed?.Invoke();
    }

    private bool ShowsAtOnce(TerminalRemoteQuestion question) =>
        _remoteWait is { } wait && wait.InputSerial == _inputSerial && ReferenceEquals(_entries[^1], wait.Entry) &&
        wait.Entry.Page == wait.Page && wait.Running() &&
        string.Equals(wait.ProfileId, question.Profile.Id, StringComparison.Ordinal);

    /// <summary>
    /// The page's own call waits on <paramref name="location"/>'s server (bound to the page when the key ends), for as long as
    /// <paramref name="running"/> says the call runs: a question that comes after it ended waits like any other.
    /// </summary>
    private void AwaitServer(Location location, Func<bool> running)
    {
        if (_remote?.Owns(location) == true && location.Session is { } profileId) _pendingRemoteWait = (profileId, running);
    }

    /// <summary>
    /// At the end of a key whose call waits on a server: the wait belongs to the page now in front, and a question about
    /// that server that already waits shows at once, as the call waits on its connection attempt.
    /// </summary>
    private void BindRemoteWait()
    {
        if (_pendingRemoteWait is not { } pending) return;
        _pendingRemoteWait = null;
        string profileId = pending.ProfileId;
        _remoteWait = new RemoteWait(profileId, _entries[^1], _entries[^1].Page, _inputSerial, pending.Running);
        if (_remoteQuestion is null &&
            _waitingQuestions.FirstOrDefault(question => string.Equals(question.Profile.Id, profileId, StringComparison.Ordinal)) is { } waiting)
        {
            _waitingQuestions.Remove(waiting);
            PresentRemoteQuestion(waiting);
            Changed?.Invoke();
        }
    }

    /// <summary>Gives up every waiting question: its connection attempt then fails as refused.</summary>
    private void CancelWaitingQuestions()
    {
        foreach (var question in _waitingQuestions.ToArray()) question.Cancel();
        _waitingQuestions.Clear();
    }

    /// <summary>Operations' Enter on a waiting question's row.</summary>
    private void OpenWaitingQuestion(TerminalRemoteQuestion question)
    {
        if (_remoteQuestion is not null)
        { _status = "Another server question is open. Answer it, or press Esc, then choose this one."; return; }
        _waitingQuestions.Remove(question);
        PresentRemoteQuestion(question);
    }

    /// <summary>The status line's count of waiting questions and the route to them, or null.</summary>
    private string? WaitingQuestionsNote() => _waitingQuestions.Count == 0 ? null :
        $"{Many(_waitingQuestions.Count, "server question")} waiting: F12 opens Operations.";

    private static string QuestionKindText(TerminalRemoteQuestion question) => question.Kind switch
    {
        TerminalRemoteQuestionKind.HostKey => question.HostKey?.Status == HostKeyStatus.Changed ? "changed host key" : "new host key",
        TerminalRemoteQuestionKind.Certificate => "certificate",
        TerminalRemoteQuestionKind.PlainFtp => "unencrypted FTP",
        TerminalRemoteQuestionKind.Secret => question.Secret?.Passphrase == true ? "key passphrase" : "password",
        _ => "sign-in questions",
    };

    private void PresentRemoteQuestion(TerminalRemoteQuestion question)
    {
        _remoteQuestion = question;
        _remotePromptStep = 0;
        _remoteOffset = 0;
        _remoteReplies.Clear();
        _remoteProblem = null;
        ClearRemoteSecret();
        // An overlay with a field of its own: the page under it keeps what was typed there (M-43). It opens empty and, as
        // C-01 asks, takes no key but Esc for its first 250 ms.
        PushOverlay(Page.RemotePrompt);
        _field.Set("", 1024);
        _remoteShownAt = Clock();
    }

    private void FinishRemoteQuestion(TerminalRemoteAnswer? answer)
    {
        var question = _remoteQuestion;
        _remoteQuestion = null;
        _remoteReplies.Clear();
        ClearRemoteSecret();
        _remoteProblem = null;
        // The question's own entry goes, with its field; the page under it shows as it was.
        int at = _entries.FindLastIndex(entry => entry.Page == Page.RemotePrompt);
        if (at >= 0)
        {
            _entries[at].Field.Set("");
            bool shown = at == _entries.Count - 1;
            _entries.RemoveAt(at);
            if (shown) ReturnedTo();
        }
        if (question is not null && !question.TryAnswer(answer))
            _status = "The connection question expired. Reopen this location to connect.";
    }

    private void RemotePromptKey(KeyChord key, string? text)
    {
        if (_remoteQuestion is not { } question) { FinishRemoteQuestion(null); return; }
        if (key == new KeyChord("Escape", KeyMods.None)) { FinishRemoteQuestion(null); return; }
        // A key in flight when the question appeared was meant for the page it covered.
        if (Clock() - _remoteShownAt < AskFirstGuardMilliseconds) return;
        if (key == new KeyChord("PageUp", KeyMods.None)) { _remoteOffset = Math.Max(0, _remoteOffset - 5); return; }
        if (key == new KeyChord("PageDown", KeyMods.None)) { _remoteOffset += 5; return; }
        if (question.Kind is TerminalRemoteQuestionKind.HostKey or TerminalRemoteQuestionKind.Certificate)
        {
            bool changed = question.HostKey?.Status == HostKeyStatus.Changed ||
                question.Certificate?.Status == FileCat.Remote.Ftp.CertificateStatus.Changed;
            // A new identity needs the typed word "trust", a changed one "CHANGE", in either case (H-18, M-44); once the
            // word is complete, O trusts it until FileCat exits and R remembers it, with or without Shift (M-72).
            string word = changed ? "CHANGE" : "trust";
            bool trustKey = key.Mods is KeyMods.None or KeyMods.Shift && key.Key is "O" or "R";
            if (trustKey && Typed(FieldText, word))
            {
                FinishRemoteQuestion(new TerminalRemoteAnswer(Trust: key.Key == "O"
                    ? HostKeyDecision.AcceptOnce : HostKeyDecision.AcceptAndRemember));
                return;
            }
            if (trustKey && FieldText.Length == 0)
            {
                _remoteProblem = changed
                    ? "Type CHANGE first, then O to trust this changed identity until FileCat exits, or R to remember it."
                    : "Type trust first, then O to trust this identity until FileCat exits, or R to remember it.";
                return;
            }
            EditRemoteField(key, text);
            return;
        }
        if (question.Kind == TerminalRemoteQuestionKind.PlainFtp)
        {
            if (key == new KeyChord("Enter", KeyMods.None))
            {
                if (!Typed(FieldText, "PLAIN")) { _remoteProblem = "Type PLAIN to consent to an unencrypted connection."; return; }
                FinishRemoteQuestion(new TerminalRemoteAnswer(AllowPlain: true));
                return;
            }
            EditRemoteField(key, text);
            return;
        }
        if (question.Kind == TerminalRemoteQuestionKind.Secret || question.Kind == TerminalRemoteQuestionKind.KeyboardInteractive)
        {
            bool echo = question.Kind == TerminalRemoteQuestionKind.KeyboardInteractive &&
                _remotePromptStep < question.Prompts.Count && question.Prompts[_remotePromptStep].Echo;
            if (key == new KeyChord("Enter", KeyMods.None))
            {
                string value = echo ? FieldText : new string(_remoteSecret.Span);
                if (question.Kind == TerminalRemoteQuestionKind.Secret)
                {
                    if (value.Length == 0) { _remoteProblem = "Enter a secret, or Esc to cancel."; return; }
                    FinishRemoteQuestion(new TerminalRemoteAnswer(Secret: value));
                    return;
                }
                _remoteReplies.Add(value);
                ClearRemoteSecret();
                _field.Set("", 1024);
                _remoteProblem = null;
                if (++_remotePromptStep == question.Prompts.Count)
                    FinishRemoteQuestion(new TerminalRemoteAnswer(Replies: _remoteReplies.ToArray()));
                return;
            }
            if (echo) EditRemoteField(key, text);
            else EditRemoteSecret(key, text);
        }
    }

    private void EditRemoteField(KeyChord key, string? text)
    {
        Edit(key, text);
        _remoteProblem = null;
    }

    private void EditRemoteSecret(KeyChord key, string? text)
    {
        _remoteProblem = null;
        // The shared secret field (H-06): Backspace, Ctrl+U, and text typed with Shift or AltGr (H-15).
        if (_remoteSecret.Key(key, text) == TerminalSecretField.Outcome.Refused)
            _remoteProblem = "Secret input must be one line of at most 1,024 characters.";
    }

    private void AppendRemoteSecret(string value)
    {
        if (!_remoteSecret.Append(value))
            _remoteProblem = "Secret input must be one line of at most 1,024 characters.";
    }

    private void PasteRemotePrompt(string value)
    {
        string line = value.TrimEnd('\r', '\n');
        if (line.Contains('\r') || line.Contains('\n'))
        { _remoteProblem = "Only one line can be pasted into this question."; return; }
        bool masked = _remoteQuestion?.Kind == TerminalRemoteQuestionKind.Secret ||
            _remoteQuestion?.Kind == TerminalRemoteQuestionKind.KeyboardInteractive &&
            _remotePromptStep < _remoteQuestion.Prompts.Count && !_remoteQuestion.Prompts[_remotePromptStep].Echo;
        if (masked) AppendRemoteSecret(line);
        else if (_field.PasteLine(line) is { } problem) _remoteProblem = problem;
        Changed?.Invoke();
    }

    private void ClearRemoteSecret()
    {
        _remoteSecret.Clear();
    }

    private void DrawRemotePrompt(TerminalFrame frame)
    {
        if (_remoteQuestion is not { } question) return;
        var lines = new List<(string Text, FrameTone Tone)>();
        void Add(string value, FrameTone tone = FrameTone.Default)
        {
            foreach (string part in TerminalText.WordWrap(TerminalText.Evidence(value), _width - 2))
                lines.Add((part, tone));
        }
        frame.Put(0, 0, "=^.^=  REMOTE / VERIFY BEFORE CONNECTING", true, tone: FrameTone.Accent);
        Add(FileCat.Core.State.RemoteProtocols.Describe(question.Profile.Protocol) + "  " + question.Profile.Display, FrameTone.Target);
        switch (question.Kind)
        {
            case TerminalRemoteQuestionKind.HostKey:
                var key = question.HostKey!;
                Add($"SSH host key: {key.KeyType} / {key.Status}", FrameTone.Warning);
                Add("Presented  " + key.Fingerprint, FrameTone.Target);
                if (key.KnownFingerprint is { } prior) Add("Remembered " + prior, FrameTone.Warning);
                if (key.Source is { } source) Add("Earlier trust: " + source, FrameTone.Muted);
                if (key.OtherTypesKnown) Add("Other key types are known for this server.", FrameTone.Warning);
                Add(key.Status == HostKeyStatus.Changed
                    ? "The host key changed. Verify its fingerprint with the server administrator. Type CHANGE before accepting."
                    : "Verify the fingerprint through a separate trusted channel. Type trust before accepting.", FrameTone.Warning);
                break;
            case TerminalRemoteQuestionKind.Certificate:
                var cert = question.Certificate!;
                Add($"TLS certificate: {cert.Status}", FrameTone.Warning);
                Add("Presented SHA256 " + cert.Certificate.Sha256, FrameTone.Target);
                if (cert.PinnedSha256 is { } pin) Add("Earlier pin " + pin, FrameTone.Warning);
                Add("Subject " + cert.Certificate.Subject);
                Add("Issuer " + cert.Certificate.Issuer);
                foreach (string validationIssue in cert.Certificate.Problems) Add("OS validation: " + validationIssue, FrameTone.Warning);
                Add(cert.Status == FileCat.Remote.Ftp.CertificateStatus.Changed
                    ? "The pinned certificate changed. Verify it independently. Type CHANGE before accepting."
                    : "The OS did not validate this certificate. Verify its SHA256 independently. Type trust before accepting.",
                    FrameTone.Warning);
                break;
            case TerminalRemoteQuestionKind.PlainFtp:
                Add("FTP sends passwords and file data without encryption. Type PLAIN and press Enter to connect.", FrameTone.Warning);
                break;
            case TerminalRemoteQuestionKind.Secret:
                Add(question.Secret?.Passphrase == true ? "SSH key passphrase" : "Remote password", FrameTone.Target);
                if (question.Secret?.Retry == true) Add("The previous secret was rejected. Try again or cancel.", FrameTone.Warning);
                Add("Held in memory for this session. No GUI keychain or saved password is used.", FrameTone.Muted);
                if (question.Profile.Protocol == FileCat.Core.State.RemoteProtocols.Sftp &&
                    question.Secret?.Passphrase != true)
                    Add("For SSH agent sign-in, Esc and open the address as sftp+agent://user@host/path.", FrameTone.Muted);
                break;
            case TerminalRemoteQuestionKind.KeyboardInteractive:
                Add(question.Instruction, FrameTone.Muted);
                Add($"Question {_remotePromptStep + 1}/{question.Prompts.Count}: {question.Prompts[_remotePromptStep].Prompt}", FrameTone.Target);
                break;
        }
        int maxRows = Math.Max(1, _height - 6);
        _remoteOffset = Math.Clamp(_remoteOffset, 0, Math.Max(0, lines.Count - maxRows));
        for (int i = 0; i < maxRows && _remoteOffset + i < lines.Count; i++)
            frame.Put(2 + i, 1, lines[_remoteOffset + i].Text, limit: _width - 2,
                tone: lines[_remoteOffset + i].Tone);
        if (lines.Count > maxRows)
            frame.Put(_height - 4, 0, $"Details {_remoteOffset + 1}-{Math.Min(lines.Count, _remoteOffset + maxRows)}/{lines.Count}  PgUp/PgDn", tone: FrameTone.Muted);
        bool input = question.Kind is TerminalRemoteQuestionKind.PlainFtp or TerminalRemoteQuestionKind.HostKey or
            TerminalRemoteQuestionKind.Certificate;
        bool masked = question.Kind == TerminalRemoteQuestionKind.Secret ||
            question.Kind == TerminalRemoteQuestionKind.KeyboardInteractive && !question.Prompts[_remotePromptStep].Echo;
        bool changedIdentity = question.HostKey?.Status == HostKeyStatus.Changed ||
            question.Certificate?.Status == FileCat.Remote.Ftp.CertificateStatus.Changed;
        if (input || question.Kind == TerminalRemoteQuestionKind.KeyboardInteractive && !masked)
            PutField(frame, _height - 3, !input ? "Answer > " : TypeWordLabel(
                question.Kind == TerminalRemoteQuestionKind.PlainFtp ? "PLAIN" : changedIdentity ? "CHANGE" : "trust"));
        else if (masked)
        {
            const string label = "Secret > ";
            frame.Put(_height - 3, 0, label, tone: FrameTone.Target);
            int shown = Math.Min(_remoteSecret.Length, _width - label.Length - 2);
            frame.Put(_height - 3, label.Length, new string('•', shown), tone: FrameTone.Target);
            frame.Cursor = (label.Length + shown, _height - 3);
        }
        if (_remoteProblem is { } problem)
            frame.Put(_height - 2, 0, TerminalText.Evidence(problem), tone: FrameTone.Warning);
        frame.Put(_height - 1, 0, question.Kind switch
        {
            TerminalRemoteQuestionKind.HostKey or TerminalRemoteQuestionKind.Certificate => FitKeys(_width,
                "O Trust until FileCat exits   R Remember verified fingerprint   Esc Reject",
                "O Trust until exit   R Remember fingerprint   Esc Reject"),
            TerminalRemoteQuestionKind.PlainFtp => "Enter Connect unencrypted   Esc Reject",
            _ => "Enter Continue   Backspace Erase   Ctrl+U Clear   Esc Cancel",
        }, tone: FrameTone.Accent);
    }
}
