using FileCat.Core.Tools;

namespace FileCat.Core.Tests;

public sealed class CdCommandTests
{
    [Theory]
    [InlineData("cd", "")]
    [InlineData("  CD  ", "")]
    [InlineData("cd src", "src")]
    [InlineData(" cd \t src  ", "src")]
    [InlineData("cd ..", "..")]
    [InlineData("cd..", "..")]
    [InlineData(@"cd..\..", @"..\..")]
    [InlineData(@"cd\", @"\")]
    [InlineData(@"cd\Windows", @"\Windows")]
    [InlineData("cd/usr/share", "/usr/share")]
    [InlineData("cd \"a b\"", "a b")]
    [InlineData(@"cd /d D:\x", @"D:\x")]
    [InlineData("CD /D  \"D:\\a b\"", @"D:\a b")]
    [InlineData(@"cd/d D:\x", @"D:\x")]
    [InlineData("CD/D   src ", "src")]
    [InlineData("cd /data", "/data")]
    [InlineData("cd/data", "/data")]
    [InlineData("cd /d/x", "/d/x")]
    [InlineData("chdir src", "src")]
    [InlineData("chdir /d src", "src")]
    public void Reads_the_folder_of_a_cd(string typed, string folder)
    {
        Assert.True(CdCommand.TryParse(typed, out string found));
        Assert.Equal(folder, found);
        Assert.True(CdCommand.TryFind(typed, out int start, out int end));
        Assert.Equal(folder, typed[start..end].Trim('"'));
    }

    [Theory]
    [InlineData("cd /d")]
    [InlineData("CD /D  ")]
    [InlineData("cd/d")]
    public void A_lone_d_is_a_switch_on_Windows_and_a_folder_elsewhere(string typed)
    {
        Assert.True(CdCommand.TryParse(typed, out string found));
        Assert.Equal(OperatingSystem.IsWindows() ? "" : typed.Trim()[^2..], found);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("cdrom")]
    [InlineData("cde x")]
    [InlineData("cd-notes.txt")]
    [InlineData("echo cd x")]
    [InlineData("chdir")]
    public void Leaves_other_commands_alone(string typed) => Assert.False(CdCommand.TryParse(typed, out _));
}
