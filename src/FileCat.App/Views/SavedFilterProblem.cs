using FileCat.Core.Localization;

namespace FileCat.App.Views;

/// <summary>The part of a saved filter's definition that is wrong.</summary>
internal enum FilterDefinitionField
{
    Name,
    Mask,
}

/// <summary>What is wrong with a list of saved filters: the message, the part at fault, and the name of its filter as typed.</summary>
internal sealed record SavedFilterProblem(LocalizedText Text, FilterDefinitionField Field, string Filter);
