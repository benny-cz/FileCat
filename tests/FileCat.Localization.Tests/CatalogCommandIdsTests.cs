extern alias tool;

using FileCat.Core.Commands;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

public sealed class CatalogCommandIdsTests
{
    /// <summary>
    /// A text that shows a command's key names the command by its ID. The tool knows no commands, and the program writes
    /// nothing for an ID that it does not have.
    /// </summary>
    [Fact]
    public void Every_command_placeholder_names_a_registered_command()
    {
        string root = Repository.FindRoot(AppContext.BaseDirectory) ?? throw new InvalidOperationException("The tests run outside the repository.");
        var commands = CommandRegistry.CreateDefault().All.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var messages = SourceSet.Read(new Repository(root), _ => true, new Findings()).Catalogs.SelectMany(c => c.Messages);

        Assert.DoesNotContain(messages.SelectMany(m => m.Args.Select(a => (m.Id, a.CommandId))), named => named.CommandId is not null && !commands.Contains(named.CommandId));
    }
}
