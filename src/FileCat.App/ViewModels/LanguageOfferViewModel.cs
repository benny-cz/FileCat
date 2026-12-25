using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

/// <summary>
/// The question that FileCat asks once when the system's list of languages prefers one whose translation is a preview. It is
/// asked in that language and in English, and FileCat runs in English until it is answered.
/// </summary>
public sealed class LanguageOfferViewModel
{
    private readonly MainViewModel _owner;
    private readonly UiLanguage _offered;

    internal LanguageOfferViewModel(MainViewModel owner, UiLanguage offered)
    {
        (_owner, _offered) = (owner, offered);
        Endonym = offered.Endonym;
        OfferedDirection = MainViewModel.DirectionOf(offered);
        using (Loc.LanguageScope(offered))
        {
            OfferedText = LanguageMsg.FileCatAvailableLanguageThisTranslationPreview(offered.Endonym);
            UseText = LanguageMsg.UseLanguagePreview(offered.Endonym);
        }
        EnglishText = LanguageMsg.FileCatAvailableLanguageAsPreviewTranslation(offered.EnglishName);
        KeepEnglishText = LanguageMsg.KeepEnglish;
        CloseName = LanguageMsg.Close;
        Announcement = string.Join(' ', OfferedText, EnglishText);
        Use = new AsyncRelayCommand(UseAsync);
        KeepEnglish = new RelayCommand(() => Answer(LanguageRegistry.English.Id));
        Close = new RelayCommand(() =>
        {
            // Nothing is chosen, so a failure is not worth a message: the card comes back at the next start.
            LanguageChoiceFile.Update(_owner.Services.Paths.SettingsDirectory, RecordOffer);
            End();
        });
    }

    public string Endonym { get; }

    /// <summary>In the offered language.</summary>
    public string OfferedText { get; }

    /// <summary>In English, for a person who has set the system to a language that they do not want here.</summary>
    public string EnglishText { get; }

    public string UseText { get; }
    public string KeepEnglishText { get; }
    public string CloseName { get; }

    /// <summary>What a screen reader says when the card appears: both texts.</summary>
    public string Announcement { get; }

    /// <summary>The direction of the texts in the offered language, which stand in a window of the running one.</summary>
    public FlowDirection OfferedDirection { get; }

    public IAsyncRelayCommand Use { get; }
    public IRelayCommand KeepEnglish { get; }
    public IRelayCommand Close { get; }

    private async Task UseAsync()
    {
        if (Answer(_offered.Id)) await _owner.FollowLanguageChoiceAsync(_offered.Id);
    }

    /// <summary>Stores an answer. When that fails, the person is told and the card stays.</summary>
    private bool Answer(string language)
    {
        if (!_owner.TrySaveLanguageChoice(edit =>
            {
                edit.Language = language;
                RecordOffer(edit);
            })) return false;
        End();
        return true;
    }

    private void RecordOffer(LanguageChoiceEdit edit) => edit.AddOffered(FrontEnd.Desktop, _offered.Id);

    private void End()
    {
        if (!ReferenceEquals(_owner.LanguageOffer, this)) return;
        _owner.LanguageOffer = null;
        _owner.View.FocusActivePanel(); // The keyboard was on a button of the card.
    }
}
