using System.Diagnostics;
using FileCat.App.Services;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

/// <summary>What an ordinary window hands to the administrator window that it opens: its language and the one thing to do there.</summary>
public sealed class AdministratorWindowArgumentsTests
{
    private const string Volume = @"\\?\Volume{f1e6d606-a052-4ae1-bfc7-d948f4f16fb3}";
    private static readonly string Hash = new('a', 64);

    [Fact]
    public void Start_info_carries_the_language_ID()
    {
        // Nobody has asked for English here: the other window finds that out for itself, and leaves Windows' own texts alone.
        foreach (var (start, request) in Routes()) Assert.Equal(["--new-instance", .. request], start.ArgumentList);

        foreach (string id in new[] { "en", "pt-BR" })
        {
            using var scope = Loc.UseForTest(new UiLanguage(new RegistryEntry { Id = id, State = LanguageState.Reviewed, Enabled = true }));
            foreach (var (start, request) in Routes())
            {
                Assert.Equal(["--ui-language", id, "--new-instance", .. request], start.ArgumentList);
                // The other window takes the language off before it reads the rest.
                var (language, remaining, isInvalid) = LanguageArguments.Take([.. start.ArgumentList], 0);
                Assert.Equal((id, false), (language, isInvalid));
                Assert.Equal(["--new-instance", .. request], remaining);
            }
        }
    }

    [Fact]
    public void No_other_option_of_the_ordinary_window_is_passed()
    {
        using var scope = Loc.UseForTest("en");
        foreach (var (start, request) in Routes())
        {
            Assert.Equal(3 + request.Length, start.ArgumentList.Count);
            var options = StartupOptions.Parse(LanguageArguments.Take([.. start.ArgumentList], 0).Remaining);
            Assert.True(options.NewInstance);
            Assert.Empty(options.ToForwardArgs()); // no folder, no list and no workspace
            Assert.Equal((null, null, null), (options.Profile, options.DataRoot, options.BenchmarkOut));
            object?[] requests = [options.StartupJournal, options.AdministratorFolder, options.AdministratorLinkReview, options.AdministratorRequest];
            Assert.Equal(request.Length == 0 ? 0 : 1, requests.Count(r => r is not null));
        }
    }

    private static (ProcessStartInfo Start, string[] Request)[] Routes() =>
    [
        (AdministratorWindow.CreateStartInfo(), []),
        (AdministratorWindow.CreateStartInfo(new Location(Schemes.Journal, "C:\\", session: Volume)), [StartupOptions.OpenJournalArgument, "C:\\", Volume]),
        (AdministratorWindow.CreateStartInfo(folder: ("D:\\x y\\", Volume)), [StartupOptions.ReopenFolderArgument, "D:\\x y\\", Volume]),
        (AdministratorWindow.CreateStartInfo(linkReview: ("C:\\links.json", Hash)), [StartupOptions.ReviewLinksArgument, "C:\\links.json", Hash]),
        (AdministratorWindow.CreateStartInfo(task: ("C:\\task.json", Hash)), [StartupOptions.AdministratorTaskArgument, "C:\\task.json", Hash]),
    ];
}
