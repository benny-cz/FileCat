using FileCat.Core.Localization;
using Xunit;

namespace FileCat.Tests;

public sealed class TestHostTests
{
    [Fact]
    public void Every_test_assembly_sets_the_flag() => Assert.True(Loc.TestHost, "tests/TestHost.cs did not run in this process.");
}
