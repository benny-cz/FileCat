using FileCat.Core.Archives.Linux;

namespace FileCat.Core.Tests;

/// <summary>
/// Release finding F24: FileCat started in a login session's cgroup (Cinnamon on Linux Mint) runs again once inside a
/// scope of the systemd user manager, where the archive worker's cgroup lives; every other start stays.
/// </summary>
public sealed class LinuxUserScopeTests
{
    private const string Session = "0::/user.slice/user-1000.slice/session-c1.scope\n";
    private const string GnomeApp = "0::/user.slice/user-1000.slice/user@1000.service/app.slice/app-gnome-filecat-2346.scope\n";

    private static string? Stay(uint uid = 1000, string? marker = null, string membership = Session, bool systemd = true,
        bool userManager = true, bool sandboxed = false, bool appImage = false, bool dotnetHost = false) =>
        LinuxUserScope.Stay(uid, marker, membership, systemd, userManager, sandboxed, appImage, dotnetHost);

    [Fact]
    public void A_start_in_a_login_session_scope_moves()
    {
        Assert.Null(Stay());
    }

    [Fact]
    public void Starts_that_cannot_or_need_not_move_stay()
    {
        Assert.Equal("inside the user service", Stay(membership: GnomeApp));
        Assert.Equal("moved once already", Stay(marker: "1"));
        Assert.Equal("root", Stay(uid: 0));
        Assert.Equal("no systemd", Stay(systemd: false));
        Assert.Equal("no running user manager", Stay(userManager: false));
        Assert.Equal("Snap or Flatpak", Stay(sandboxed: true));
        Assert.Equal("AppImage", Stay(appImage: true));
        Assert.Equal("dotnet host", Stay(dotnetHost: true));
    }

    [Fact]
    public void The_move_keeps_the_program_and_every_argument_after_a_separator()
    {
        Assert.Equal(
            ["/usr/bin/systemd-run", "--user", "--scope", "--quiet", "--collect", "--", "/opt/filecat/FileCat", "--left", "/home/u/a b", "-x"],
            LinuxUserScope.Command("/usr/bin/systemd-run", "/opt/filecat/FileCat", ["--left", "/home/u/a b", "-x"]));
    }
}
