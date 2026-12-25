using FileCat.Core.Localization;

namespace FileCat.App.Views;

/// <summary>What a line of About FileCat tells. The dialog finds a line by it, not by its label.</summary>
internal enum AboutFactKey
{
    System,
    Account,
    Runtime,
    Theme,
    Language,
    Profile,
    Settings,
    LocalData,
}

/// <summary>One line of About FileCat, for the dialog and for "Copy details".</summary>
internal sealed record AboutFact(AboutFactKey Key, LocalizedText Label, LocalizedText Value);
