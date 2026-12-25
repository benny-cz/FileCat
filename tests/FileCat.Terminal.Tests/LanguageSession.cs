using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal.Tests;

/// <summary>
/// A session of a FileCat with the languages that a test gives. What is stored, what the system prefers, what the command line
/// says and what the terminal can show are given too.
/// </summary>
internal sealed class LanguageSession : IDisposable
{
    private const string Title = "=^.^=  LANGUAGE";

    private readonly IDisposable _languages, _authority;
    private readonly string[] _systemTags;
    private readonly string? _argument, _environment;
    private readonly bool _isElevated;
    private readonly Func<UiLanguage, CannotShowReason?> _cannotShow;

    internal LanguageSession(string? stored = null, string[]? systemTags = null, string? argument = null, string? environment = null,
        bool isElevated = false, IReadOnlyList<UiLanguage>? languages = null, Action<string>? prepare = null, Func<UiLanguage, CannotShowReason?>? cannotShow = null)
    {
        (_systemTags, _argument, _environment, _isElevated, _cannotShow) = (systemTags ?? [], argument, environment, isElevated, cannotShow ?? (_ => null));
        _languages = LanguageRegistry.UseForTest(languages ?? LanguageRegistry.All);
        _authority = ProcessAuthority.Assume(isElevated);
        Harness = new TerminalPanelHarness();
        File.WriteAllText(Path.Join(Harness.Source, "one.txt"), "one");
        if (stored is not null) Change(edit => edit.Language = stored);
        prepare?.Invoke(Harness.Settings);
        Start(Harness.Start);
    }

    /// <summary>A language without texts of its own, so that its texts are the English ones.</summary>
    internal static UiLanguage Make(string id, string english, string endonym, LanguageState state, bool isEnabled = true, string script = "Latn") =>
        new(new RegistryEntry { Id = id, Name = english, Endonym = endonym, Script = script, State = state, Enabled = isEnabled, Match = [id], Windows = id });

    internal TerminalPanelHarness Harness { get; }
    internal LanguageChoice Stored => LanguageChoiceFile.Read(Harness.Settings);
    internal string ChoiceFile => Path.Join(Harness.Settings, LanguageChoiceFile.FileName);
    internal string Status => TextDirection.StripIsolates(Harness.Session.StatusForTests);

    internal void Restart() => Start(Harness.Restart);

    internal void OpenPage()
    {
        Assert.True(Harness.Wait(frame => frame.Contains("one.txt", StringComparison.Ordinal)), Harness.Frame());
        Harness.OpenAction(LanguageMsg.Language);
        Assert.Contains(Title, Harness.Frame(), StringComparison.Ordinal);
    }

    /// <summary>The rows of the frame, without the spaces at their ends.</summary>
    internal string[] Rows(int width = 80, int height = 24) => [.. TextDirection.StripIsolates(Harness.Frame(width, height)).ReplaceLineEndings("\n").Split('\n').Select(row => row.TrimEnd())];

    /// <summary>The items of the list: the chosen one, and the one under the cursor, with their marks.</summary>
    internal string[] Items() => [.. Rows().Skip(3).TakeWhile(row => row.Length > 0)];

    private void Change(Action<LanguageChoiceEdit> edit)
    {
        using (ProcessAuthority.Assume(false)) Assert.True(LanguageChoiceFile.Update(Harness.Settings, edit));
    }

    private bool IsWritten()
    {
        string held = ChoiceFile + ".writer.lock";
        if (!File.Exists(held)) return true;
        try
        {
            using var free = new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException) { return !File.Exists(held); }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Starts, and decides the language as this start would.</summary>
    private void Start(Action start)
    {
        start();
        var decision = LanguageSelection.Decide(new LanguageInputs(_argument, _environment, _isElevated ? null : Stored, _systemTags, _isElevated,
            StartKind.Terminal, LanguageRegistry.All, FrontEnd.Terminal, CanShow: language => _cannotShow(language) is null));
        Harness.Session.CannotShow = _cannotShow;
        Harness.Session.LanguageSetting = new LanguageSetting(decision, choice => Loc.Resolve(choice, language => _cannotShow(language) is null, _systemTags, LanguageRegistry.All));
    }

    public void Dispose()
    {
        // A notice that was shown is written down beside the pages. Its folder can go when the writer has let go of its lock.
        SpinWait.SpinUntil(IsWritten, TimeSpan.FromSeconds(15));
        Harness.Dispose();
        _authority.Dispose();
        _languages.Dispose();
    }
}
