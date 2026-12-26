using FileCat.Core.Localization;

namespace FileCat.App.Tests;

/// <summary>
/// FileCat knows a missing X display by the text of Avalonia's own exception, which is another program's text and is the same
/// in every language (<c>CONVERSION_RULES.md</c> §5, T-30). So the language of FileCat decides only how it says why it
/// cannot start, never whether it does (<see cref="NoDisplayStartupTests"/> starts the program without a display).
/// </summary>
public sealed class StartupDisplayFailureTests
{
    private const string Failure = "XOpenDisplay failed";

    private static readonly (Exception Failure, string? Display, bool Explained)[] Cases =
    [
        (new Exception(Failure), null, true),
        (new Exception(Failure), "", true),
        (new Exception(Failure), ":5", true),
        (new InvalidOperationException(Failure), ":0", false),
        (new Exception(Failure + " for another reason"), ":0", false),
        (new Exception("[" + Failure + "]"), ":0", false),
        (new DllNotFoundException("libX11.so.6"), null, false),
    ];

    private static LocalizedText?[] Messages(string language)
    {
        using var scope = Loc.UseForTest(language);
        return [.. Cases.Select(item => Program.NoDisplayMessage(item.Failure, item.Display))];
    }

    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    [InlineData("qps-plocm")]
    public void The_same_failures_are_explained_in_every_language(string language)
    {
        var messages = Messages(language);
        Assert.Equal(Cases.Select(item => item.Explained), messages.Select(message => message is not null));
        Assert.Equal(Messages("en"), messages); // the same message of the catalog, about the same display
    }

    [Fact]
    public void The_explanation_is_in_the_language_of_FileCat_and_names_the_display_as_it_is()
    {
        using var language = Loc.UseForTest("qps-ploc");
        string none = Program.NoDisplayMessage(new Exception(Failure), null)!.ToString();
        string refused = Program.NoDisplayMessage(new Exception(Failure), "server.example:5.0")!.ToString();
        Assert.All(new[] { none, refused }, text => Assert.Matches(@"^\[.+\]$", text));
        Assert.NotEqual(none, refused);
        Assert.Contains("server.example:5.0", refused, StringComparison.Ordinal);
    }
}
