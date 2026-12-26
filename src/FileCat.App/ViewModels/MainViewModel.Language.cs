using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

// The language of FileCat's windows: what the start has to say about it, a new choice, and the restart that one needs.
public sealed partial class MainViewModel
{
    private LanguageOfferViewModel? _languageOffer;
    private LanguageSetting? _languageSetting;

    /// <summary>The offer of a preview language, while it waits for an answer.</summary>
    public LanguageOfferViewModel? LanguageOffer
    {
        get => _languageOffer;
        internal set => SetProperty(ref _languageOffer, value);
    }

    /// <summary>What has decided the language of this run; tests set another decision.</summary>
    internal LanguageSetting LanguageSetting
    {
        get => _languageSetting ?? LanguageSetting.OfThisProcess;
        set => _languageSetting = value;
    }

    /// <summary>
    /// "Language", with the English word behind it when the windows are in another language: a person who landed in one that
    /// they cannot read finds the setting by it.
    /// </summary>
    [DisplayText]
    internal static string LanguageLabel
    {
        get
        {
            if (Loc.Language.State == LanguageState.Source) return SettingsMsg.LanguageRowLabel;
            // l10n: technical (shown so that the row can be found in any language)
            return $"{SettingsMsg.LanguageRowLabel} (Language)";
        }
    }

    internal static FlowDirection DirectionOf(UiLanguage language) => language.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>Changes the stored choice. When that fails, the person is told, and nothing has changed.</summary>
    internal bool TrySaveLanguageChoice(Action<LanguageChoiceEdit> edit)
    {
        if (LanguageChoiceFile.Update(Services.Paths.SettingsDirectory, edit)) return true;
        Notify(LanguageMsg.FileCatCouldNotSaveLanguageSettingText, true);
        return false;
    }

    /// <summary>
    /// Follows a newly stored choice. The language of this run stays as it is, so FileCat offers to start again when the
    /// choice selects another one.
    /// </summary>
    internal async Task FollowLanguageChoiceAsync(string choice)
    {
        var setting = LanguageSetting;
        var next = setting.Resolve(choice);
        if (setting.IsOverridden)
        {
            string message = LanguageMsg.FileCatUsesLanguageWhenItStarted(FontCoverage.NameOf(next));
            await Dialogs.ShowCustomAsync(LanguageLabel, Message(Paragraph(message, null)),
                [new DialogButton(DialogsMsg.Ok, false, IsDefault: true, IsCancel: true) { HelpText = message }]);
        }
        else if (next.Id != Loc.Language.Id)
            await OfferRestartAsync(next);
    }

    /// <summary>
    /// Asks in the new language and in that of the windows whether FileCat should start again now. For a language that no
    /// installed font can show it asks in that of the windows alone, and says first what to install.
    /// </summary>
    internal async Task OfferRestartAsync(UiLanguage next)
    {
        bool isShown = FontCoverage.Covers(next);
        string? first = FontCoverage.NoticeFor(next)?.ToString();
        string now = LanguageMsg.RestartNow, later = LanguageMsg.Later, inOwn = LanguageMsg.FileCatUsesLanguageAfterRestart(FontCoverage.NameOf(next));
        if (isShown)
            using (Loc.LanguageScope(next)) (first, now, later) = (LanguageMsg.FileCatUsesLanguageAfterRestart(next.Endonym), LanguageMsg.RestartNow, LanguageMsg.Later);
        else if (first is not null) LanguageChoiceFile.Update(Services.Paths.SettingsDirectory, edit => edit.AddFontNotice(next.Id));
        FlowDirection? direction = isShown ? DirectionOf(next) : null;
        TextBlock[] paragraphs = first is null ? [Paragraph(inOwn, null)] : [Paragraph(first, direction ?? FlowDirection.LeftToRight), Paragraph(inOwn, null)]; // What to install is said in English.
        object? answer = await Dialogs.ShowCustomAsync(LanguageLabel, Message(paragraphs),
        [
            new DialogButton(later, false, IsCancel: true) { TextDirection = direction },
            new DialogButton(now, true, IsDefault: true) { TextDirection = direction, HelpText = first is null ? inOwn : Fmt.Sentences(LocalizedText.Rendered(first), LocalizedText.Rendered(inOwn)) },
        ]);
        if (answer is not true) return;
        if (!AppRestart.CanRestart(this, out var reason)) await TellRestartRefusedAsync(reason);
        else if (View.TopLevel is Window window) AppRestart.Request(window);
    }

    /// <summary>Why FileCat does not start again now. The choice is stored, so it counts at the next start.</summary>
    internal Task TellRestartRefusedAsync(LocalizedText reason)
    {
        // l10n: technical (the product's name)
        return Dialogs.AlertAsync("FileCat", Fmt.Sentences(reason, LanguageMsg.LanguageChangesWhenYouStartFileCatText));
    }

    /// <summary>The text of a question. A screen reader reads the button that has the focus and not the text beside it, so that button says it too.</summary>
    private static StackPanel Message(params ReadOnlySpan<TextBlock> paragraphs)
    {
        var message = new StackPanel { Spacing = 10, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        foreach (var paragraph in paragraphs) message.Children.Add(paragraph);
        return message;
    }

    private static TextBlock Paragraph([DisplayText] string text, FlowDirection? direction)
    {
        var paragraph = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
        if (direction is { } own) paragraph.FlowDirection = own;
        return paragraph;
    }
}
