extern alias tool;

using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;
using FileCat.Tests;
using tool::FileCat.Localization.Tool;
using FixtureCatalogs = FileCat.Localization.Tests.Support.FixtureCatalogs;

namespace FileCat.Localization.Tests;

/// <summary>The three pseudo-languages are in every build for tests and in no other (main plan §4.14).</summary>
public sealed class TestLanguageTests
{
    private const string ReleaseForm = "FILECAT_RELEASE_FORM";
    private static readonly string[] s_pseudo = ["qps-ploc", "qps-ploca", "qps-plocm"];

    [Fact]
    public void Pseudo_languages_are_registered_in_a_test_build() =>
        Assert.True(!s_pseudo.Except(LanguageRegistry.All.Where(l => l.State == LanguageState.Test).Select(l => l.Id)).Any(), "build with -p:FileCatTestLanguages=true");

    [Theory]
    [InlineData("qps-ploc", "[]")]
    [InlineData("qps-ploca", "［］")]
    [InlineData("qps-plocm", "[]")]
    public void Fixture_message_renders_in_each(string language, string brackets)
    {
        using var files = new FixtureRepository();
        files.WriteMessages("""
            "Files": { "text": { "one": "There is {count} file here", "other": "There are {count} files here" }, "args": { "count": "count" }, "plural": "count", "role": "status" }
            """);
        var set = SourceSet.Read(new Repository(files.Root), _ => true, new Findings());
        var catalogs = new FixtureCatalogs(files, translations: id => new LanguageTexts(set).Of(set.Languages!.Find(id)!));
        using var scope = Loc.UseForTest(language);

        // The fixture's own message, and one that the build has for this language.
        string own = Loc.Format(catalogs.Table(), catalogs.Message("Files"), 0, 3, true, MessageArg.Count(3));
        string built = CatalogForTests.Sample(CatalogForTests.Find("Core.Units.Bytes"), "", 1).ToString()!;
        Assert.All([own, built], text => Assert.True(text[0] == brackets[0] && text[^1] == brackets[1] && text.Contains('3'), text));
    }

    /// <summary>What the packages hold. The job <c>localization</c> builds it into a folder of its own.</summary>
    [Fact]
    public void Release_form_has_no_test_language()
    {
        string? folder = Environment.GetEnvironmentVariable(ReleaseForm);
        Assert.SkipWhen(string.IsNullOrEmpty(folder), $"Build the release form with dotnet build src/FileCat.Core -c Release -p:FileCatTestLanguages=false -o <folder>, and name the folder in {ReleaseForm}.");
        var findings = new Findings();
        var core = Assert.Single(PayloadAssembly.In(folder!, "V-19", findings), a => a.Registry is not null);
        Assert.Empty(findings.All);
        var languages = LanguageRegistry.Parse(core.Registry);
        Assert.Contains(languages, l => l.State == LanguageState.Source);
        Assert.DoesNotContain(languages, l => l.State == LanguageState.Test);
        Assert.DoesNotContain(core.Catalogs.Keys, s_pseudo.Contains);
    }
}
