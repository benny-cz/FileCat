using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The mouse's Back and Forward buttons (SGR buttons 8 and 9) move through the panel's history as Alt+Left and
/// Alt+Right do. Terminal.Gui 2.6.0 alone read Back as a left press and Forward as a middle one.
/// </summary>
[Collection(PrivateHostPty.Collection)]
public sealed class TerminalMouseButtonsTests
{
    private static readonly string Esc = ((char)0x1B).ToString();

    [Fact]
    public void Back_and_forward_buttons_move_through_the_panels_history_as_alt_arrows_do()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("mouse-back-forward");
        Directory.CreateDirectory(Path.Join(fixture.Source, "deep"));
        File.WriteAllText(Path.Join(fixture.Source, "deep", "inside.txt"), "x");
        File.WriteAllText(Path.Join(fixture.Source, "top.txt"), "x");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("top.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Down");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("inside.txt", StringComparison.Ordinal)), fixture.Frame());

        // Back, pressed and released over a row of the listing, as a terminal reports it: the panel goes back.
        HostKeys.Send(session, Esc + "[<128;12;5M" + Esc + "[<128;12;5m");
        Assert.True(fixture.WaitFor(frame => frame.Contains("top.txt", StringComparison.Ordinal) &&
            !frame.Contains("inside.txt", StringComparison.Ordinal)), fixture.Frame());
        // Forward goes there again.
        HostKeys.Send(session, Esc + "[<129;12;5M" + Esc + "[<129;12;5m");
        Assert.True(fixture.WaitFor(frame => frame.Contains("inside.txt", StringComparison.Ordinal)), fixture.Frame());
        // The same as the keys themselves.
        fixture.Key("Left", KeyMods.Alt);
        Assert.True(fixture.WaitFor(frame => frame.Contains("top.txt", StringComparison.Ordinal)), fixture.Frame());
    }
}
