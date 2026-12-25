using System.Text.Json;
using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The key file holds the stored names of keys, and the screen shows the names of the language in the terminal's form. No
/// text that is shown is ever stored, so a file reads the same in every language.
/// </summary>
public sealed class TerminalKeyFileTests
{
    /// <summary>filecat-tui only reads its key file, so this one was written by hand in the form that 1.2.0's documentation shows.</summary>
    [Fact]
    public void File_written_by_the_baseline_loads()
    {
        var registry = CommandRegistry.CreateDefault();
        using var language = Loc.UseForTest(OtherNames());
        var overrides = TerminalKeyOverrides.Load(Path.Combine(AppContext.BaseDirectory, "Baseline", "terminal-keys.json"), registry, out LocalizedText? problem);
        Assert.Null(problem);
        Assert.Equal(["Ctrl+Alt+PgDn"], Assert.Contains(CommandIds.Settings, Assert.IsAssignableFrom<IReadOnlyDictionary<string, string[]>>(overrides)));
        var keymap = new Keymap(registry, overrides);
        Assert.Empty(keymap.Conflicts);
        Assert.Equal(CommandIds.Settings, keymap.Resolve(new KeyChord("PageDown", KeyMods.Ctrl | KeyMods.Alt), CommandContext.Panel));
        Assert.Equal("Strg+Alt+BildAb", keymap.GetGestureText(CommandIds.Settings));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Written_file_holds_invariant_forms(bool otherNames)
    {
        var registry = CommandRegistry.CreateDefault();
        using var language = Loc.UseForTest(otherNames ? OtherNames() : LanguageRegistry.English);
        var chords = registry.All.Where(command => command.DefaultGestures.Length > 0)
            .ToDictionary(command => command.Id, command => command.DefaultGestures.Select(KeyChord.Parse).ToArray(), StringComparer.Ordinal);
        Assert.True(chords.Count > 100, chords.Count + " commands with a shortcut.");

        // Whatever writes a chord with the text of the chord itself, or with the member made for it, writes the same names.
        string json = JsonSerializer.Serialize(chords.ToDictionary(pair => pair.Key, pair => pair.Value.Select(chord => chord.ToInvariantString())));
        Assert.Equal(json, JsonSerializer.Serialize(chords.ToDictionary(pair => pair.Key, pair => pair.Value.Select(chord => chord.ToString()))));

        string folder = Directory.CreateTempSubdirectory("filecat-key-file-").FullName;
        try
        {
            string path = Path.Join(folder, TerminalKeyOverrides.FileName);
            File.WriteAllText(path, json);
            var overrides = TerminalKeyOverrides.Load(path, registry, out LocalizedText? problem);
            Assert.Null(problem);
            Assert.NotNull(overrides);
            Assert.Equal(chords.Keys.Order(StringComparer.Ordinal), overrides.Keys.Order(StringComparer.Ordinal));
            Assert.All(overrides, pair => Assert.Equal(chords[pair.Key], pair.Value.Select(KeyChord.Parse)));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void Display_uses_the_terminal_key_names()
    {
        // The terminal's short name for the key that the desktop calls Backspace.
        Assert.Equal("Bksp", TerminalMoves.Describe(new KeyChord("Back", KeyMods.None)));
        Assert.Equal("Backspace", KeyNames.Display(new KeyChord("Back", KeyMods.None), KeyNameUse.Display));
        Assert.Equal("Ctrl+PgDn", TerminalMoves.Describe(new KeyChord("PageDown", KeyMods.Ctrl)));

        using (Loc.UseForTest(OtherNames()))
        {
            Assert.Equal("Strg+BildAb", TerminalMoves.Describe(new KeyChord("PageDown", KeyMods.Ctrl)));
            Assert.Equal("Strg+Bild ab", KeyNames.Display(new KeyChord("PageDown", KeyMods.Ctrl), KeyNameUse.Display));
            // A key without a name for the terminal keeps the English one there.
            Assert.Equal(("Del", "Entf"), (TerminalMoves.Describe(new KeyChord("Delete", KeyMods.None)),
                KeyNames.Display(new KeyChord("Delete", KeyMods.None), KeyNameUse.Display)));
            // Letters keep the form in which they are typed, and two chords in turn stand as before.
            Assert.Equal("G", TerminalMoves.Describe(new KeyChord("G", KeyMods.Shift)));
            Assert.Equal("gg", TerminalMoves.Describe(new KeyChord("G", KeyMods.None), new KeyChord("G", KeyMods.None)));
            Assert.Equal("Strg+BildAb x", TerminalMoves.Describe(new KeyChord("PageDown", KeyMods.Ctrl), new KeyChord("X", KeyMods.None)));
        }
    }

    [Fact]
    public void Key_capture_lists_what_arrived_by_the_terminals_names()
    {
        using var session = new TerminalScenarioSession(9_200_000);
        using (Loc.UseForTest(OtherNames()))
        {
            session.Run(new TerminalScenario("keys", "KeyCapture", Keys: "F1 K Ctrl+PgDn"));
            Assert.Contains(session.Capture(100, 24).Rows, row => row.TrimStart().StartsWith("Strg+BildAb ", StringComparison.Ordinal));
        }
    }

    /// <summary>A text that names a command's key asks the session, which has read the key file.</summary>
    [Fact]
    public void Texts_name_the_keys_of_the_key_file()
    {
        using var session = new TerminalScenarioSession(9_200_001, $$"""{ "{{CommandIds.Copy}}": ["Ctrl+Shift+Y"] }""");
        Assert.Equal(new KeyChord("Y", KeyMods.Ctrl | KeyMods.Shift), session.CommandKeys.FirstChord(CommandIds.Copy));
        Assert.Equal(new KeyChord("F6", KeyMods.None), session.CommandKeys.FirstChord(CommandIds.Move));
        Assert.Null(session.CommandKeys.FirstChord("no.such.command"));
        Assert.Equal(CommandRegistry.CreateDefault().Get(CommandIds.Copy)!.Title, session.CommandKeys.Title(CommandIds.Copy));
    }

    /// <summary>English with German names for three keys, two of them with a name for the terminal.</summary>
    private static UiLanguage OtherNames()
    {
        using var stream = typeof(Loc).Assembly.GetManifestResourceStream(RegistryFormat.ResourceName)!;
        byte[] registry = new byte[stream.Length];
        stream.ReadExactly(registry);
        var english = RegistryFormat.Read(registry, out _)!.Single(entry => entry.Id == LanguageRegistry.English.Id);
        return new UiLanguage(english with
        {
            KeyNames =
            [
                new KeyNameEntry("Ctrl", "Strg") { Terminal = "Strg" }, new KeyNameEntry("PageDown", "Bild ab") { Terminal = "BildAb" },
                new KeyNameEntry("Delete", "Entf"),
            ],
        });
    }
}
