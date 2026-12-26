using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.Core.Localization;

namespace FileCat.App.Tests;

/// <summary>The offer of a preview language at the start, and the notice of a stored one that is missing (<c>UI_AND_PLATFORMS.md</c> §1.3).</summary>
public sealed class PreviewOfferTests
{
    private const string Offered = "FileCat is available in Čeština. This translation is a Preview: it was drafted with AI assistance and a native speaker has not reviewed it yet.",
        English = "FileCat is available in Czech as a Preview translation, drafted with AI assistance and not yet reviewed by a native speaker.",
        NotSaved = "FileCat could not save the language setting. The setting stays as it was.";

    [AvaloniaFact]
    public void Card_is_shown_for_a_Preview_first_match_after_the_start_up_notifications()
    {
        using var fixture = new LanguageFixture(systemTags: ["nb", "cs-CZ", "de"]);
        fixture.Vm.Notify("A notice of the start.");
        Assert.False(CardOf(fixture).IsVisible);
        Present(fixture);
        Assert.True(CardOf(fixture).IsEffectivelyVisible);
        Assert.StartsWith("Čeština\n" + Offered + "\n" + English + "\n", LanguageFixture.TextOf(CardOf(fixture)), StringComparison.Ordinal);
        Assert.Equal(["Use Čeština (Preview)", "Keep English", "×"], CardOf(fixture).GetVisualDescendants().OfType<Button>().Select(button => button.Content as string));
        Assert.Equal("Close", AutomationProperties.GetName(Button(fixture, "Close")));
        Assert.Equal("A notice of the start.", fixture.Vm.Notification);
        Assert.DoesNotContain(fixture.Vm.RecentNotifications, notice => notice.Message.Contains("Čeština", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public void Card_survives_a_notification_and_Escape()
    {
        using var fixture = new LanguageFixture(systemTags: ["cs"]);
        Present(fixture);
        fixture.Vm.Notify("Something else.");
        PressKey(fixture, Key.Escape, PhysicalKey.Escape);
        Assert.True(CardOf(fixture).IsEffectivelyVisible);

        // From a button of the card Escape returns to the panel, and the offer stays.
        var panel = fixture.Window.FocusManager?.GetFocusedElement();
        Assert.True(Button(fixture, "KeepEnglish").Focus());
        PressKey(fixture, Key.Tab, PhysicalKey.Tab);
        Assert.True(Button(fixture, "Close").IsFocused); // Tab stays with the card and does not switch the panel.
        PressKey(fixture, Key.Escape, PhysicalKey.Escape);
        Assert.True(CardOf(fixture).IsEffectivelyVisible);
        Assert.Same(panel, fixture.Window.FocusManager?.GetFocusedElement());
        Assert.False(File.Exists(fixture.ChoiceFile));
    }

    [AvaloniaFact]
    public void Card_does_not_take_the_focus_and_its_buttons_are_tab_stops()
    {
        using var fixture = new LanguageFixture(systemTags: ["cs"]);
        var focused = fixture.Window.FocusManager?.GetFocusedElement();
        Assert.NotNull(focused);
        Present(fixture);
        Assert.Same(focused, fixture.Window.FocusManager?.GetFocusedElement());
        Button[] buttons = [.. CardOf(fixture).GetVisualDescendants().OfType<Button>()];
        Assert.Equal(3, buttons.Length);
        Assert.All(buttons, button => Assert.True(button.Focusable && KeyboardNavigation.GetIsTabStop(button) && button.IsEffectivelyEnabled));
        // They follow the notification, and an open dialog covers the card.
        var grid = Assert.IsType<Grid>(CardOf(fixture).Parent);
        int At(string name) => grid.Children.IndexOf(grid.Children.Single(child => child.Name == name));
        Assert.True(At("NotificationBorder") < At("LanguageOfferCard") && At("LanguageOfferCard") < At("OverlayHost"));
    }

    [AvaloniaFact]
    public void First_paragraph_and_first_button_are_in_the_offered_language_and_its_direction()
    {
        using var fixture = new LanguageFixture();
        Assert.True(LanguageRegistry.TryGet("qps-plocm", out var mirrored));
        LanguageOfferPresenter.Present(LanguageFixture.Decide([]) with { PreviewOffer = mirrored }, fixture.Vm);
        fixture.Layout();
        var offer = Assert.IsType<LanguageOfferViewModel>(fixture.Vm.LanguageOffer);
        Assert.Equal(FlowDirection.RightToLeft, offer.OfferedDirection);
        using (Loc.UseForTest("qps-plocm"))
        {
            // The same two messages as in a FileCat that runs in that language.
            Assert.Equal(Messages.LanguageMsg.FileCatAvailableLanguageThisTranslationPreview(mirrored.Endonym), offer.OfferedText);
            Assert.Equal(Messages.LanguageMsg.UseLanguagePreview(mirrored.Endonym), offer.UseText);
        }
        Assert.DoesNotContain("FileCat is available", offer.OfferedText, StringComparison.Ordinal);
        Assert.StartsWith("FileCat is available in ", offer.EnglishText, StringComparison.Ordinal);
        Assert.Equal("Keep English", offer.KeepEnglishText);

        var card = CardOf(fixture);
        Assert.Equal(FlowDirection.LeftToRight, card.FlowDirection); // The window's own.
        Assert.Equal(FlowDirection.RightToLeft, card.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "LanguageOfferText").FlowDirection);
        Assert.Equal(FlowDirection.LeftToRight, card.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "LanguageOfferEnglishText").FlowDirection);
        Assert.Equal(FlowDirection.RightToLeft, Button(fixture, "Use").FlowDirection);
        Assert.Equal(FlowDirection.LeftToRight, Button(fixture, "KeepEnglish").FlowDirection);
    }

    [AvaloniaFact]
    public void Announcement_is_the_two_paragraphs_and_polite()
    {
        using var fixture = new LanguageFixture(systemTags: ["cs"]);
        Present(fixture);
        var card = CardOf(fixture);
        Assert.Equal(Offered + " " + English, AutomationProperties.GetName(card));
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(card));
        Assert.Equal(AccessibilityView.Content, AutomationProperties.GetAccessibilityView(card));
    }

