using Avalonia.Controls;
using FileCat.App.Messages;
using FileCat.Core.Localization;
using FileCat.Core.Tools;

namespace FileCat.App.Views;

/// <summary>What a preview of an invocation belongs to.</summary>
internal enum PreviewedTool
{
    Command,
    Association,
}

/// <summary>A list of definitions that Settings also shows as text.</summary>
internal enum DefinitionList
{
    Association,
    Command,
    Filter,
}

/// <summary>The value of a setting that a box switches.</summary>
internal enum SwitchState
{
    Off,
    On,
}

/// <summary>What a font is chosen for.</summary>
internal enum FontUse
{
    Interface,
    PanelList,
    Content,
}

/// <summary>Where a panel of an imported workspace stands.</summary>
internal enum PanelPlace
{
    Only,
    Top,
    Bottom,
    Left,
    Right,
}

/// <summary>The names that people see for tokens that settings store. The tokens are what FileCat stores and compares.</summary>
internal static class SettingsTokens
{
    internal static readonly (string Token, LocalizedText Name)[] AssociationActions =
    [
        (Associations.View, SettingsMsg.AssociationActionViewText),
        (Associations.Edit, SettingsMsg.AssociationActionEditText),
        (Associations.Open, SettingsMsg.AssociationActionOpenText),
    ];

    [Technical]
    internal static readonly (string Token, LocalizedText Name)[] RuleKinds =
    [
        ("Any", SettingsMsg.RuleKindAnyText),
        ("File", SettingsMsg.RuleKindFileText),
        ("Folder", SettingsMsg.RuleKindFolderText),
    ];

    [Technical]
    internal static readonly (string Token, LocalizedText Name)[] RuleAttributes =
    [
        ("None", SettingsMsg.RuleAttributeNoneText),
        ("Compressed", SettingsMsg.RuleAttributeCompressedText),
        ("Encrypted", SettingsMsg.RuleAttributeEncryptedText),
        ("Hidden", SettingsMsg.RuleAttributeHiddenText),
        ("System", SettingsMsg.RuleAttributeSystemText),
        ("Link", SettingsMsg.RuleAttributeLinkText),
    ];

    /// <summary>The stored form of dates as the region of the operating system writes them.</summary>
    [Technical]
    internal const string RegionalDateFormat = "Culture";

    /// <summary>A date format in a list: a pattern stands for itself, also one that somebody typed into the settings file.</summary>
    internal static LocalizedText DateFormatName([Technical] string format) =>
        format == RegionalDateFormat ? SettingsMsg.RegionalDateFormatText : LocalizedText.Of(MessageArg.Text(format));

    /// <summary>A shell in a list: programs have their own names.</summary>
    internal static LocalizedText ShellName([Technical] string token) =>
        token == "auto" ? SettingsMsg.AutomaticShellText : LocalizedText.Of(MessageArg.Code(token));

    /// <summary>The name of a stored token. One that this version does not know is shown as it is stored.</summary>
    internal static LocalizedText NameOf((string Token, LocalizedText Name)[] names, [Technical] string? token)
    {
        foreach (var (known, name) in names)
            if (known == token) return name;
        return LocalizedText.Of(MessageArg.Text(token));
    }
}

/// <summary>A list whose choices are stored as tokens: it shows a name for each of them and gives back the token.</summary>
internal sealed class TokenBox : ComboBox
{
    private readonly string[] _tokens;

    public TokenBox(params IEnumerable<(string Token, LocalizedText Name)> choices)
    {
        var all = choices.ToList();
        _tokens = [.. all.Select(choice => choice.Token)];
        ItemsSource = all.Select(choice => choice.Name.ToString()).ToArray();
    }

    /// <summary>The token of the selected choice; null when none is selected. A token without a choice selects none.</summary>
    [Technical]
    public string? Token
    {
        get => SelectedIndex is var index && index >= 0 && index < _tokens.Length ? _tokens[index] : null;
        set => SelectedIndex = Array.IndexOf(_tokens, value);
    }

    protected override Type StyleKeyOverride => typeof(ComboBox);
}
