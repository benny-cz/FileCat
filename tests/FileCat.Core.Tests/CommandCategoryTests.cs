using FileCat.Core.Commands;

namespace FileCat.Core.Tests;

/// <summary>The group of a command, as a value (rule T-55 of <c>CONVERSION_RULES.md</c> §5).</summary>
public sealed class CommandCategoryTests
{
    [Theory]
    [InlineData(CommandIds.Copy, CommandCategory.File, "File")]
    [InlineData(CommandIds.MarkAll, CommandCategory.Mark, "Mark")]
    [InlineData(CommandIds.Parent, CommandCategory.Navigate, "Navigate")]
    [InlineData(CommandIds.SwapPanels, CommandCategory.Panels, "Panels")]
    [InlineData(CommandIds.NewTab, CommandCategory.Tabs, "Tabs")]
    [InlineData(CommandIds.ToggleToolbar, CommandCategory.View, "View")]
    [InlineData(CommandIds.FindFiles, CommandCategory.Commands, "Commands")]
    [InlineData(CommandIds.Settings, CommandCategory.Application, "Application")]
    [InlineData(CommandIds.FindRun, CommandCategory.Find, "Find")]
    [InlineData(CommandIds.DiskSpaceEnter, CommandCategory.DiskUsage, "Disk usage")]
    public void Producer_sets_the_value(string command, CommandCategory category, string name)
    {
        Assert.Equal(category, CommandRegistry.CreateDefault().Get(command)!.Category);
        Assert.Equal(name, category.DisplayName());
    }

    [Fact]
    public void Every_group_has_commands_and_a_name_of_its_own()
    {
        var groups = CommandRegistry.CreateDefault().All.GroupBy(c => c.Category).ToDictionary(g => g.Key, g => g.Count());

        Assert.Equal(Enum.GetValues<CommandCategory>().Order(), groups.Keys.Order());
        Assert.Equal(groups.Count, groups.Keys.Select(g => g.DisplayName().ToString()).Distinct(StringComparer.CurrentCultureIgnoreCase).Count());
    }
}
