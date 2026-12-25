using Avalonia.Headless.XUnit;
using FileCat.App.Services;
using FileCat.Core.Localization;

namespace FileCat.Rendering.Tests;

public sealed class FontCoverageRenderingTests
{
    /// <summary>The fonts of the machine that runs the test: every one has the letter a, and none a character that Unicode leaves to private use.</summary>
    [AvaloniaFact]
    public void Covers_asks_the_fonts_that_draw()
    {
        Assert.True(FontCoverage.Covers(WithSample("x-covered", "ab")));
        Assert.False(FontCoverage.Covers(WithSample("x-uncovered", "a" + char.ConvertFromUtf32(0x10FFFD))));
    }

    private static UiLanguage WithSample(string id, string sample) => new(new RegistryEntry { Id = id, Name = id, Endonym = id, Script = "Cyrl", State = LanguageState.Reviewed, Enabled = true, Sample = sample });
}
