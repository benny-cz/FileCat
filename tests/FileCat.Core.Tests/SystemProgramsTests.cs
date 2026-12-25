using FileCat.Core.Platform;

namespace FileCat.Core.Tests;

/// <summary>
/// The OS's own programs are found where each system keeps them (release finding F22): NixOS keeps them in its system
/// profile and its set-user-ID helpers in /run/wrappers/bin; nothing comes from PATH.
/// </summary>
public sealed class SystemProgramsTests
{
    [Fact]
    public void Debian_and_Arch_programs_come_from_usr_bin()
    {
        Assert.Equal("/usr/bin/git", SystemPrograms.Find("git", path => path is "/usr/bin/git" or "/run/current-system/sw/bin/git"));
        Assert.Equal("/usr/bin/pkexec", SystemPrograms.FindSetuid("pkexec", path => path == "/usr/bin/pkexec"));
    }

    [Theory]
    [InlineData("git")]
    [InlineData("gsettings")]
    [InlineData("xdg-open")]
    [InlineData("ssh")]
    [InlineData("kgx")]
    public void NixOS_programs_come_from_the_system_profile(string name)
    {
        string nix = "/run/current-system/sw/bin/" + name;
        Assert.Equal(nix, SystemPrograms.Find(name, path => path == nix || path == "/usr/bin/env"));
    }

    [Fact]
    public void NixOS_set_user_ID_helpers_come_from_its_wrappers_not_the_system_profile()
    {
        // The system profile's pkexec is not set-user-ID; only the wrapper can raise privileges.
        static bool NixOs(string path) => path is "/run/wrappers/bin/pkexec" or "/run/current-system/sw/bin/pkexec";
        Assert.Equal("/run/wrappers/bin/pkexec", SystemPrograms.FindSetuid("pkexec", NixOs));
        Assert.DoesNotContain("/run/current-system/sw/bin", SystemPrograms.SetuidDirectories);
    }

    [Theory]
    [InlineData("")]
    [InlineData("../git")]
    [InlineData("bin/git")]
    [InlineData("..")]
    [InlineData("tools\\git")]
    public void Only_a_bare_program_name_is_looked_up(string name)
    {
        var asked = new List<string>();
        Assert.Null(SystemPrograms.Find(name, path => { asked.Add(path); return true; }));
        Assert.Empty(asked);
    }

    [Fact]
    public void Only_the_system_directories_are_asked()
    {
        var asked = new List<string>();
        Assert.Null(SystemPrograms.Find("missing-tool", path => { asked.Add(path); return false; }));
        Assert.Equal(SystemPrograms.Directories.Select(d => d + "/missing-tool"), asked);
        Assert.Equal(["/usr/bin", "/bin", "/usr/sbin", "/sbin", "/run/current-system/sw/bin"], SystemPrograms.Directories);
    }
}
