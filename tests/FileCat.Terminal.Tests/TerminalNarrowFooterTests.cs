namespace FileCat.Terminal.Tests;

public sealed class TerminalNarrowFooterTests
{
    /// <summary>
    /// Keys are named, never drawn as arrow glyphs: in LANG=C "↑↓" falls back to "^v", which reads as Ctrl+V, and "←→"
    /// to "<>". A single arrow in text (a sort order "name↑", "before → after") is not a key hint and stays.
    /// </summary>
    [Fact]
    public void No_key_hint_draws_the_arrow_keys_as_glyphs()
    {
        string? source = null;
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null && source is null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "src", "FileCat.Terminal", "FileCat.Terminal.csproj")))
                source = Path.Combine(directory.FullName, "src", "FileCat.Terminal");
        if (source is null)
        {
            Assert.Skip("The FileCat sources are not beside this test build.");
            return;
        }
        string[] glyphs = ["↑↓", "←→", "↑/↓", "←/→"];
        var found = new List<string>();
        foreach (string file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "bin" or "obj")) continue;
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
                if (!lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal) &&
                    glyphs.FirstOrDefault(glyph => lines[i].Contains(glyph, StringComparison.Ordinal)) is { } glyph)
                    found.Add($"{relative}:{i + 1}: {glyph}");
        }
        Assert.Empty(found);
    }

    /// <summary>
    /// Every symbol FileCat itself draws has an ASCII form for LANG=C: "•" became "?" in the Actions page's separators
    /// and in password masks. The static-facts view translates its inspector's own tokens (⚠ µ °) before drawing, and
    /// the private prototype fixture's Greek names are file names, escaped as evidence.
    /// </summary>
    [Fact]
    public void Every_symbol_FileCat_draws_has_an_ASCII_form()
    {
        string? source = null;
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null && source is null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "src", "FileCat.Terminal", "FileCat.Terminal.csproj")))
                source = Path.Combine(directory.FullName, "src", "FileCat.Terminal");
        if (source is null)
        {
            Assert.Skip("The FileCat sources are not beside this test build.");
            return;
        }
        var translated = new HashSet<char> { '⚠', 'µ', '°', 'α', 'β', 'γ' };
        var found = new List<string>();
        foreach (string file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "bin" or "obj")) continue;
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string code = lines[i].TrimStart();
                // Whole code lines, so a glyph in a string nested inside an interpolation counts too.
                if (code.StartsWith("//", StringComparison.Ordinal) || code.StartsWith("*", StringComparison.Ordinal) ||
                    code.StartsWith("/*", StringComparison.Ordinal)) continue;
                foreach (char glyph in code.Where(c => c > '~' && !translated.Contains(c)).Distinct())
                    if (TerminalText.AsciiSymbols(glyph.ToString()) == "?")
                        found.Add($"{relative}:{i + 1}: U+{(int)glyph:X4}");
            }
        }
        Assert.Empty(found);
    }

    [Fact]
    public void Sixty_column_pages_keep_the_exit_key_visible()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("narrow-footers");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "cat");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)));
        fixture.Key("End");

        fixture.Key("F1");
        AssertFooter(fixture, "Esc Back", "K Keys");
        fixture.Key("Escape");

        fixture.Key("C");
        AssertFooter(fixture, "Esc Panels", "Enter Run", "Up/Down Choose", "PgUp/PgDn Scroll");
        // The reminder under the focus is whole at 60 columns, never cut mid-sentence.
        Assert.Contains("On  \"a.txt\" · Each action keeps its usual review.", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("Escape");

        fixture.Key("M");
        // The preview is computed off the owner loop: its range shows once it is ready.
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(60, 18).Contains("These rules change no name.", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), fixture.Frame(60, 18));
        AssertFooter(fixture, "Esc Cancel", "Enter Rename", "Space Toggle");
        // Below 80 columns the preview's keys have their own row: a bare "Up/Down" read as moving between fields.
        Assert.StartsWith("PgUp/PgDn Preview 1-1/1  Ctrl+U Clear", fixture.Frame(60, 18).Split('\n')[^2], StringComparison.Ordinal);
        // The token legend is whole on two rows at 60 columns; it was cut at "[YMD] date...".
        string rename = fixture.Frame(60, 18);
        Assert.Contains("Tokens [N] name [E] ext [C] counter [P] parent", rename, StringComparison.Ordinal);
        Assert.Contains("[YMD] date [hms] time [N2-5] part", rename, StringComparison.Ordinal);
        fixture.Key("Escape");

        fixture.Key("H");
        // Once a hash is shown, Up/Down pick it and F5 copies it (M-50).
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal)), fixture.Frame());
        AssertFooter(fixture, "Esc Back", "Tab/Alt+A Hashes", "Up/Down Pick", "F5 Copy");
        fixture.Key("Escape");

        fixture.Key("F");
        AssertFooter(fixture, "Esc Back", "Enter Find");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal) &&
            frame.Contains("Done", StringComparison.Ordinal)), fixture.Frame());
        // The results' keys take two rows below 87 columns (L-40): F5 is on the upper one.
        AssertFooter(fixture, "Esc Back", "P Panel", "L Gaps");
        Assert.Contains("F5 Copy", fixture.Frame(60, 18).Split('\n')[^2], StringComparison.Ordinal);
        fixture.Key("Escape");

        Assert.Equal("cat", File.ReadAllText(Path.Join(fixture.Source, "a.txt")));
        Assert.Empty(fixture.Journals());
    }

    private static void AssertFooter(TerminalSessionFixture fixture, string exit, params string[] actions)
    {
        string[] rows = fixture.Frame(60, 18).Split('\n');
        Assert.Equal(18, rows.Length);
        string footer = rows[^1].TrimEnd('\r', ' ');
        Assert.EndsWith(exit, footer, StringComparison.Ordinal);
        foreach (string action in actions) Assert.Contains(action, footer, StringComparison.Ordinal);
    }
}
