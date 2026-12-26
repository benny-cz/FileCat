using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The key file's navigation entry and movement ids (M-47): "navigation": "vi" turns vi's keys on, the move.* ids remap the
/// movements without the shared registry, and an unknown value is reported like any other key-file problem.
/// </summary>
public sealed class TerminalViKeyFileTests
{
    [Fact]
    public void The_key_file_turns_vi_keys_on_takes_movement_ids_and_reports_an_unknown_navigation()
    {
        var registry = CommandRegistry.CreateDefault();
        string root = Directory.CreateTempSubdirectory("filecat-vi-keys-").FullName;
        try
        {
            string path = Path.Join(root, TerminalKeyOverrides.FileName);
            File.WriteAllText(path, "{ \"navigation\": \"vi\", \"file.copy\": [\"F5\"], \"move.down\": [\"J\", \"Ctrl+N\"], " +
                "\"move.top\": [\"g g\", \"Home\"] }");
            var overrides = TerminalKeyOverrides.Load(path, registry, out var problem, out var navigation);
            Assert.Null(problem);
            Assert.NotNull(overrides);
            Assert.True(navigation.Vi);
            Assert.Equal(["J", "Ctrl+N"], navigation.Moves["move.down"]);
            Assert.Equal(["g g", "Home"], navigation.Moves["move.top"]);
            // The reserved entry and the movements are not shared commands: the keymap never sees them.
            Assert.Equal(["file.copy"], overrides!.Keys);
            File.WriteAllText(path, "{ \"navigation\": \"default\" }");
            Assert.NotNull(TerminalKeyOverrides.Load(path, registry, out var none, out var plain));
            Assert.Null(none);
            Assert.False(plain.Vi);

            // An unknown value is a key-file problem, as an unknown command is: the whole file waits, with default keys.
            File.WriteAllText(path, "{ \"navigation\": \"emacs\", \"file.copy\": [\"F5\", \"Alt+C\"] }");
            Assert.Null(TerminalKeyOverrides.Load(path, registry, out var unknown, out var fallback));
            Assert.Contains("\"navigation\" is \"vi\" or \"default\", not \"emacs\"; default keys are in use.", unknown);
            Assert.False(fallback.Vi);
            File.WriteAllText(path, "{ \"navigation\": true }");
            Assert.Null(TerminalKeyOverrides.Load(path, registry, out var notText, out _));
            Assert.Contains("not true;", notText);
            File.WriteAllText(path, "{ \"move.sideways\": [\"J\"] }");
            Assert.Null(TerminalKeyOverrides.Load(path, registry, out var sideways, out _));
            Assert.Contains("unknown command “move.sideways”", sideways);
            File.WriteAllText(path, "{ \"move.down\": [\"g g g\"] }");
            Assert.Null(TerminalKeyOverrides.Load(path, registry, out var three, out _));
            Assert.Contains("is not a key chord", three);
            File.WriteAllText(path, "{ \"move.down\": \"J\" }");
            Assert.Null(TerminalKeyOverrides.Load(path, registry, out var notArray, out _));
            Assert.Contains("needs an array of chords", notArray);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Movements_take_vi_keys_by_default_entries_replace_them_and_clashes_are_reported()
    {
        var registry = CommandRegistry.CreateDefault();
        // The movement ids are the terminal's own: none is a command of the registry the desktop shares.
        Assert.All(TerminalMoves.Definitions, definition => Assert.Null(registry.Get(definition.Id)));
        var keymap = new Keymap(registry);
        var vi = new TerminalMoves(vi: true, overrides: null, keymap);
        Assert.Empty(vi.Conflicts);
        Assert.Equal(TerminalMove.Down, vi.Single(new KeyChord("J", KeyMods.None)));
        Assert.Equal(TerminalMove.Up, vi.Single(new KeyChord("K", KeyMods.None)));
        Assert.Equal(TerminalMove.Left, vi.Single(new KeyChord("H", KeyMods.None)));
        Assert.Equal(TerminalMove.Right, vi.Single(new KeyChord("L", KeyMods.None)));
        // Letters keep their case: J is not j, G is the end and g starts gg.
        Assert.Null(vi.Single(new KeyChord("J", KeyMods.Shift)));
        Assert.Equal(TerminalMove.Bottom, vi.Single(new KeyChord("G", KeyMods.Shift)));
        Assert.Null(vi.Single(new KeyChord("G", KeyMods.None)));
        Assert.True(vi.Starts(new KeyChord("G", KeyMods.None), _ => true));
        Assert.False(vi.Starts(new KeyChord("G", KeyMods.None), move => move != TerminalMove.Top));
        Assert.Equal(TerminalMove.Top, vi.Pair(new KeyChord("G", KeyMods.None), new KeyChord("G", KeyMods.None)));
        Assert.Equal(TerminalMove.HalfPageDown, vi.Single(new KeyChord("D", KeyMods.Ctrl)));
        Assert.Equal(TerminalMove.HalfPageUp, vi.Single(new KeyChord("U", KeyMods.Ctrl)));
        Assert.Equal("j", vi.Keys(TerminalMove.Down));
        Assert.Equal("gg", vi.Keys(TerminalMove.Top));
        Assert.Equal("G", vi.Keys(TerminalMove.Bottom));
        Assert.Equal("Ctrl+D", vi.Keys(TerminalMove.HalfPageDown));
        Assert.Null(vi.Keys(TerminalMove.PageDown));
        // A key is the character it typed: Caps Lock's J is a capital, Shift's j a small letter.
        Assert.Equal(new KeyChord("J", KeyMods.Shift), TerminalMoves.Normalize(new KeyChord("J", KeyMods.None), "J"));
        Assert.Equal(new KeyChord("J", KeyMods.None), TerminalMoves.Normalize(new KeyChord("J", KeyMods.Shift), "j"));
        Assert.Equal(new KeyChord("D", KeyMods.Ctrl), TerminalMoves.Normalize(new KeyChord("D", KeyMods.Ctrl), null));

        // An entry replaces a movement's keys, with or without vi keys; the other movements keep theirs.
        var moved = new TerminalMoves(vi: true, new Dictionary<string, string[]> { ["move.down"] = ["Ctrl+N"] }, keymap);
        Assert.Null(moved.Single(new KeyChord("J", KeyMods.None)));
        Assert.Equal(TerminalMove.Down, moved.Single(new KeyChord("N", KeyMods.Ctrl)));
        Assert.Equal(TerminalMove.Up, moved.Single(new KeyChord("K", KeyMods.None)));
        var plain = new TerminalMoves(vi: false, new Dictionary<string, string[]> { ["move.down"] = ["Ctrl+N"] }, keymap);
        Assert.Null(plain.Single(new KeyChord("K", KeyMods.None)));
        Assert.Equal(TerminalMove.Down, plain.Single(new KeyChord("N", KeyMods.Ctrl)));
        Assert.False(TerminalMoves.None.Any);

        // Two movements on one key, a key a shared command uses, and a key that also starts two keys are reported.
        var clashing = new TerminalMoves(vi: false, new Dictionary<string, string[]>
        {
            ["move.down"] = ["Ctrl+N", "F5"],
            ["move.up"] = ["Ctrl+N"],
            ["move.top"] = ["Ctrl+Y Ctrl+Y"],
            ["move.bottom"] = ["Ctrl+Y"],
        }, keymap);
        Assert.Contains(clashing.Conflicts, line => line.ToString().Contains("Ctrl+N is bound to both move.up and move.down", StringComparison.Ordinal));
        Assert.Contains(clashing.Conflicts, line => line.ToString().Contains("F5 is bound to both file.copy and move.down", StringComparison.Ordinal));
        Assert.Contains(clashing.Conflicts, line => line.ToString().Contains("Ctrl+Y is bound to move.bottom and starts two keys", StringComparison.Ordinal));
    }
}
