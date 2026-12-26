using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.Terminal.Tests;

public sealed class ElevatedReadOnlySessionTests
{
    [Fact]
    public void Ordinary_user_cannot_opt_in_to_elevated_inspection()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot)
        { Assert.Skip("The authority refusal needs an ordinary Linux account."); return; }
        bool entered = false;
        int code = InstalledTerminalEntry.Run(["--elevated"], _ => entered = true);
        Assert.Equal(65, code);
        Assert.False(entered);
        Assert.True(InstalledTerminalEntry.TryParse(["--left", "/tmp", "--elevated"], out var options));
        Assert.True(options.Elevated);
        Assert.False(InstalledTerminalEntry.TryParse(["--elevated", "--elevated"], out _));
    }

    [Fact]
    public void A_refused_start_says_what_holds_the_guard_and_what_to_close()
    {
        // RC test, 18 December 2026: sudo filecat-tui-admin beside an open FileCat printed the guard's own words.
        string line = InstalledTerminalEntry.RefusalText(LaunchRefusal.Error(LaunchRefusalCause.OtherSessionsRunning,
            LocalizedText.Rendered("Other FileCat sessions hold the machine guard, which this session must hold alone; startup was refused.")));
        Assert.StartsWith("This session runs alone on this computer", line, StringComparison.Ordinal);
        Assert.Contains("Close them in every account", line, StringComparison.Ordinal);
        Assert.Contains("filecat-tui-admin", InstalledTerminalEntry.RefusalText(
            LaunchRefusal.Error(LaunchRefusalCause.SoleSessionRunning, LocalizedText.Rendered("raw"))), StringComparison.Ordinal);
        Assert.Equal("The operation failed. System message: “plain failure” (IOException).", InstalledTerminalEntry.RefusalText(new IOException("plain failure")));
    }

    [Fact]
    public void Closed_input_set_keeps_inspection_and_blocks_mutation_and_program_routes()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture needs Linux."); return; }
        using var fixture = new TerminalSessionFixture("elevated-read-only");
        string file = Path.Join(fixture.Source, "sample.txt");
        File.WriteAllText(file, "protected inspection fixture\n");
        // This session runs no commands, so it has no command line to keep open.
        File.WriteAllText(Path.Join(fixture.Root, TerminalCommandSettings.FileName), "{ \"commandLineAlwaysOpen\": true }");
        fixture.Start(workingSets: false, elevatedReadOnly: true);
        Assert.True(fixture.WaitFor(frame => frame.Contains("sample.txt", StringComparison.Ordinal)), fixture.Frame());
        string[] blockedKeys = ["F5", "F6", "F7", "F8", "F12", "X", "Y", "R", "C"];
        foreach (string key in blockedKeys)
        {
            fixture.Key(key);
            Assert.Equal("Panels", fixture.Stack);
        }
        fixture.Key("O", KeyMods.Ctrl);
        fixture.Type("!");
        fixture.Type("dir");
        Assert.Null(fixture.Session!.CommandLineForTests);
        fixture.Session.OnPaste("F5");
        Assert.False(fixture.Session.OnMouse(2, 4, TerminalMouseAction.Open));
        Assert.Equal("Panels", fixture.Stack);
        Assert.Empty(fixture.Journals());
        Assert.Equal("protected inspection fixture\n", File.ReadAllText(file));

        fixture.Key("Home");
        for (int i = 0; i < 4 && !fixture.Frame().Split('\n').Any(row =>
            row.StartsWith('>') && row.Contains("sample.txt", StringComparison.Ordinal)); i++) fixture.Key("Down");
        fixture.Key("Enter"); // A file cannot launch an opener in this mode.
        Assert.Equal("Panels", fixture.Stack);
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("protected inspection fixture", StringComparison.Ordinal)), fixture.Frame());
        string title = fixture.Frame().Split('\n')[0];
        Assert.True(title.Contains("ROOT / READ ONLY", StringComparison.Ordinal), title);
        Assert.Contains("ROOT / READ ONLY", fixture.Frame(40, 12), StringComparison.Ordinal);
        fixture.Key("F1");
        Assert.Contains("ROOT / READ ONLY", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("protected inspection fixture", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Equal("Panels", fixture.Stack);
        Assert.Empty(fixture.Journals());
    }
}
