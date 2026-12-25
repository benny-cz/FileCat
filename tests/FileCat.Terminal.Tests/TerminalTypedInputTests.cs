using System.Reflection;
using FileCat.Core.Commands;
using FileCat.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Typed text whatever the layout and key encoding (H-06, H-14, H-15): capitals arrive with Shift, AltGr characters as
/// Ctrl+Alt or, where the console sends an ESC prefix, as Alt; Backspace arrives as "Back", and as Ctrl+Back where a
/// terminal without the kitty protocol sends ^H. Every password prompt uses one secret field.
/// </summary>
public sealed class TerminalTypedInputTests
{
    private static KeyChord Chord(string key, KeyMods mods = KeyMods.None) => new(key, mods);

    /// <summary>Whether the one key the host delivers for <paramref name="bytes"/> types its text.</summary>
    private static bool Typed(string bytes, bool windows)
    {
        var (chord, text) = Assert.Single(HostKeys.Decode(bytes));
        return TerminalInput.IsTypedText(chord, text, windows);
    }

    [Fact]
    public void Text_arrives_unmodified_with_shift_and_with_altgr_where_the_terminal_reports_its_text()
    {
        char escape = (char)0x1B;
        foreach (bool windows in new[] { false, true })
        {
            // Legacy input: a letter, a capital (Shift), an AltGr character sent as itself (a Czech "@", "\", "[", a
            // Polish "ą"), and a German "=" with Shift through the kitty protocol: all type.
            foreach (string typed in new[] { "a", "A", "@", @"\", "[", ((char)0x0105).ToString(), escape + "[48;2;61u" })
                Assert.True(Typed(typed, windows), typed);
            // Alt and Ctrl chords, as an Esc prefix or a control byte sends them, carry no text: Alt+W, Alt+1, Ctrl+A,
            // Enter, and kitty's Alt+. (I-07's hidden-files toggle) stay keys.
            foreach (string chord in new[] { escape + "w", escape + "1", ((char)0x01).ToString(), "\r", escape + "[46;3u" })
                Assert.False(Typed(chord, windows), chord);
        }
        // The kitty protocol reports AltGr's text with the modifiers it took: a Czech AltGr+V as Ctrl+Alt or as Alt with
        // "@". On Windows that is typed text, as the desktop takes Ctrl+Alt; elsewhere AltGr never arrives as Ctrl or Alt.
        foreach (string altGr in new[] { escape + "[118;7;64u", escape + "[118;3;64u" })
        {
            Assert.True(Typed(altGr, windows: true), altGr);
            Assert.False(Typed(altGr, windows: false), altGr);
        }
        // An AltGr character a console sends with an Esc prefix never reaches FileCat: the toolkit swallows ESC and
        // punctuation (only ESC . is rescued, as Alt+.). H-15's Esc-prefix case stays open.
        foreach (string prefixed in new[] { escape + "@", escape + @"\", escape + ((char)0x0105).ToString() })
            Assert.Empty(HostKeys.Decode(prefixed));
        Assert.Equal(new[] { (new KeyChord(".", KeyMods.Alt), (string?)null) }, HostKeys.Decode(escape + "."));
        // Ctrl+Space, which counts folder sizes, is the byte 0 without the kitty protocol: a key, not a modifier alone.
        foreach (string space in new[] { ((char)0).ToString(), escape + "[32;5u" })
            Assert.Equal(Chord("Space", KeyMods.Ctrl), Assert.Single(HostKeys.Decode(space)).Chord);
    }

    [Fact]
    public void The_secret_field_takes_capitals_altgr_and_backspace_and_zeroes_what_it_clears()
    {
        var field = new TerminalSecretField();
        foreach (char c in "Secret1x")
        {
            string key = char.IsAsciiLetter(c) ? char.ToUpperInvariant(c).ToString() : c.ToString();
            var outcome = field.Key(Chord(key, char.IsAsciiLetterUpper(c) ? KeyMods.Shift : KeyMods.None), c.ToString());
            Assert.Equal(TerminalSecretField.Outcome.Changed, outcome);
        }
        Assert.Equal(TerminalSecretField.Outcome.Changed, field.Key(Chord("Back"), null));
        Assert.Equal("Secret1", field.Span.ToString());
        // Ctrl+Backspace is Backspace where the kitty protocol is off (the default here).
        Assert.Equal(TerminalSecretField.Outcome.Changed, field.Key(Chord("Back", KeyMods.Ctrl), null));
        Assert.Equal("Secret", field.Span.ToString());
        // A Czech AltGr+V as the kitty protocol reports it: Ctrl+Alt with "@", typed on Windows.
        var (altGr, altGrText) = Assert.Single(HostKeys.Decode((char)0x1B + "[118;7;64u"));
        if (OperatingSystem.IsWindows())
            Assert.Equal(TerminalSecretField.Outcome.Changed, field.Key(altGr, altGrText));
        var (altW, altWText) = Assert.Single(HostKeys.Decode((char)0x1B + "w"));
        Assert.Equal(TerminalSecretField.Outcome.Unhandled, field.Key(altW, altWText));
        Assert.Equal(TerminalSecretField.Outcome.Refused, field.Key(Chord("V", KeyMods.None), new string('v', TerminalSecretField.Capacity)));
        Assert.False(field.Append("two\nlines"));
        Assert.Equal(TerminalSecretField.Outcome.Changed, field.Key(Chord("U", KeyMods.Ctrl), null));
        Assert.Equal(0, field.Length);
        var buffer = (char[])typeof(TerminalSecretField).GetField("_chars", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(field)!;
        Assert.All(buffer, c => Assert.Equal('\0', c));
    }

    [Fact]
    public void Every_password_prompt_uses_the_shared_secret_field()
    {
        var fields = typeof(LocalTerminalSession).GetFields(BindingFlags.NonPublic | BindingFlags.Instance);
        // Archive open, folder, add, delete and edit, and the server question.
        Assert.Equal(6, fields.Count(field => field.FieldType == typeof(TerminalSecretField)));
        Assert.DoesNotContain(fields, field => field.FieldType == typeof(char[]) &&
            field.Name.Contains("Secret", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_password_typed_with_shift_and_corrected_with_backspace_unlocks_the_archive()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("typed-password");
        string archive = Path.Join(fixture.Source, "protected.7z");
        ArchivePasswordReadFixture.Create(archive, rar: false, hidden: true, password: "Secret1");
        fixture.Start();
        Assert.True(fixture.WaitListed("protected.7z"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("UNLOCK ARCHIVE", StringComparison.Ordinal)), fixture.Frame());
        // The fixture types a capital with Shift, as a terminal's legacy key encoding delivers it.
        fixture.Type("Secret1x");
        fixture.Key("Back");
        Assert.DoesNotContain("Secret", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("folder/", StringComparison.Ordinal) &&
            !frame.Contains("UNLOCK ARCHIVE", StringComparison.Ordinal)), fixture.Frame());
    }

    [Fact]
    public void Panel_plain_keys_act_on_the_character_typed_with_shift_or_altgr()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("typed-plain-keys");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        // "=" is Shift+0 on a German layout, which the kitty protocol reports with Shift: it still opens the compare form.
        HostKeys.Send(session, (char)0x1B + "[48;2;61u");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COMPARE DIRECTORIES", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        // A Ctrl+Backspace (^H without the kitty protocol) in the filter prompt erases like Backspace.
        HostKeys.Send(session, "/ab");
        // ^H, as a Backspace key set to send it does, arrives as Ctrl+Backspace.
        Assert.Equal(new KeyChord("Back", KeyMods.Ctrl), Assert.Single(HostKeys.Decode(((char)0x08).ToString())).Chord);
        HostKeys.Send(session, ((char)0x08).ToString());
        string frame = fixture.Frame();
        Assert.Contains("> a", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("> ab", frame, StringComparison.Ordinal);
        fixture.Key("Escape");
    }
}
