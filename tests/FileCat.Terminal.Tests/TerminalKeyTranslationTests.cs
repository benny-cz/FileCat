using FileCat.Core.Commands;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;

namespace FileCat.Terminal.Tests;

/// <summary>Keys as the host hands them to the session, and the legacy CSI keys the pinned toolkit cannot decode.</summary>
public sealed class TerminalKeyTranslationTests
{
    private static readonly HashSet<string> SpecialNames = ["Enter", "Escape", "Back", "Tab", "Clear", "Space", "None", "Delete", "Insert"];

    [Fact]
    public void Every_printable_ASCII_character_types_itself_and_never_reads_as_a_command_key()
    {
        for (char c = '!'; c <= '~'; c++)
        {
            var (chord, text) = TerminalKeyTranslation.Translate(new Key(c));
            Assert.Equal(c.ToString(), text);
            Assert.DoesNotContain(chord.Key, SpecialNames);
            if (char.IsAsciiLetter(c)) Assert.Equal(char.ToUpperInvariant(c).ToString(), chord.Key);
            else if (char.IsAsciiDigit(c)) Assert.Equal("D" + c, chord.Key);
            else Assert.Equal(c.ToString(), chord.Key);
        }
        // The characters whose codes are also flag combinations of named keys (the C1 review finding).
        Assert.Equal(new KeyChord("-", KeyMods.None), TerminalKeyTranslation.Translate(new Key('-')).Chord);
        Assert.Equal(new KeyChord(";", KeyMods.None), TerminalKeyTranslation.Translate(new Key(';')).Chord);
        Assert.Equal(new KeyChord("(", KeyMods.None), TerminalKeyTranslation.Translate(new Key('(')).Chord);
        Assert.Equal(new KeyChord(")", KeyMods.None), TerminalKeyTranslation.Translate(new Key(')')).Chord);
        Assert.Equal(new KeyChord(",", KeyMods.None), TerminalKeyTranslation.Translate(new Key(',')).Chord);
        Assert.Equal((new KeyChord("Space", KeyMods.None), " "), TerminalKeyTranslation.Translate(new Key(' ')));
        Assert.Equal("é", TerminalKeyTranslation.Translate(new Key('é')).Text);
    }

    [Fact]
    public void Named_keys_and_modifiers_keep_their_command_names()
    {
        Assert.Equal(new KeyChord("Enter", KeyMods.None), TerminalKeyTranslation.Translate(Key.Enter).Chord);
        Assert.Equal(new KeyChord("Escape", KeyMods.None), TerminalKeyTranslation.Translate(Key.Esc).Chord);
        Assert.Equal(new KeyChord("Back", KeyMods.None), TerminalKeyTranslation.Translate(Key.Backspace).Chord);
        Assert.Equal(new KeyChord("Tab", KeyMods.Shift), TerminalKeyTranslation.Translate(Key.Tab.WithShift).Chord);
        Assert.Equal(new KeyChord("Up", KeyMods.None), TerminalKeyTranslation.Translate(Key.CursorUp).Chord);
        Assert.Equal(new KeyChord("PageDown", KeyMods.Ctrl), TerminalKeyTranslation.Translate(Key.PageDown.WithCtrl).Chord);
        Assert.Equal(new KeyChord("F5", KeyMods.Shift), TerminalKeyTranslation.Translate(Key.F5.WithShift).Chord);
        Assert.Equal(new KeyChord("F7", KeyMods.Alt), TerminalKeyTranslation.Translate(Key.F7.WithAlt).Chord);
        Assert.Equal(new KeyChord("F24", KeyMods.None), TerminalKeyTranslation.Translate(Key.F24).Chord);
        Assert.Equal(new KeyChord("Delete", KeyMods.Shift), TerminalKeyTranslation.Translate(Key.Delete.WithShift).Chord);
        Assert.Equal(new KeyChord("L", KeyMods.Ctrl), TerminalKeyTranslation.Translate(Key.L.WithCtrl).Chord);
        Assert.Equal(new KeyChord("M", KeyMods.Alt), TerminalKeyTranslation.Translate(Key.M.WithAlt).Chord);
        Assert.Equal(new KeyChord("None", KeyMods.None), TerminalKeyTranslation.Translate(Key.Empty).Chord);
    }

