using FileCat.Platform.Windows.Analysis;

namespace FileCat.Platform.Windows.Tests;

public sealed partial class AnalysisWindowsTests
{
    [Fact]
    public Task NativeSourcesExcludePrivateRootsWhenSecureScratchIsUnavailable()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "The private Windows analysis backend requires Windows.");
        return AnalysisNativeMemoryFallbackCases.Run(path => new WindowsAnalysisBackend(path));
    }
}
