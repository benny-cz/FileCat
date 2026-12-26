using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Where letters are commands they mean the same in either case (L-31): a capital, from Shift or Caps Lock, arrives as
/// Shift and the letter, and those pages ignored it.
/// </summary>
public sealed class TerminalLetterCaseTests
{
    [Fact]
    public void Shifted_letters_act_on_the_panels_in_Help_and_in_Operations()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("letter-case");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        // Panels: Shift+W opens the working sets, as W does.
        fixture.Key("W", KeyMods.Shift);
        Assert.Contains("WORKING SETS", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("ACTIVE", fixture.Frame(), StringComparison.Ordinal);
        // Help: Shift+K opens Key capture, as K does.
        fixture.Key("F1");
        fixture.Key("K", KeyMods.Shift);
        Assert.Contains("KEY CAPTURE", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Key("Escape");
        // Operations: Shift+I opens the interrupted jobs, as I does.
        fixture.Key("F12");
        fixture.Key("I", KeyMods.Shift);
        Assert.True(fixture.WaitFor(frame => frame.Contains("INTERRUPTED JOBS", StringComparison.Ordinal)), fixture.Frame());
    }
}
