using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Transfers;

namespace FileCat.Application.Tests;

/// <summary>
/// Problems that code tells apart by a value and not by the words of a message
/// (<c>docs/design/localization/CONVERSION_RULES.md</c> §5). Those of the archive library are in <c>FileCat.Core.Tests</c>.
/// </summary>
public sealed class TypedProblemTests
{
    /// <summary>The review of a copy counts the sources that this account may not read.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public async Task T17_Consumer_decides_by_the_value(string language)
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Windows refuses such a file with an exception of its own."); return; }
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Root reads every file; run as an ordinary user.");
        using var scope = Loc.UseForTest(language);
        using var fixture = new LocalCopyDraftTests.Fixture();
        string refused = Path.Join(fixture.Source, "a.bin");
        File.SetUnixFileMode(refused, UnixFileMode.None);
        await fixture.LoadAsync();
        fixture.Listing.MarkNames(["a.bin", "b.bin"], true);

        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));

        Assert.Equal((2, 1, refused), (review.RootCount, review.UnreadableCount, review.FirstUnreadable));
    }
}
