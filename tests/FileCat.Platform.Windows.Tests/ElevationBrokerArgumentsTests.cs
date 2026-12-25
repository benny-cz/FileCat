using System.Runtime.InteropServices;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Platform.Windows.Elevation;
using BrokerProgram = FileCat.PrivilegedHost.Program;

namespace FileCat.Platform.Windows.Tests;

/// <summary>
/// The tests in here start the texts of the whole process as the helper does, with direction marks. No other test runs beside
/// them, and they leave the marks as they were.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class HelperStartCollection
{
    internal const string Name = "Start of the administrator helper";
}

/// <summary>What FileCat hands to the administrator helper: one plan, and the language of the question about it.</summary>
[Collection(HelperStartCollection.Name)]
public sealed partial class ElevationBrokerArgumentsTests : IDisposable
{
    private readonly bool _hadMarks = Loc.IsolationEnabled;

    public void Dispose() => Loc.IsolationEnabled = _hadMarks;

    private const string Plan = @"\\?\Volume{f1e6d606-a052-4ae1-bfc7-d948f4f16fb3}\Users\Some One\exchange\plan.json";
    private static readonly string Hash = new('a', 64);

    [Fact]
    public void Arguments_carry_the_language_ID()
    {
        // English that nobody has asked for is what the helper speaks anyway.
        Assert.Equal($"--plan \"{Plan}\" --sha256 {Hash}", ElevationBroker.Arguments(Plan, Hash));

        foreach (string id in new[] { "en", "pt-BR" })
        {
            using var scope = Loc.UseForTest(new UiLanguage(new RegistryEntry { Id = id, State = LanguageState.Reviewed, Enabled = true }));
            Assert.Equal($"--plan \"{Plan}\" --sha256 {Hash} --ui-language {id}", ElevationBroker.Arguments(Plan, Hash));
        }
    }

    [Theory]
    [InlineData("", "en", LanguageSource.English)]
    [InlineData(" --ui-language en", "en", LanguageSource.Argument)]
    [InlineData(" --ui-language=en", "en", LanguageSource.Argument)]
    // A language that cannot be read is no reason to refuse what the person has approved.
    [InlineData(" --ui-language", "en", LanguageSource.English)]
    [InlineData(" --ui-language=", "en", LanguageSource.English)]
    [InlineData(" --ui-language en --ui-language en", "en", LanguageSource.English)]
    public void Helper_parses_the_optional_pair(string pair, string language, LanguageSource source)
    {
        var (isAccepted, decision) = Parse($"--plan \"{Plan}\" --sha256 {Hash}{pair}");
        Assert.True(isAccepted);
        Assert.Equal((language, source), (decision.Language.Id, decision.Source));
    }

    [Theory]
    [InlineData(" --ui-language en more")]
    [InlineData(" more")]
    [InlineData(" more --ui-language en")]
    [InlineData(" --ui-language --plan x")]
    public void Any_other_argument_is_refused(string rest) => Assert.False(Parse($"--plan \"{Plan}\" --sha256 {Hash}{rest}").IsAccepted);

    [Fact]
    public void The_language_does_not_stand_before_the_plan() => Assert.False(Parse($"--ui-language en --plan \"{Plan}\" --sha256 {Hash}").IsAccepted);

    [Theory]
    [InlineData("tlh")]
    [InlineData("EN")]
    [InlineData("../en")]
    public void Helper_runs_in_English_for_an_ID_that_is_not_registered(string id)
    {
        var (isAccepted, decision) = Parse($"--plan \"{Plan}\" --sha256 {Hash} --ui-language {id}");
        Assert.True(isAccepted);
        Assert.Equal(("en", LanguageSource.English), (decision.Language.Id, decision.Source));
        Assert.Single(decision.Diagnostics);
    }

    /// <summary>The helper's own first steps with the command line that Windows gives it.</summary>
    private static (bool IsAccepted, LanguageDecision Decision) Parse(string commandLine)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The administrator helper is a Windows program.");
        using var elevated = ProcessAuthority.Assume(true); // As the helper always is.
        string[] remaining = BrokerProgram.StartLanguage(Split(commandLine), out var decision);
        bool isAccepted = BrokerProgram.TryParse(remaining, out string plan, out string hash);
        if (isAccepted) Assert.Equal((Plan, Hash), (plan, hash));
        return (isAccepted, decision);
    }

    private static unsafe string[] Split(string commandLine)
    {
        char** arguments = CommandLineToArgv("FileCat.PrivilegedHost.exe " + commandLine, out int count);
        Assert.True(arguments is not null);
        try
        {
            string[] all = new string[count - 1];
            for (int i = 0; i < all.Length; i++) all[i] = new string(arguments[i + 1]);
            return all;
        }
        finally { Marshal.FreeHGlobal((nint)arguments); }
    }

    [LibraryImport("shell32.dll", EntryPoint = "CommandLineToArgvW", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial char** CommandLineToArgv(string commandLine, out int count);
}
