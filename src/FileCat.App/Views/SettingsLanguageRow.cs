using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.App.Views;

/// <summary>A language in the list of Settings. It names itself, as the items of every chooser do.</summary>
/// <param name="Choice">What the settings store for it: "System" or an ID.</param>
/// <param name="Description">The language's own name, its English name and its state, for a person who cannot read the first.</param>
internal sealed record LanguageItem(string Choice, LocalizedText Text, LocalizedText Description)
{
    public override string ToString() => Text.ToString();
}

/// <summary>
/// The Language row of Settings. Like the other values of that dialog, the selection counts when the dialog is closed with OK;
/// it is stored in a file of its own, which both programs read at their start.
/// </summary>
internal sealed class SettingsLanguageRow
{
    private readonly LanguageSetting _setting;
    private readonly string _stored;
    private readonly LocalizedText _reason;
    private readonly bool _isElevated;

    private SettingsLanguageRow(MainViewModel vm)
    {
        _setting = vm.LanguageSetting;
        _isElevated = ProcessAuthority.IsElevatedOrRoot;
        // Read again: a choice may have been stored since the start, here or by a FileCat beside this one. An elevated FileCat
        // does not use the choice, so it shows the language that it has.
        var stored = _isElevated ? LanguageChoice.Default with { Language = Loc.Language.Id } : LanguageChoiceFile.Read(vm.Services.Paths.SettingsDirectory);
        _stored = stored.Language;
        _reason = ReasonFor(stored.ReadOnly);
        object[] items = _isElevated ? [ItemOf(new LanguageEntry(_stored, Loc.Language, LanguageEntryKind.Language))]
            : Items(LanguageList.Of(LanguageRegistry.All, _setting.Resolve(LanguageChoice.FollowsSystem), _stored));
        List = new ComboBox
        {
            Name = "LanguageList",
            MinWidth = 220,
            IsEnabled = !_isElevated && !stored.ReadOnly,
            SelectionBoxItemTemplate = new FuncDataTemplate<LanguageItem>((item, _) => new TextBlock { Text = item is null ? "" : SelectedText(item), TextTrimming = TextTrimming.CharacterEllipsis }),
        };
        List.ContainerPrepared += (_, e) =>
        {
            if (List.Items[e.Index] is not LanguageItem item) return;
            ToolTip.SetTip(e.Container, item.Description.ToString());
            AutomationProperties.SetName(e.Container, item.Description);
        };
        List.ItemsSource = items;
        List.SelectedItem = items.OfType<LanguageItem>().First(item => item.Choice == _stored);
        List.SelectionChanged += (_, _) => UpdateNote();
        DialogForm.SetLabelIcon(List, new ThemedCommandIcon(CommandIds.Language));
        Note = new TextBlock { Name = "LanguageNote", Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left };
        UpdateNote();
    }

    /// <summary>The row, or null in a build that has no other language than English.</summary>
    internal static SettingsLanguageRow? Create(MainViewModel vm) => LanguageRegistry.HasChoice ? new SettingsLanguageRow(vm) : null;

    internal ComboBox List { get; }

    /// <summary>
    /// Two sentences at most, under the list: why it cannot be changed or what decides the language instead, and which language
    /// FileCat uses later.
    /// </summary>
    internal TextBlock Note { get; }

    /// <summary>The selected choice, as the settings store it.</summary>
    internal string Choice => (List.SelectedItem as LanguageItem)?.Choice ?? _stored;

    internal bool IsChanged => Choice != _stored;

    private static object[] Items(IReadOnlyList<LanguageEntry> entries)
    {
        var items = new List<object>(entries.Count + 1);
        foreach (var entry in entries)
        {
            if (entry.Kind == LanguageEntryKind.Test && !items.OfType<ComboBoxItem>().Any())
            {
                var line = new ComboBoxItem { Content = new Separator(), IsEnabled = false, Focusable = false, IsHitTestVisible = false };
                AutomationProperties.SetName(line, SettingsMsg.LanguageStateTest); // Without a name it would say the type of its content.
                items.Add(line);
            }
            items.Add(ItemOf(entry));
        }
        return [.. items];
    }