    [AvaloniaFact]
    public async Task Use_stores_the_language_and_opens_the_restart_prompt()
    {
        using var fixture = new LanguageFixture(systemTags: ["cs"]);
        Present(fixture);
        Press(fixture, "Use");
        var prompt = await fixture.CardWith("Restart now");
        Assert.Contains("FileCat uses Čeština after a restart.", LanguageFixture.TextOf(prompt), StringComparison.Ordinal);
        Assert.Equal("cs", fixture.Stored.Language);
        Assert.Null(fixture.Vm.LanguageOffer);
        Assert.False(CardOf(fixture).IsVisible);
        fixture.Press("Later");
        await fixture.Until(() => !fixture.Vm.Dialogs.IsOpen);
    }

    [AvaloniaFact]
    public void Keep_English_stores_en()
    {
        using var fixture = new LanguageFixture(systemTags: ["cs"]);
        Present(fixture);
        Press(fixture, "KeepEnglish");
        Assert.Equal("en", fixture.Stored.Language);
        Assert.Null(fixture.Vm.LanguageOffer);
        Assert.False(fixture.Vm.Dialogs.IsOpen); // FileCat runs in English already.
    }

    [AvaloniaFact]
    public void Close_stores_no_choice()
    {
        using var fixture = new LanguageFixture(systemTags: ["cs"]);
        Present(fixture);
        Press(fixture, "Close");
        Assert.Equal(LanguageChoice.FollowsSystem, fixture.Stored.Language);
        Assert.Null(fixture.Vm.LanguageOffer);
        // The keyboard is not left on a button that is gone.
        Assert.True(fixture.Window.FocusManager?.GetFocusedElement() is Visual { IsEffectivelyVisible: true });
    }

    [AvaloniaTheory]
    [InlineData("Use")]
    [InlineData("KeepEnglish")]
    [InlineData("Close")]
    public void Each_of_the_three_records_the_offer_for_the_desktop_only(string button)
    {
        using var fixture = new LanguageFixture(systemTags: ["cs"]);
        Present(fixture);
        Press(fixture, button);
        Assert.Equal(["cs"], fixture.Stored.OfferedDesktop);
        Assert.Empty(fixture.Stored.OfferedTerminal);
        // The next start does not ask again.
        Assert.Null(LanguageFixture.Decide(["cs"], fixture.Stored with { Language = LanguageChoice.FollowsSystem }).PreviewOffer);
    }

