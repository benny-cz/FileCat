using Avalonia.Headless.XUnit;
using FileCat.Core.Inspect;
using FileCat.Platform.Windows.Shell;
using Fixture = FileCat.App.Tests.ArchiveCreationWorkflowTests.Fixture;

namespace FileCat.App.Tests;

public sealed class CabinetTrustWiringTests
{
    [AvaloniaFact]
    public async Task The_verifier_is_set_on_Windows_when_the_helper_exists_and_nowhere_else()
    {
        using (var fixture = await Fixture.Open())
        {
            if (OperatingSystem.IsWindows() && ShellHostClient.FindExecutable() is not null)
                Assert.IsType<CabinetTrustVerifier>(Inspectors.TrustVerifier);
            else
                Assert.Null(Inspectors.TrustVerifier);
        }
        Assert.Null(Inspectors.TrustVerifier);
    }
}