    [Theory]
    [InlineData("25~", KeyCode.F3 | KeyCode.ShiftMask)]
    [InlineData("26~", KeyCode.F4 | KeyCode.ShiftMask)]
    [InlineData("28~", KeyCode.F5 | KeyCode.ShiftMask)]
    [InlineData("29~", KeyCode.F6 | KeyCode.ShiftMask)]
    [InlineData("31~", KeyCode.F7 | KeyCode.ShiftMask)]
    [InlineData("32~", KeyCode.F8 | KeyCode.ShiftMask)]
    [InlineData("33~", KeyCode.F9 | KeyCode.ShiftMask)]
    [InlineData("34~", KeyCode.F10 | KeyCode.ShiftMask)]
    [InlineData("7~", KeyCode.Home)]
    [InlineData("8~", KeyCode.End)]
    [InlineData("32^", KeyCode.F8 | KeyCode.ShiftMask | KeyCode.CtrlMask)]
    [InlineData("3$", KeyCode.Delete | KeyCode.ShiftMask)]
    [InlineData("23$", KeyCode.F11 | KeyCode.ShiftMask)]
    [InlineData("2^", KeyCode.Insert | KeyCode.CtrlMask)]
    [InlineData("7@", KeyCode.Home | KeyCode.ShiftMask | KeyCode.CtrlMask)]
    [InlineData("28;5~", KeyCode.F5 | KeyCode.ShiftMask | KeyCode.CtrlMask)]
    [InlineData("42~", KeyCode.Null)]
    [InlineData("99~", KeyCode.Null)]
    [InlineData("15;2~", KeyCode.F5 | KeyCode.ShiftMask)]
    [InlineData("3~", KeyCode.Delete)]
    public void Legacy_CSI_keys_decode_instead_of_failing_in_the_toolkit(string tail, KeyCode expected)
    {
        string sequence = "\u001b[" + tail;
        var parser = new AnsiKeyboardParser();
        Assert.True(LegacyKeyPattern.Install(parser));
        var pattern = parser.IsKeyboard(sequence, false);
        Assert.NotNull(pattern);
        var key = pattern.GetKey(sequence);
        Assert.NotNull(key);
        Assert.Equal(expected, key.KeyCode);
    }

    [Fact]
    public void The_pattern_installs_into_the_pinned_toolkits_response_parser()
    {
        // The driver's own parser type is internal: build one as the driver does. Starting a real driver here would wait
        // for a terminal that a test run does not have.
        var parserType = typeof(AnsiKeyboardParser).Assembly.GetType("Terminal.Gui.Drivers.AnsiResponseParser", throwOnError: true)!;
        var parser = Assert.IsAssignableFrom<IAnsiResponseParser>(
            Activator.CreateInstance(parserType, new global::Terminal.Gui.Time.SystemTimeProvider()));
        Assert.True(LegacyKeyPattern.Install(parser));
        Assert.True(LegacyKeyPattern.Install(parser)); // idempotent
        var keyboards = LegacyKeyPattern.KeyboardParsers(parser).ToList();
        Assert.NotEmpty(keyboards);
        Assert.All(keyboards, keyboard => Assert.IsType<LegacyKeyPattern>(keyboard.IsKeyboard("\u001b[25~", false)));
        // Without the pattern the pinned toolkit fails on the same input (the C2 review finding).
        var bare = new AnsiKeyboardParser();
        var bareKey = bare.IsKeyboard("\u001b[25~", false);
        Assert.NotNull(bareKey);
        Assert.Throws<NullReferenceException>(() => bareKey.GetKey("\u001b[25~"));
    }
}
