using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

public sealed class TerminalLocationTests
{
    [Fact]
    public void Unix_location_input_keeps_a_literal_folder_name_starting_with_mtp_colon()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("This literal Unix path check requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-literal-location");
        string folder = Path.Join(fixture.Source, "mtp:notes");
        Directory.CreateDirectory(folder);
        fixture.Start();
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste("mtp:notes");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("[1:mtp:notes]", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
    }
}
