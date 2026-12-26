using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>The key that a text names for a command (<c>docs/design/localization/FORMATTING.md</c> §15).</summary>
[Collection(ProcessSettings.Name)]
public sealed class CommandKeysTests : IDisposable
{
    private readonly Keys _keys = new();

    public CommandKeysTests() => Loc.CommandKeys = _keys;

    public void Dispose() => Loc.CommandKeys = null;

    /// <summary>The front end's key map is asked at every use, so a text shows a new key at once.</summary>
    [Fact]
    public void Text_shows_the_key_that_the_command_has_now()
    {
        using var scope = Loc.UseForTest(LanguageRegistry.English);
        var text = LocalizedText.Of(MessageArg.Command(CommandIds.Copy));

        Assert.Equal("Copy the marked files", text);
        _keys.Copy = KeyNames.Chord("Ctrl+D");
        Assert.Equal("Ctrl+D", text);
        Assert.Equal("Ctrl+D", text.ToEnglish());
        Assert.Equal(KeyNames.Chord("Ctrl+D"), Assert.Single(text.ToSegments()).Key);
    }

    [Fact]
    public void Process_without_a_key_map_shows_the_default_keys()
    {
        Loc.CommandKeys = null;

        Assert.Equal(KeyNames.Chord("F5"), DefaultCommandKeys.Instance.FirstChord(CommandIds.Copy));
        Assert.Null(DefaultCommandKeys.Instance.FirstChord(CommandIds.TestArchive));
        Assert.Equal("Test archive integrity", DefaultCommandKeys.Instance.Title(CommandIds.TestArchive));
        Assert.Null(DefaultCommandKeys.Instance.Title("no.such.command"));
        Assert.Equal("F5", LocalizedText.Of(MessageArg.Command(CommandIds.Copy)).ToEnglish());
    }

    private sealed class Keys : ICommandKeySource
    {
        public KeyChord? Copy { get; set; }
        public KeyChord? FirstChord(string commandId) => commandId == CommandIds.Copy ? Copy : null;
        public LocalizedText? Title(string commandId) => LocalizedText.Rendered("Copy the marked files");
    }
}
