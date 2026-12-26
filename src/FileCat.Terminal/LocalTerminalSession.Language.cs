using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.Terminal;

/// <summary>
/// The language of FileCat: the page that chooses it (the Actions menu's "Language…"), and what a start has to say about it
/// under the panels. The choice is the desktop application's too, and it counts from the next start.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private const int LanguageListTop = 3;

    private LanguageSetting? _languageSetting;
    private LanguageNotice? _languageNotice;
    private IReadOnlyList<LanguageEntry> _languages = [];
    private LanguageChoice _languageChoice = LanguageChoice.Default;
    private int _languageIndex;
    private LocalizedText? _languageMessage;
    private bool _hasToldOfWideCyrillic;

    /// <summary>What a start has to say about its language.</summary>
    /// <param name="Steps">The sentence, the longest first: the widest that fits one row is shown.</param>
    /// <param name="Below">Another line under it.</param>
    /// <param name="Record">Notes in the settings that the person knows it; null for what every start says.</param>
    private sealed record LanguageNotice(IReadOnlyList<LocalizedText> Steps, LocalizedText? Below, Action<LanguageChoiceEdit>? Record)
    {
        internal bool IsDrawn { get; init; }
    }

    /// <summary>Why this terminal cannot show a language, or null when it can; tests set another terminal before the first frame.</summary>
    internal Func<UiLanguage, CannotShowReason?> CannotShow { get; set; } = TerminalLanguage.Reason;

    /// <summary>What has decided the language of this run; tests set another decision before the first frame.</summary>
    internal LanguageSetting LanguageSetting
    {
        get => _languageSetting ?? new LanguageSetting(Loc.Decision, choice => Loc.Resolve(choice, language => CannotShow(language) is null));
        set
        {
            _languageSetting = value;
            _languageNotice = NoticeOf(value.Decision);
        }
    }

    /// <summary>An elevated session neither reads nor writes the choice, and a file of a newer FileCat stays as it is.</summary>
    private bool IsLanguageReadOnly => ProcessAuthority.IsElevatedOrRoot || _languageChoice.ReadOnly;

    private void OpenLanguagePage()
    {
        // Read again: a choice may have been stored since the start, here or by a FileCat beside this one.
        bool isElevated = ProcessAuthority.IsElevatedOrRoot;
        _languageChoice = isElevated ? LanguageChoice.Default with { Language = Loc.Language.Id }
            : _paths.SettingsDirectory is { } folder ? LanguageChoiceFile.Read(folder) : LanguageChoice.Default;
        _languages = isElevated ? [new LanguageEntry(Loc.Language.Id, Loc.Language, LanguageEntryKind.Language)]
            : LanguageList.Of(LanguageRegistry.All, LanguageSetting.Resolve(LanguageChoice.FollowsSystem), _languageChoice.Language);
        _languageIndex = Math.Max(0, _languages.ToList().FindIndex(entry => entry.Choice == _languageChoice.Language));
        _languageMessage = null;
        PushOverlay(Page.Language);
    }

    private void LanguagePageKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        switch (key.Key)
        {
            case "Escape": PopEntry(); return;
            case "Up": _languageIndex--; break;
            case "Down": _languageIndex++; break;
            case "Home": _languageIndex = 0; break;
            case "End": _languageIndex = _languages.Count - 1; break;
            case "Enter" when !IsLanguageReadOnly: UseLanguage(_languages[_languageIndex].Choice); return;
            default: return;
        }
        _languageIndex = Math.Clamp(_languageIndex, 0, _languages.Count - 1);
        _languageMessage = null;
    }

    /// <summary>Stores a choice and says when it counts. The page stays when that fails; the stored choice again changes nothing.</summary>
    private void UseLanguage(string choice)
    {
        if (choice != _languageChoice.Language)
        {
            if (_paths.SettingsDirectory is not { } folder || !LanguageChoiceFile.Update(folder, edit => edit.Language = choice))
            {
                _languageMessage = LanguageMsg.FileCatCouldNotSaveLanguageSettingText;
                return;
            }
            var next = LanguageSetting.Resolve(choice);
            _status = LanguageSetting.IsOverridden ? LanguageMsg.FileCatUsesLanguageWhenItStartedText(NameOf(next))
                : UsesEnglishHere(_languages[_languageIndex], _width)
                    ?? (next.Id != Loc.Language.Id ? LanguageMsg.FileCatUsesLanguageAfterYouStartText(NameOf(next)) : null);
        }
        PopEntry();
    }

    private void DrawLanguagePage(TerminalFrame frame)
    {
        frame.PutTitle(LanguageMsg.LanguageTitleText);
        var decidedBy = LanguageSetting.Decision.Source switch
        {
            LanguageSource.Argument => LanguageMsg.SetByUiLanguageThisRunText,
            LanguageSource.Environment => LanguageMsg.SetByFilecatuilanguageThisRunText,
            _ => null,
        };
        frame.Put(1, 0, Fmt.Gap(LanguageMsg.NowLanguageText(NameOf(Loc.Language)), decidedBy), limit: _width, tone: FrameTone.Muted);
        if (IsLanguageReadOnly)
            frame.Put(2, 0, ProcessAuthority.IsElevatedOrRoot ? LanguageMsg.ElevatedSessionUsesEnglishUnlessItText : LanguageMsg.ThisSettingSavedByNewerFileCatText,
                limit: _width, tone: FrameTone.Muted);
        int rows = Math.Max(1, _height - LanguageListTop - 2);
        int first = Math.Clamp(_languageIndex - rows / 2, 0, Math.Max(0, _languages.Count - rows));
        for (int i = first; i < Math.Min(_languages.Count, first + rows); i++)
        {
            var item = Fmt.Gap(LanguageItem(_languages[i]), _languages[i].Choice == _languageChoice.Language ? LanguageMsg.ChosenMarkText : null);
            // What follows an item says why this terminal shows English instead; under the list the sentence has a row of its own.
            frame.PutChoice(LanguageListTop + i - first, Fmt.Gap(item, UsesEnglishHere(_languages[i], _width - TerminalText.Width(item) - 4)), i == _languageIndex, _width);
        }
        if (_languageMessage is { } message) frame.Put(_height - 2, 0, message, limit: _width, tone: FrameTone.Warning);
        else if (UsesEnglishHere(_languages[_languageIndex], _width) is { } why) frame.Put(_height - 2, 0, why, limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, IsLanguageReadOnly ? DisplayMsg.BackKeyText() : FitKeys(_width, LanguageMsg.LanguageKeys()), tone: FrameTone.Accent);
    }

    private LocalizedText LanguageItem(LanguageEntry entry) => entry switch
    {
        { Kind: LanguageEntryKind.System, Language: { } language } => LanguageMsg.SystemDefaultLanguageText(NameOf(language)),
        { Kind: LanguageEntryKind.NotIncluded } => LanguageMsg.LanguageNotIncludedThisVersionText(entry.Language?.EnglishName ?? entry.Choice),
        { Kind: LanguageEntryKind.Language, Language: { State: LanguageState.Preview } language } => LanguageMsg.LanguagePreviewText(NameOf(language)),
        _ => entry.Language is { } language ? NameOf(language) : LocalizedText.Of(MessageArg.Name(entry.Choice)),
    };

    /// <summary>
    /// A language by its own name, or by its English one where the terminal could not draw the other. A language for tests is told
    /// from the others by its ID.
    /// </summary>
    private LocalizedText NameOf(UiLanguage language) => TerminalEvidence.OutsideText(
        language.State == LanguageState.Test ? language.Id : CannotShow(language) is null ? language.Endonym : language.EnglishName);

    /// <summary>Why a start with this choice would be in English in this terminal, as it fits the cells; null when it would not be.</summary>
    private LocalizedText? UsesEnglishHere(LanguageEntry entry, int cells) =>
        entry is { Kind: LanguageEntryKind.Language, Language: { } language } && CannotShow(language) is { } reason
            ? FitKeys(cells, UsesEnglishHere(language, reason)) : null;

    /// <summary>An elevated session does not read the variable that the sentence would name.</summary>
    private static IReadOnlyList<LocalizedText> UsesEnglishHere(UiLanguage language, CannotShowReason reason) =>
        reason == CannotShowReason.RightToLeftNotChecked && ProcessAuthority.IsElevatedOrRoot
            ? LanguageMsg.RightToLeftUncheckedElevated(language.EnglishName) : LanguageMsg.UsesEnglishHere(reason, language.EnglishName);

    /// <summary>
    /// What a start with this decision has to say. An elevated session has decided without the person's settings, so it can only
    /// say that the terminal does not show the language of its command line.
    /// </summary>
    private LanguageNotice? NoticeOf(LanguageDecision decision)
    {
        if (decision.Suppressed is { } suppressed && CannotShow(suppressed) is { } reason)
            return new LanguageNotice(UsesEnglishHere(suppressed, reason), null, null);
        if (decision.DisabledChoice is { } missing)
            return new LanguageNotice(LanguageMsg.NotIncluded(missing.EnglishName), null, edit => edit.AddDisabledNotice(missing.Id));
        return decision.PreviewOffer is { } offered ? OfferOf(offered) : null;
    }

    /// <summary>
    /// The offer of a preview language, in that language and below it in English. Its cells are put in order here, because the page
    /// around it has the direction of another language.
    /// </summary>
    private LanguageNotice OfferOf(UiLanguage offered)
    {
        List<LocalizedText> steps = [];
        using (Loc.LanguageScope(offered))
            foreach (var step in LanguageMsg.Offer(NameOf(offered), LanguageMsg.OfferPlaceText)) steps.Add(TerminalEvidence.Escaped(((TerminalLine)step).Cells));
        return new LanguageNotice(steps, LanguageMsg.OfferEnglishText(offered.EnglishName, LanguageMsg.OfferPlaceText), edit => edit.AddOffered(FrontEnd.Terminal, offered.Id));
    }

    /// <summary>The start notice as it fits a row, or null when there is none.</summary>
    private LocalizedText? LanguageNoticeText(int room)
    {
        // Whether the terminal draws Cyrillic letters wide is known only after the first frame. It waits for the key that takes a
        // start's notice away.
        if (_languageNotice is null && !_hasToldOfWideCyrillic && TerminalText.AmbiguousWide && Loc.Language.Script == "Cyrl" && !ProcessAuthority.IsElevatedOrRoot)
        {
            _hasToldOfWideCyrillic = true;
            _languageNotice = new LanguageNotice(LanguageMsg.WideCyrillic(LanguageMsg.LanguageText), null, null);
        }
        return _languageNotice is not { } notice ? null
            : Fmt.Lines(notice.Steps.FirstOrDefault(step => TerminalText.Width(step) <= room) ?? notice.Steps[^1], notice.Below);
    }

    /// <summary>The person sees the start notice now: it is not shown at another start, and the next key takes it away.</summary>
    private void NoteLanguageNoticeDrawn()
    {
        if (_languageNotice is not { IsDrawn: false } notice) return;
        _languageNotice = notice with { IsDrawn = true };
        if (notice.Record is { } record && _paths.SettingsDirectory is { } folder) _ = Task.Run(() => LanguageChoiceFile.Update(folder, record));
    }
}
