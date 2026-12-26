using FileCat.Core.Platform;

namespace FileCat.Core.Tests;

/// <summary>
/// Which terminal "Open terminal here" starts on Linux, and with which folder option (release findings F21, F22): Ptyxis,
/// Ubuntu 26.04's x-terminal-emulator, opened in the home folder when only started in the panel's folder; Arch and NixOS
/// have GNOME Console and no x-terminal-emulator; NixOS keeps its programs in the system profile.
/// </summary>
public sealed class LinuxTerminalChoiceTests
{
    private const string Folder = "/home/user/QA/view";

    [Theory]
    [InlineData("/usr/bin/ptyxis", "ptyxis")]
    [InlineData("/usr/bin/gnome-terminal.wrapper", "gnome-terminal")]
    [InlineData("/usr/bin/kgx", "kgx")]
    [InlineData("/usr/bin/konsole", "konsole")]
    [InlineData(null, null)]
    public void The_default_terminal_is_the_program_behind_x_terminal_emulator(string? finalTarget, string? expected)
    {
        string? asked = null;
        Assert.Equal(expected, PortableShellServices.DefaultTerminalName(path => { asked = path; return finalTarget; }));
        Assert.Equal("/usr/bin/x-terminal-emulator", asked);
    }

    [Fact]
    public void Ptyxis_behind_x_terminal_emulator_opens_in_the_panel_folder_through_its_own_option()
    {
        var first = PortableShellServices.LinuxTerminals(Folder, "ls", preferred: null, defaultTerminal: "ptyxis").First();
        Assert.Equal("ptyxis", first.Exe);
        Assert.Equal(["--new-window", "--working-directory=" + Folder], first.Open);
        Assert.Equal(["--new-window", "--working-directory=" + Folder, "--", "/bin/sh", "-c", "ls"], first.Run);
        Assert.True(first.System);
    }

    [Fact]
    public void The_gnome_terminal_wrapper_gives_gnome_terminal_its_folder_option()
    {
        var first = PortableShellServices.LinuxTerminals(Folder, "ls", null, PortableShellServices.DefaultTerminalName(_ => "/usr/bin/gnome-terminal.wrapper")).First();
        Assert.Equal("gnome-terminal", first.Exe);
        Assert.Equal(["--working-directory=" + Folder], first.Open);
    }

    [Fact]
    public void Without_x_terminal_emulator_GNOME_Console_is_among_the_terminals_and_takes_the_folder()
    {
        var terminals = PortableShellServices.LinuxTerminals(Folder, "ls", null, defaultTerminal: null).ToList();
        Assert.Equal("x-terminal-emulator", terminals[0].Exe);
        var console = Assert.Single(terminals, t => t.Exe == "kgx");
        Assert.Equal(["--working-directory=" + Folder], console.Open);
        Assert.Equal(["--working-directory=" + Folder, "--", "/bin/sh", "-c", "ls"], console.Run);
        Assert.Equal("xterm", terminals[^1].Exe);
    }

    [Fact]
    public void An_unknown_default_and_the_user_s_TERMINAL_keep_their_places()
    {
        var terminals = PortableShellServices.LinuxTerminals(Folder, "ls", preferred: "my-term", defaultTerminal: "uxterm").ToList();
        Assert.Equal(("my-term", false), (terminals[0].Exe, terminals[0].System));
        Assert.Equal(["-e", "/bin/sh", "-c", "ls"], terminals[0].Run);
        Assert.Equal("x-terminal-emulator", terminals[1].Exe);
    }

    [Fact]
    public void System_helpers_come_from_the_OS_tool_directories_and_NixOS_system_profile_only()
    {
        Assert.Equal(["/usr/bin", "/bin", "/usr/sbin", "/sbin", "/run/current-system/sw/bin"], PortableShellServices.SystemToolDirectories);
    }
}
