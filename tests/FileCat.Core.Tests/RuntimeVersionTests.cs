using System.Reflection;
namespace FileCat.Core.Tests;

public class RuntimeVersionTests
{
    // global.json's SDK brings an older runtime than the packages do, and a test runs on the newest one installed. CI's test
    // jobs install the packages' runtime first and then ask for this check (eng/Install-ShippedRuntime.ps1).
    [Fact]
    public void Tests_in_CI_run_on_the_runtime_that_the_packages_ship()
    {
        string shipped = typeof(RuntimeVersionTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(item => item.Key == "FileCatServicedRuntimeVersion").Value!;
        Assert.SkipUnless(Environment.GetEnvironmentVariable("FILECAT_REQUIRE_SHIPPED_RUNTIME") == "1",
            $"Only CI asks for the packages' runtime, .NET {shipped}. This is .NET {Environment.Version}.");
        Assert.True(Environment.Version >= Version.Parse(shipped), $"The packages ship .NET {shipped}. This is .NET {Environment.Version}.");
    }
}
