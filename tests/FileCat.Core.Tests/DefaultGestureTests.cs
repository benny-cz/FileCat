using FileCat.Core.Commands;

namespace FileCat.Core.Tests;

/// <summary>The default shortcuts and the characters of other keyboard layouts (decision D-L57 of the localization plan).</summary>
public sealed class DefaultGestureTests
{
    private static readonly string[] Punctuation = ["Space", "Comma", "OemPeriod", "Backslash", "Backtick", "Tilde"];

    /// <summary>AltGr with such a key types a character on many layouts, and Windows reports AltGr as Ctrl+Alt.</summary>
    [Fact]
    public void No_default_gesture_is_Ctrl_Alt_with_a_printable_key()
    {
        var chords = CommandRegistry.CreateDefault().All.SelectMany(c => c.DefaultGestures.Select(g => (c.Id, Chord: KeyChord.Parse(g)))).ToList();
        Assert.True(chords.Count > 100, $"The default key map has {chords.Count} chords.");
        Assert.DoesNotContain(chords, c => c.Chord.Mods.HasFlag(KeyMods.Ctrl | KeyMods.Alt) && IsPrintable(c.Chord.Key));

        static bool IsPrintable(string key) =>
            key.Length == 1 || key is ['D', >= '0' and <= '9'] || key.StartsWith("Oem", StringComparison.Ordinal) || Punctuation.Contains(key);
    }

    [Fact]
    public void Ctrl_Shift_M_is_bound_once()
    {
        var chord = new KeyChord("M", KeyMods.Ctrl | KeyMods.Shift);
        Assert.Equal([CommandIds.ReviewMarks],
            CommandRegistry.CreateDefault().All.Where(c => c.DefaultGestures.Select(KeyChord.Parse).Contains(chord)).Select(c => c.Id));
    }

    /// <summary>A person who has bound the command keeps that shortcut; one that is not saved follows the default.</summary>
    [Fact]
    public void Saved_binding_of_ReviewMarks_wins_over_the_new_default()
    {
        KeyChord before = new("M", KeyMods.Ctrl | KeyMods.Alt), now = new("M", KeyMods.Ctrl | KeyMods.Shift);
        var registry = CommandRegistry.CreateDefault();

        var saved = new Keymap(registry, new Dictionary<string, string[]> { [CommandIds.ReviewMarks] = ["Ctrl+Alt+M"] });
        Assert.Equal(CommandIds.ReviewMarks, saved.Resolve(before, CommandContext.Panel));
        Assert.Null(saved.Resolve(now, CommandContext.Panel));

        var fresh = new Keymap(registry, new Dictionary<string, string[]>());
        Assert.Null(fresh.Resolve(before, CommandContext.Panel));
        Assert.Equal(CommandIds.ReviewMarks, fresh.Resolve(now, CommandContext.Panel));
    }
}
