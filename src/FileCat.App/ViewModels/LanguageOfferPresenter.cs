using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

/// <summary>What the start of FileCat has to say about its language, after its other notices.</summary>
internal static class LanguageOfferPresenter
{
    /// <summary>
    /// Offers a preview language, or says once that the stored language is missing in this version or that no installed font can
    /// show the language of the windows.
    /// </summary>
    internal static void Present(LanguageDecision decision, MainViewModel model)
    {
        string settings = model.Services.Paths.SettingsDirectory;
        // An offer that no font can show would be empty boxes. Nothing is recorded, so it comes when there is a font.
        if (decision.PreviewOffer is { } offered && FontCoverage.Covers(offered)) model.LanguageOffer = new LanguageOfferViewModel(model, offered);
        if (decision.DisabledChoice is { } missing)
        {
            model.Notify(StartupMsg.LanguageNoLongerIncludedText(missing.EnglishName));
            LanguageChoiceFile.Update(settings, edit => edit.AddDisabledNotice(missing.Id));
        }
        string id = decision.Language.Id;
        if (FontCoverage.NoticeFor(decision) is not { } notice || LanguageChoiceFile.Read(settings).FontNoticeShown.Contains(id)) return;
        model.Notify(notice);
        LanguageChoiceFile.Update(settings, edit => edit.AddFontNotice(id));
    }
}
