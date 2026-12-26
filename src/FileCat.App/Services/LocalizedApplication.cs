using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Themes;
using FileCat.Core.Localization;
using SkiaSharp;

namespace FileCat.App.Services;

/// <summary>
/// What an application object does for the language of its windows. The product's own calls it, and so do those of the alert
/// before a refused start, of the tests and of the picture tools: they show what the product shows.
/// </summary>
public static class LocalizedApplication
{
    /// <summary>What belongs into the builder's chain. The language of this run is decided by then.</summary>
    public static AppBuilder Configure(AppBuilder builder) => builder.With(FontOptions(Loc.Decision, Loc.Host));

    /// <summary>
    /// The fonts of every window, of FileCat's own controls and of the popups. Skia can return an empty default family on Linux.
    /// Avalonia then uses the first installed family, which may be decorative, so FileCat names one there.
    /// </summary>
    internal static FontManagerOptions FontOptions(LanguageDecision decision, HostSystem system)
    {
        var options = new FontManagerOptions { FontFallbacks = FontFallbackPlan.For(decision) };
        if (system == HostSystem.Linux && Program.SelectLinuxUiFont(SKFontManager.Default.GetFontFamilies()) is { } family) options.DefaultFamilyName = family;
        return options;
    }

    /// <summary>Runs at the end of an application's <c>Initialize</c>, after its styles are loaded: what is set here comes before the theme's own.</summary>
    public static void Install(Avalonia.Application application) => AddTo(application.Resources);

    /// <summary>Whether <see cref="Install"/> has run for this application.</summary>
    public static bool IsInstalled(Avalonia.Application application) => application.Resources.ContainsKey("StringScrollBarScrollRight");

    /// <summary>The same for one element and what opens from it: a test shows a window in another language than its application's.</summary>
    internal static void ApplyTo(StyledElement root) => AddTo(root.Resources);

    private static void AddTo(IResourceDictionary resources)
    {
        SetFluentTexts(resources);
        MenuKeyText.Install();
        IsolateFreeNames.Install();
        TextClipboard.Install();
        if (!resources.MergedDictionaries.OfType<MenuItemTheme>().Any()) resources.MergedDictionaries.Add(new MenuItemTheme());
    }

    /// <summary>The texts that Avalonia's theme brings along, in English. It looks each of them up by its name.</summary>
    private static void SetFluentTexts(IResourceDictionary resources)
    {
        resources["StringDatePickerDayText"] = FluentMsg.DatePickerDayText;
        resources["StringDatePickerMonthText"] = FluentMsg.DatePickerMonthText;
        resources["StringDatePickerYearText"] = FluentMsg.DatePickerYearText;
        resources["StringTimePickerHourText"] = FluentMsg.TimePickerHourText;
        resources["StringTimePickerMinuteText"] = FluentMsg.TimePickerMinuteText;
        resources["StringTimePickerSecondText"] = FluentMsg.TimePickerSecondText;
        resources["StringTextFlyoutCutText"] = FluentMsg.TextFlyoutCutText;
        resources["StringTextFlyoutCopyText"] = FluentMsg.TextFlyoutCopyText;
        resources["StringTextFlyoutPasteText"] = FluentMsg.TextFlyoutPasteText;
        resources["StringManagedFileChooserFileNamePlaceholder"] = FluentMsg.ManagedFileChooserFileNamePlaceholder;
        resources["StringManagedFileChooserShowHiddenFilesText"] = FluentMsg.ManagedFileChooserShowHiddenFilesText;
        resources["StringManagedFileChooserOkText"] = FluentMsg.ManagedFileChooserOkText;
        resources["StringManagedFileChooserCancelText"] = FluentMsg.ManagedFileChooserCancelText;
        resources["StringManagedFileChooserNameColumn"] = FluentMsg.ManagedFileChooserNameColumn;
        resources["StringManagedFileChooserDateModifiedColumn"] = FluentMsg.ManagedFileChooserDateModifiedColumn;
        resources["StringManagedFileChooserTypeColumn"] = FluentMsg.ManagedFileChooserTypeColumn;
        resources["StringManagedFileChooserSizeColumn"] = FluentMsg.ManagedFileChooserSizeColumn;
        resources["StringManagedFileChooserOverwritePromptFileAlreadyExistsText"] = FluentMsg.ManagedFileChooserOverwritePromptQuestionText; // The key is too long for a message.
        resources["StringManagedFileChooserOverwritePromptConfirmText"] = FluentMsg.ManagedFileChooserOverwritePromptConfirmText;
        resources["StringManagedFileChooserOverwritePromptCancelText"] = FluentMsg.ManagedFileChooserOverwritePromptCancelText;
        resources["StringScrollBarScrollHere"] = FluentMsg.ScrollBarScrollHere;
        resources["StringScrollBarTop"] = FluentMsg.ScrollBarTop;
        resources["StringScrollBarBottom"] = FluentMsg.ScrollBarBottom;
        resources["StringScrollBarPageUp"] = FluentMsg.ScrollBarPageUp;
        resources["StringScrollBarPageDown"] = FluentMsg.ScrollBarPageDown;
        resources["StringScrollBarScrollUp"] = FluentMsg.ScrollBarScrollUp;
        resources["StringScrollBarScrollDown"] = FluentMsg.ScrollBarScrollDown;
        resources["StringScrollBarLeftEdge"] = FluentMsg.ScrollBarLeftEdge;
        resources["StringScrollBarRightEdge"] = FluentMsg.ScrollBarRightEdge;
        resources["StringScrollBarPageLeft"] = FluentMsg.ScrollBarPageLeft;
        resources["StringScrollBarPageRight"] = FluentMsg.ScrollBarPageRight;
        resources["StringScrollBarScrollLeft"] = FluentMsg.ScrollBarScrollLeft;
        resources["StringScrollBarScrollRight"] = FluentMsg.ScrollBarScrollRight;
    }
}
