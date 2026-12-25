using FileCat.PrivilegedHost.Messages;
using FileCat.Tests;

namespace FileCat.Platform.Windows.Tests;

public sealed class ProcessCatalogsTests
{
    /// <summary>The administrator helper is the third program with a list; its tests are in this project.</summary>
    [Fact]
    public void Lists_every_component() => ComponentCatalogs.AssertAre(ProcessCatalogs.All, typeof(PrivilegedHost.Program).Assembly);
}
