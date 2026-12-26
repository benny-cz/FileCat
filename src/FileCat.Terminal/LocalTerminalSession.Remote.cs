using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FileCat.Core.Commands;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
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
    private LocalizedText? _remoteProblem;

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
            throw Fault.New<InvalidOperationException>(RemoteMsg.RemoteTestInjectionRequiresFreshPrivateText);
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
        { _status = RemoteMsg.ChooseAvailableOrdinaryRemoteFileReadText; return; }
        if (LocationRefusalShown(location) is { } refusal) { _status = refusal; return; }
        AwaitServer(location, () => _viewerOpening);
        var item = provider.GetItemRef(location, entry);
        OpenViewerWith(() => new ArchiveMemberContent(provider.OpenContent(item) ??
                throw Fault.New<IOException>(RemoteMsg.ServerDidNotOpenThisFileText)),
            hex, Page.Panels, RemoteMsg.OpeningRemoteFileThroughItsVerifiedText, ViewerSubject.RemoteFile);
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
        if (_remoteQuestion is not null) throw Fault.New<InvalidOperationException>(RemoteMsg.ServerQuestionAlreadyOpenText);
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
        { _status = RemoteMsg.AnotherServerQuestionOpenAnswerItText(); return; }
        _waitingQuestions.Remove(question);
        PresentRemoteQuestion(question);
    }

    /// <summary>The status line's count of waiting questions and the route to them, or null.</summary>
    private LocalizedText? WaitingQuestionsNote() => _waitingQuestions.Count == 0 ? null :
        RemoteMsg.QuestionsWaitingText(_waitingQuestions.Count);

    private static ServerQuestion QuestionOf(TerminalRemoteQuestion question) => question.Kind switch
    {
        TerminalRemoteQuestionKind.HostKey => question.HostKey?.Status == HostKeyStatus.Changed ? ServerQuestion.ChangedHostKey : ServerQuestion.NewHostKey,
        TerminalRemoteQuestionKind.Certificate => ServerQuestion.Certificate,
        TerminalRemoteQuestionKind.PlainFtp => ServerQuestion.UnencryptedFtp,
        TerminalRemoteQuestionKind.Secret => question.Secret?.Passphrase == true ? ServerQuestion.KeyPassphrase : ServerQuestion.Password,
        _ => ServerQuestion.SignIn,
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
            _status = RemoteMsg.ConnectionQuestionExpiredReopenThisLocationText;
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
            // A new identity needs the typed word Trust, a changed one Change, in either case (H-18, M-44); once the
            // word is complete, O trusts it until FileCat exits and R remembers it, with or without Shift (M-72).
            var word = changed ? TypedWord.Change : TypedWord.Trust;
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
                    ? SessionMsg.TypeWordFirstThenOToText(WordToType(word)) : SessionMsg.TypeWordFirstThenOToTrustText(WordToType(word));
                return;
            }
            EditRemoteField(key, text);
            return;
        }
        if (question.Kind == TerminalRemoteQuestionKind.PlainFtp)
        {
            if (key == new KeyChord("Enter", KeyMods.None))
            {
                if (!Typed(FieldText, TypedWord.Plain)) { _remoteProblem = SessionMsg.TypeWordToConsentToUnencryptedText(WordToType(TypedWord.Plain)); return; }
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
                    if (value.Length == 0) { _remoteProblem = RemoteMsg.EnterSecretEscToCancelText(); return; }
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
            _remoteProblem = RemoteMsg.SecretInputMustOneLineAtText(1_024);
    }

    private void AppendRemoteSecret(string value)
    {
        if (!_remoteSecret.Append(value))
            _remoteProblem = RemoteMsg.SecretInputMustOneLineAtText(1_024);
    }

    private void PasteRemotePrompt(string value)
    {
        string line = value.TrimEnd('\r', '\n');
        if (line.Contains('\r') || line.Contains('\n'))
        { _remoteProblem = RemoteMsg.OnlyOneLineCanPastedIntoText; return; }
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
        var lines = new List<(TerminalLine Text, FrameTone Tone)>();
        void Add(LocalizedText value, FrameTone tone = FrameTone.Default) => AddRow(TerminalText.Evidence(value).ToSegments(), tone);
        void AddRow(TextSegments value, FrameTone tone)
        {
            foreach (var part in TerminalText.WordWrap(value, _width - 2)) lines.Add((part, tone));
        }
        frame.PutTitle(RemoteMsg.VerifyTitleText);
        Add(Fmt.Gap(FileCat.Core.State.RemoteProtocols.Describe(question.Profile.Protocol),
            TerminalEvidence.OutsideText(question.Profile.Display)), FrameTone.Target);
        switch (question.Kind)
        {
            case TerminalRemoteQuestionKind.HostKey:
                var key = question.HostKey!;
                Add(RemoteMsg.HostKeyOfTypeText(key.KeyType, key.Status), FrameTone.Warning);
                // The two fingerprints stand under each other, so they are easy to compare.
                int column = Widest(RemoteMsg.PresentedLabelText, RemoteMsg.RememberedLabelText) + 1;
                void Fingerprint(LocalizedText label, string print, FrameTone tone) =>
                    AddRow(HintRow.SideBySide(column - TerminalText.Width(label), [label, TerminalText.Code(print)]), tone);
                Fingerprint(RemoteMsg.PresentedLabelText, key.Fingerprint, FrameTone.Target);
                if (key.KnownFingerprint is { } prior) Fingerprint(RemoteMsg.RememberedLabelText, prior, FrameTone.Warning);
                if (key.Source is { } source) Add(RemoteMsg.EarlierTrustText(TerminalEvidence.OutsideText(source)), FrameTone.Muted);
                if (key.OtherTypesKnown) Add(RemoteMsg.OtherKeyTypesKnownThisServerText, FrameTone.Warning);
                Add(key.Status == HostKeyStatus.Changed
                    ? SessionMsg.HostKeyChangedVerifyItsFingerprintText(WordToType(TypedWord.Change))
                    : SessionMsg.VerifyFingerprintThroughSeparateTrustedChannelText(WordToType(TypedWord.Trust)), FrameTone.Warning);
                break;
            case TerminalRemoteQuestionKind.Certificate:
                var cert = question.Certificate!;
                Add(RemoteMsg.CertificateIsText(cert.Status), FrameTone.Warning);
                Add(RemoteMsg.PresentedHashText(cert.Certificate.Sha256), FrameTone.Target);
                if (cert.PinnedSha256 is { } pin) Add(RemoteMsg.EarlierPinText(pin), FrameTone.Warning);
                Add(RemoteMsg.CertificateSubjectText(TerminalEvidence.OutsideText(cert.Certificate.Subject)));
                Add(RemoteMsg.CertificateIssuerText(TerminalEvidence.OutsideText(cert.Certificate.Issuer)));
                foreach (var found in cert.Certificate.Problems)
                    Add(RemoteMsg.SystemValidationText(TerminalEvidence.WithValues(found, TerminalText.Evidence)), FrameTone.Warning);
                Add(cert.Status == FileCat.Remote.Ftp.CertificateStatus.Changed
                    ? SessionMsg.PinnedCertificateChangedVerifyItIndependentlyText(WordToType(TypedWord.Change))
                    : SessionMsg.OsDidNotValidateThisCertificateText(WordToType(TypedWord.Trust)),
                    FrameTone.Warning);
                break;
            case TerminalRemoteQuestionKind.PlainFtp:
                Add(SessionMsg.FtpSendsPasswordsFileDataWithoutText(WordToType(TypedWord.Plain)), FrameTone.Warning);
                break;
            case TerminalRemoteQuestionKind.Secret:
                Add(question.Secret?.Passphrase == true ? RemoteMsg.SshKeyPassphraseText : RemoteMsg.RemotePasswordText, FrameTone.Target);
                if (question.Secret?.Retry == true) Add(RemoteMsg.PreviousSecretRejectedTryAgainCancelText, FrameTone.Warning);
                Add(RemoteMsg.HeldMemoryThisSessionNoGuiText, FrameTone.Muted);
                if (question.Profile.Protocol == FileCat.Core.State.RemoteProtocols.Sftp &&
                    question.Secret?.Passphrase != true)
                    Add(RemoteMsg.SshAgentSignEscOpenAddressText(), FrameTone.Muted);
                break;
            case TerminalRemoteQuestionKind.KeyboardInteractive:
                Add(TerminalEvidence.OutsideText(question.Instruction), FrameTone.Muted);
                Add(RemoteMsg.QuestionOfServerText(_remotePromptStep + 1, question.Prompts.Count,
                    TerminalEvidence.OutsideText(question.Prompts[_remotePromptStep].Prompt)), FrameTone.Target);
                break;
        }
        int maxRows = Math.Max(1, _height - 6);
        _remoteOffset = Math.Clamp(_remoteOffset, 0, Math.Max(0, lines.Count - maxRows));
        for (int i = 0; i < maxRows && _remoteOffset + i < lines.Count; i++)
            frame.Put(2 + i, 1, lines[_remoteOffset + i].Text, limit: _width - 2,
                tone: lines[_remoteOffset + i].Tone);
        if (lines.Count > maxRows)
            frame.Put(_height - 4, 0, RemoteMsg.DetailsRemoteOffsetLinesCountPgUpPgDnText(_remoteOffset + 1, Math.Min(lines.Count, _remoteOffset + maxRows), lines.Count), tone: FrameTone.Muted);
        bool input = question.Kind is TerminalRemoteQuestionKind.PlainFtp or TerminalRemoteQuestionKind.HostKey or
            TerminalRemoteQuestionKind.Certificate;
        bool masked = question.Kind == TerminalRemoteQuestionKind.Secret ||
            question.Kind == TerminalRemoteQuestionKind.KeyboardInteractive && !question.Prompts[_remotePromptStep].Echo;
        bool changedIdentity = question.HostKey?.Status == HostKeyStatus.Changed ||
            question.Certificate?.Status == FileCat.Remote.Ftp.CertificateStatus.Changed;
        if (input || question.Kind == TerminalRemoteQuestionKind.KeyboardInteractive && !masked)
            PutField(frame, _height - 3, !input ? RemoteMsg.AnswerText : TypeWordLabel(
                question.Kind == TerminalRemoteQuestionKind.PlainFtp ? TypedWord.Plain : changedIdentity ? TypedWord.Change : TypedWord.Trust));
        else if (masked)
            PutSecretField(frame, _height - 3, RemoteMsg.SecretFieldText, _remoteSecret);
        if (_remoteProblem is { } problem)
            frame.Put(_height - 2, 0, problem, tone: FrameTone.Warning);
        frame.Put(_height - 1, 0, question.Kind switch
        {
            TerminalRemoteQuestionKind.HostKey or TerminalRemoteQuestionKind.Certificate => FitKeys(_width,
                RemoteMsg.OTrustUntilFileCatExitsR()),
            TerminalRemoteQuestionKind.PlainFtp => RemoteMsg.EnterConnectUnencryptedEscRejectText(),
            _ => RemoteMsg.EnterContinueBackspaceEraseCtrlUClearText(),
        }, tone: FrameTone.Accent);
    }
}
