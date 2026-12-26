using FileCat.App.Messages;
using FileCat.Tests;

namespace FileCat.App.Tests;

public sealed class ProcessCatalogsTests
{
    [Fact]
    public void Lists_every_component() => ComponentCatalogs.AssertAre(ProcessCatalogs.All, typeof(Program).Assembly);
}
