using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>Terminal key overrides and the key-capture diagnostic.</summary>
public sealed class TerminalKeyTests
{
    [Fact]
    public void Overrides_replace_a_commands_chords_and_bad_files_fall_back_to_defaults()
    {
        var registry = CommandRegistry.CreateDefault();
        string root = Directory.CreateTempSubdirectory("filecat-terminal-keys-").FullName;
        try
        {
            string path = Path.Join(root, TerminalKeyOverrides.FileName);
            Assert.Null(TerminalKeyOverrides.Load(path, registry, out var missing));
            Assert.Null(missing);

            File.WriteAllText(path, "{ // copy on Alt+C as well\n \"file.copy\": [\"F5\", \"Alt+C\"], }");
            var overrides = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string[]>>(TerminalKeyOverrides.Load(path, registry, out var none));
            Assert.Null(none);
            var keymap = new Keymap(registry, overrides);
            Assert.Equal(CommandIds.Copy, keymap.Resolve(new KeyChord("C", KeyMods.Alt), CommandContext.Panel));
            Assert.Equal(CommandIds.Copy, keymap.Resolve(new KeyChord("F5", KeyMods.None), CommandContext.Panel));

            File.WriteAllText(path, "{ \"file.nonexistent\": [\"F5\"] }");
            Assert.Null(TerminalKeyOverrides.Load(path, registry, out var unknown));
            Assert.Contains("unknown command", unknown);
            File.WriteAllText(path, "{ \"file.copy\": [\"Hyper+Nope\"] }");
            Assert.Null(TerminalKeyOverrides.Load(path, registry, out var invalid));
            Assert.Contains("is not a key chord", invalid);
            File.WriteAllText(path, "[\"F5\"]");
            Assert.Null(TerminalKeyOverrides.Load(path, registry, out var array));
            Assert.Contains("JSON object", array);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Key_capture_shows_resolutions_runs_nothing_and_needs_two_escapes_to_leave()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("keys");
        File.WriteAllText(Path.Join(fixture.Source, "a.bin"), "a");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)));
        fixture.Key("F1");
        fixture.Key("K");
        Assert.True(fixture.WaitFor(frame => frame.Contains("KEY CAPTURE", StringComparison.Ordinal)));
        fixture.Key("F5");
        fixture.Key("F10");
        fixture.Key("End");
        fixture.Key("F8");
        fixture.Session!.OnPaste("pasted text");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F5", StringComparison.Ordinal) &&
            frame.Contains("panel: file.copy", StringComparison.Ordinal) &&
            frame.Contains("panel: file.delete", StringComparison.Ordinal) &&
            frame.Contains("paste 11 characters", StringComparison.Ordinal)), fixture.Frame());
        Assert.True(File.Exists(Path.Join(fixture.Source, "a.bin")));
        Assert.Empty(fixture.Journals());
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("KEY CAPTURE", StringComparison.Ordinal)));
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("KEY ATLAS", StringComparison.Ordinal)));
    }
}
