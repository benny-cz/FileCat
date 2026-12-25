using FileCat.Terminal.Messages;
using FileCat.Tests;

namespace FileCat.Terminal.Tests;

public sealed class ProcessCatalogsTests
{
    [Fact]
    public void Lists_every_component() => ComponentCatalogs.AssertAre(ProcessCatalogs.All, typeof(TerminalEntry).Assembly);
}
