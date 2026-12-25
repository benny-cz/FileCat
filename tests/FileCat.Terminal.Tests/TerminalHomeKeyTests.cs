using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// ~ goes to the home folder, as the desktop's Go to home folder does (the shared command's key): typed as a terminal
/// sends it, from the Actions menu, and through a remapped key; the location prompt's typed ~ still names the same folder.
/// </summary>
[Collection(PrivateHostPty.Collection)]
public sealed class TerminalHomeKeyTests
{
    [Fact]
    public void Tilde_goes_to_the_home_folder_as_the_desktop_does()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("home-key");
        string home = Path.Join(fixture.Destination, "home");
        Directory.CreateDirectory(home);
        File.WriteAllText(Path.Join(home, "in-home.txt"), "x");
        File.WriteAllText(Path.Join(fixture.Source, "top.txt"), "x");
        var session = fixture.Start();
        session.HomeForTests = home;
        Assert.True(fixture.WaitFor(frame => frame.Contains("top.txt", StringComparison.Ordinal)), fixture.Frame());

        // ~ as a terminal sends it: through the toolkit's own input processor and the host's key translation.
        HostKeys.Send(session, "~");
        Assert.True(fixture.WaitFor(frame => frame.Contains("in-home.txt", StringComparison.Ordinal)), fixture.Frame());
        Assert.StartsWith("Opened ", session.StatusForTests, StringComparison.Ordinal);
        // The panel's history keeps where it was: [ goes back.
        HostKeys.Send(session, "[");
        Assert.True(fixture.WaitFor(frame => frame.Contains("top.txt", StringComparison.Ordinal)), fixture.Frame());

        // The Actions menu offers it with its key, and runs it.
        fixture.Key("C");
        Assert.Contains("Go to the home folder", fixture.Frame(100, 60), StringComparison.Ordinal);
        for (int i = 0; i < 80 && !fixture.Frame(100, 60).Contains("> ~", StringComparison.Ordinal); i++) fixture.Key("Down");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("in-home.txt", StringComparison.Ordinal)), fixture.Frame());
        HostKeys.Send(session, "[");
        Assert.True(fixture.WaitFor(frame => frame.Contains("top.txt", StringComparison.Ordinal)), fixture.Frame());

        // A typed ~ in the location prompt names the same home folder.
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("~");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("in-home.txt", StringComparison.Ordinal)), fixture.Frame());
    }

    [Fact]
    public void A_home_folder_that_is_not_an_ordinary_folder_leaves_the_panel_where_it_was()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("home-key-missing");
        File.WriteAllText(Path.Join(fixture.Source, "top.txt"), "x");
        var session = fixture.Start();
        session.HomeForTests = Path.Join(fixture.Destination, "no-such-home");
        Assert.True(fixture.WaitFor(frame => frame.Contains("top.txt", StringComparison.Ordinal)), fixture.Frame());
        HostKeys.Send(session, "~");
        Assert.True(fixture.WaitFor(_ => session.StatusForTests.StartsWith("Location unchanged", StringComparison.Ordinal)),
            session.StatusForTests);
        Assert.Contains("top.txt", fixture.Frame(), StringComparison.Ordinal);
    }
}
