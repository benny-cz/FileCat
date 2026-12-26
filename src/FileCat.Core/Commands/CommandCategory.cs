using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Commands;

/// <summary>The group of a command: the keyboard reference filters by it, the command search finds commands by its name.</summary>
public enum CommandCategory { File, Mark, Navigate, Panels, Tabs, View, Commands, Application, Find, DiskUsage }

public static class CommandCategoryText
{
    /// <summary>The group's name.</summary>
    public static LocalizedText DisplayName(this CommandCategory category) => NamesMsg.CommandCategoryNameText(category);
}
