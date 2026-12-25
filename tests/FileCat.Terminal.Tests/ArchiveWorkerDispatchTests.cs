namespace FileCat.Terminal.Tests;

public sealed class ArchiveWorkerDispatchTests
{
    [Theory]
    [InlineData("--archive-linux-launch")]
    [InlineData("--archive-linux-worker")]
    public void Linux_worker_modes_refuse_bad_startup_before_help_or_profile_writes(string mode)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The Linux worker entry requires Linux."); return; }
        string profile = Path.Join(Path.GetTempPath(), "filecat-worker-entry-" + Guid.NewGuid().ToString("N"));

        Assert.Equal(65, TerminalEntry.RunPaired([mode, "--help", "--data", profile]));
        Assert.False(Directory.Exists(profile));
    }

    [Fact]
    public void Mac_worker_mode_refuses_bad_startup_before_help_or_profile_writes()
    {
        if (!OperatingSystem.IsMacOS()) { Assert.Skip("The macOS worker entry requires macOS."); return; }
        string profile = Path.Join(Path.GetTempPath(), "filecat-worker-entry-" + Guid.NewGuid().ToString("N"));

        Assert.Equal(65, TerminalEntry.RunPaired(["--archive-mac-worker", "--help", "--data", profile]));
        Assert.False(Directory.Exists(profile));
    }
}