    [AvaloniaTheory]
    [InlineData("Use", true)]
    [InlineData("KeepEnglish", true)]
    [InlineData("Close", false)] // Nothing was chosen, so there is nothing to tell; the card comes back at the next start.
    public void Failed_write_keeps_the_card_and_gives_the_notification(string button, bool isTold)
    {
        using var fixture = new LanguageFixture(systemTags: ["cs"], prepare: paths => Directory.CreateDirectory(Path.Combine(paths.SettingsDirectory, LanguageChoiceFile.FileName)));
        Present(fixture);
        Press(fixture, button);
        Assert.Equal(isTold, CardOf(fixture).IsVisible);
        Assert.Equal(isTold ? NotSaved : null, fixture.Vm.Notification);
        Assert.Equal(isTold, fixture.Vm.NotificationIsError);
        Assert.False(fixture.Vm.Dialogs.IsOpen);
    }

    [AvaloniaFact]
    public void Nothing_is_recorded_when_FileCat_ends_with_the_card_open()
    {
        using var fixture = new LanguageFixture(systemTags: ["cs"]);
        Present(fixture);
        fixture.Window.Close();
        fixture.Layout();
        Assert.False(fixture.Window.IsVisible);
        Assert.False(File.Exists(fixture.ChoiceFile));
    }

    [AvaloniaFact]
    public void Never_for_a_Reviewed_language() => AssertNoOffer(new LanguageFixture(systemTags: ["de", "cs"]));

    [AvaloniaFact]
    public void Never_when_a_choice_is_stored() => AssertNoOffer(new LanguageFixture(stored: "en", systemTags: ["cs"]));

    [AvaloniaFact]
    public void Never_in_an_elevated_process() => AssertNoOffer(new LanguageFixture(systemTags: ["cs"], isElevated: true));

    [AvaloniaFact]
    public void Uncovered_language_is_not_offered_and_nothing_is_recorded()
    {
        bool hasFont = false;
        using var fixture = new LanguageFixture(systemTags: ["cs"], covers: language => hasFont || language != LanguageFixture.Czech);
        var before = fixture.Vm.RecentNotifications;
        Present(fixture);
        Assert.Null(fixture.Vm.LanguageOffer);
        Assert.False(CardOf(fixture).IsVisible);
        Assert.Equal(before, fixture.Vm.RecentNotifications); // The font notice is about the language of the windows only.
        Assert.False(File.Exists(fixture.ChoiceFile));

        hasFont = true; // A later start, after the person has installed a font.
        Present(fixture);
        Assert.NotNull(fixture.Vm.LanguageOffer);
    }

    [AvaloniaFact]
    public void Disabled_stored_language_gives_the_notice_once_with_its_English_name()
    {
        using var fixture = new LanguageFixture(stored: "fr", systemTags: ["cs"]);
        Present(fixture);
        Assert.Equal("FileCat uses English: French is not included in this version.", fixture.Vm.Notification);
        Assert.False(fixture.Vm.NotificationIsError);
        Assert.Null(fixture.Vm.LanguageOffer);
        Assert.Equal(("fr", "fr"), (fixture.Stored.Language, Assert.Single(fixture.Stored.DisabledNoticeShown))); // A later version uses it again.
        Assert.Null(LanguageFixture.Decide(["cs"], fixture.Stored).DisabledChoice);
    }

    private static void AssertNoOffer(LanguageFixture fixture)
    {
        using (fixture)
        {
            var before = fixture.Vm.RecentNotifications;
            Present(fixture);
            Assert.Null(fixture.Vm.LanguageOffer);
            Assert.False(CardOf(fixture).IsVisible);
            Assert.Equal(before, fixture.Vm.RecentNotifications);
        }
    }

    private static void Present(LanguageFixture fixture)
    {
        LanguageOfferPresenter.Present(fixture.Vm.LanguageSetting.Decision, fixture.Vm);
        fixture.Layout();
    }

    private static Border CardOf(LanguageFixture fixture) => fixture.Window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "LanguageOfferCard");

    private static Button Button(LanguageFixture fixture, string name) =>
        CardOf(fixture).GetVisualDescendants().OfType<Button>().Single(button => button.Name == $"LanguageOffer{name}Button");

    /// <summary>Presses a button of the card with the keyboard.</summary>
    private static void Press(LanguageFixture fixture, string name)
    {
        Assert.True(Button(fixture, name).Focus());
        PressKey(fixture, Key.Enter, PhysicalKey.Enter);
    }

    private static void PressKey(LanguageFixture fixture, Key key, PhysicalKey physical)
    {
        fixture.Window.KeyPress(key, RawInputModifiers.None, physical, null);
        fixture.Window.KeyRelease(key, RawInputModifiers.None, physical, null);
        fixture.Layout();
    }
}
