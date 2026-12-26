using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.App.Tests;

/// <summary>
/// A window of FileCat in a build that has languages in every state, for the tests of the setting that chooses one. What the
/// system prefers, what is stored and what the command line says are given.
/// </summary>
internal sealed class LanguageFixture : IDisposable
{
    internal static readonly UiLanguage Czech = Make("cs", "Czech", "Čeština", LanguageState.Preview);
    internal static readonly UiLanguage German = Make("de", "German", "Deutsch", LanguageState.Reviewed, reviewers: ["Ana Kos", "Ben Vale"]);
    internal static readonly UiLanguage French = Make("fr", "French", "Français", LanguageState.Reviewed, isEnabled: false);
    internal static readonly UiLanguage Ukrainian = Make("uk", "Ukrainian", "Українська", LanguageState.Reviewed);

    /// <summary>English, a preview, a reviewed and a disabled language, one more, and the test languages of this build, which alone have texts.</summary>
    internal static readonly IReadOnlyList<UiLanguage> Languages =
        [LanguageRegistry.English, Czech, German, French, Ukrainian, .. LanguageRegistry.All.Where(language => language.State == LanguageState.Test)];

    private readonly IDisposable _languages, _authority, _fonts;
    private readonly string _root;
    private bool _isClosed;

    /// <param name="stored">What language.json holds; null for no file.</param>
    /// <param name="covers">The languages that an installed font can show; null for all.</param>
    internal LanguageFixture(string? stored = null, string[]? systemTags = null, string? argument = null, string? environment = null,
        bool isElevated = false, IReadOnlyList<UiLanguage>? languages = null, Action<AppPaths>? prepare = null, Func<UiLanguage, bool>? covers = null)
    {
        _languages = LanguageRegistry.UseForTest(languages ?? Languages);
        _fonts = FontCoverage.AssumeForTest(covers ?? (_ => true));
        _authority = ProcessAuthority.Assume(isElevated);
        (Services, Vm, Window, _root) = AccessibilityTests.OpenMainWindow();
        using (ProcessAuthority.Assume(false))
            if (stored is not null) Assert.True(LanguageChoiceFile.Update(Services.Paths.SettingsDirectory, edit => edit.Language = stored));
        prepare?.Invoke(Services.Paths);
        string[] tags = systemTags ?? [];
        Vm.LanguageSetting = new LanguageSetting(Decide(tags, Stored, argument, environment, isElevated), choice => Loc.Resolve(choice, null, tags, LanguageRegistry.All));
    }

    internal AppServices Services { get; }
    internal MainViewModel Vm { get; }
    internal MainWindow Window { get; }

    internal LanguageChoice Stored => LanguageChoiceFile.Read(Services.Paths.SettingsDirectory);
    internal string ChoiceFile => Path.Combine(Services.Paths.SettingsDirectory, LanguageChoiceFile.FileName);

    internal ComboBox List => Window.GetVisualDescendants().OfType<ComboBox>().Single(list => list.Name == "LanguageList");
    internal IEnumerable<LanguageItem> Items => List.Items.OfType<LanguageItem>();
    internal string? ClosedText => List.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text))?.Text;
    internal string Note => Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "LanguageNote") is { IsVisible: true } note ? note.Text ?? "" : "";

    /// <summary>The open dialogs, the topmost last.</summary>
    internal IReadOnlyList<DialogCard> Cards => [.. Window.GetVisualDescendants().OfType<DialogCard>()];

    /// <summary>How a start with these inputs decides.</summary>
    internal static LanguageDecision Decide(string[] systemTags, LanguageChoice? stored = null, string? argument = null, string? environment = null, bool isElevated = false) =>
        LanguageSelection.Decide(new LanguageInputs(argument, environment, isElevated ? null : stored ?? LanguageChoice.Default, systemTags, isElevated,
            StartKind.Application, LanguageRegistry.All, FrontEnd.Desktop, CanShow: null));

    internal static string TextOf(Visual visual) => string.Join('\n', visual.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text));

    internal static IReadOnlyList<Button> ButtonsOf(DialogCard card) =>
        [.. card.GetVisualDescendants().OfType<Button>().Where(button => button != card.CloseButton && button.Content is string && button.IsEffectivelyVisible)];

    /// <summary>Opens Settings as the command “Language…” does.</summary>
    internal Task OpenSettings()
    {
        var showing = SettingsDialog.ShowAsync(Vm, SettingsPage.Appearance, atLanguage: true);
        Layout();
        return showing;
    }

    internal void Select(string choice)
    {
        List.SelectedItem = Items.Single(item => item.Choice == choice);
        Layout();
    }

    /// <summary>Presses a button of the topmost dialog.</summary>
    internal void Press(string text)
    {
        ButtonsOf(Cards[^1]).Single(button => button.Content as string == text).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout();
    }

    /// <summary>Waits until a dialog with this button is on top.</summary>
    internal Task<DialogCard> CardWith(string button) => When(() => Cards.LastOrDefault() is { } card && ButtonsOf(card).Any(b => b.Content as string == button) ? card : null);

    internal async Task<T> When<T>(Func<T?> read) where T : class
    {
        for (int i = 0; ; i++)
        {
            Layout();
            if (read() is { } value) return value;
            Assert.True(i < 500, "What the test waits for did not come.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    internal Task Until(Func<bool> condition) => When(() => condition() ? this : null);

    internal void Layout()
    {
        Dispatcher.UIThread.RunJobs();
        Window.UpdateLayout();
    }

    /// <summary>Closes the window and lets go of its files; a second call does nothing.</summary>
    internal void Close()
    {
        if (_isClosed) return;
        _isClosed = true;
        AppRestart.Cancel();
        AccessibilityTests.Close(Services, Window, _root);
    }

    public void Dispose()
    {
        Close();
        _authority.Dispose();
        _languages.Dispose();
        _fonts.Dispose();
    }

    internal static UiLanguage Make(string id, string english, string endonym, LanguageState state, bool isEnabled = true, string[]? reviewers = null, string script = "Latn", string sample = "") =>
        new(new RegistryEntry
        {
            Id = id, Name = english, Endonym = endonym, Script = script, State = state, Enabled = isEnabled, Match = [id], Windows = id, Reviewers = reviewers ?? [], Sample = sample,
        });
}