    internal static LanguageItem ItemOf(LanguageEntry entry)
    {
        var language = entry.Language;
        // A test language is told from the others by its ID, and so is one that this build does not know. One whose own name no
        // font can show has its English one.
        string endonym = entry.Kind == LanguageEntryKind.Test || language is null ? entry.Choice : FontCoverage.NameOf(language);
        string english = entry.Kind == LanguageEntryKind.Test ? entry.Choice : language?.EnglishName ?? entry.Choice;
        bool isPreview = entry.Kind == LanguageEntryKind.Language && language?.State == LanguageState.Preview;
        var text = entry.Kind switch
        {
            LanguageEntryKind.System => SettingsMsg.SystemDefaultLanguageText(endonym),
            LanguageEntryKind.NotIncluded => SettingsMsg.LanguageNotIncludedThisVersionText(english),
            _ => isPreview ? SettingsMsg.LanguagePreviewText(endonym) : LocalizedText.Of(MessageArg.Name(endonym)),
        };
        if (entry.Kind == LanguageEntryKind.System) return new(entry.Choice, text, text);
        var state = entry.Kind switch
        {
            LanguageEntryKind.Test => SettingsMsg.LanguageStateTestText,
            LanguageEntryKind.NotIncluded => SettingsMsg.LanguageStateNotIncludedText,
            _ => isPreview ? SettingsMsg.LanguageStatePreviewText : LocalizedText.Empty,
        };
        // A name that is the same in English is said once.
        // l10n: same-process (two names of one language are compared with each other, not with a text)
        var names = Fmt.ListOfNames(endonym == english ? [endonym] : [endonym, english], ListKind.Plain);
        return new(entry.Choice, text, state.IsEmpty ? names : Fmt.List([names, state], ListKind.Plain));
    }

    /// <summary>The language that FileCat would use later with the selected choice, when it is another one than now.</summary>
    private UiLanguage? Later => !_isElevated && _setting.Resolve(Choice) is { } language && language.Id != Loc.Language.Id ? language : null;

    private string SelectedText(LanguageItem item) => Later is not null && !_setting.IsOverridden ? SettingsMsg.LanguageAfterRestart(item.Text) : item.Text.ToString();

    private void UpdateNote()
    {
        var later = Later is not { } language ? LocalizedText.Empty
            : _setting.IsOverridden ? LanguageMsg.FileCatUsesLanguageWhenItStartedText(FontCoverage.NameOf(language)) : LanguageMsg.FileCatUsesLanguageAfterRestartText(FontCoverage.NameOf(language));
        string text = Fmt.Sentences(_reason, later).ToString();
        (Note.Text, Note.IsVisible) = (text, text.Length > 0);
        AutomationProperties.SetHelpText(List, text);
    }

    private LocalizedText ReasonFor(bool isFromNewerFileCat) =>
        _isElevated ? OperatingSystem.IsWindows() ? SettingsMsg.AdministratorWindowUsesLanguageWindowThatText : SettingsMsg.FileCatRunAsRootUsesEnglishText
        : isFromNewerFileCat ? SettingsMsg.ThisSettingSavedByNewerFileCatText
        : _setting.Decision.Source switch
        {
            LanguageSource.Argument => SettingsMsg.SetByUiLanguageThisRunText,
            LanguageSource.Environment => SettingsMsg.SetByFilecatuilanguageThisRunText,
            _ => LocalizedText.Empty,
        };

    /// <summary>The icon of a command, drawn again when the theme changes: Settings previews the themes while it is open.</summary>
    private sealed class ThemedCommandIcon : Image
    {
        private readonly string _command;

        public ThemedCommandIcon(string command)
        {
            _command = command;
            (Width, Height, VerticalAlignment) = (16, 16, VerticalAlignment.Center);
            AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
            Redraw();
        }

        protected override Type StyleKeyOverride => typeof(Image);

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            ThemeManager.ThemeChanged += Redraw;
            Redraw();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            ThemeManager.ThemeChanged -= Redraw;
            base.OnDetachedFromVisualTree(e);
        }

        private void Redraw() => Source = CommandIcons.Get(_command);
    }
}
