using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.State;
using Xunit;

namespace FileCat.Core.Tests;

/// <summary>
/// A start refused because the machine launch guard was never set up names the one-time step (the AppImage, the tar.gz
/// and a macOS app started before install-launch-guard.sh ran); other refusals keep their own words.
/// </summary>
public sealed class LaunchGuardSetupTests
{
    private const UnixFileMode Shared = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
        UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    [Fact]
    public void Other_refusals_keep_their_words()
    {
        foreach (string refusal in new[]
        {
            "A FileCat scan owns machine launch admission; startup was refused.",
            "The machine guard endpoint changed or has unsafe ownership or permissions.",
            "",
        })
            Assert.Equal(refusal, LaunchGuardSetup.Explain(Fault.New<IOException>(LocalizedText.Rendered(refusal))));
    }

    [Fact]
    public void A_start_refused_by_another_session_says_what_to_close_or_wait_for()
    {
        // RC test, 18 December 2026: filecat-tui-admin refused beside an open FileCat printed "Another FileCat session
        // owns the machine guard; startup was refused.", which said neither who held it nor what to close.
        Assert.Contains("Close them in every account", LaunchGuardSetup.Explain(
            LaunchRefusal.Error(LaunchRefusalCause.OtherSessionsRunning, LocalizedText.Rendered("raw guard refusal"))), StringComparison.Ordinal);
        Assert.Contains("filecat-tui-admin", LaunchGuardSetup.Explain(
            LaunchRefusal.Error(LaunchRefusalCause.SoleSessionRunning, LocalizedText.Rendered("raw guard refusal"))), StringComparison.Ordinal);
        Assert.Contains("still changing files for this account", LaunchGuardSetup.Explain(
            LaunchRefusal.Error(LaunchRefusalCause.SessionBusy, LocalizedText.Rendered("raw guard refusal"))), StringComparison.Ordinal);
        Assert.Contains("live device scan", LaunchGuardSetup.Explain(
            LaunchRefusal.Error(LaunchRefusalCause.ScanBusy, LocalizedText.Rendered("raw guard refusal"))), StringComparison.Ordinal);
        foreach (var cause in new[] { LaunchRefusalCause.Unclassified, LaunchRefusalCause.LegacyPeer, LaunchRefusalCause.UnverifiableEndpoint })
            Assert.Equal("raw guard refusal", LaunchGuardSetup.Explain(LaunchRefusal.Error(cause, LocalizedText.Rendered("raw guard refusal"))));
        Assert.Equal("The operation failed. System message: “plain failure” (IOException).", LaunchGuardSetup.Explain(new IOException("plain failure")));
    }

    [Fact]
    public void A_missing_Linux_guard_names_the_deb_the_script_and_the_download_page()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The Linux machine launch guard."); return; }
        string root = Directory.CreateTempSubdirectory("filecat-guard-missing-").FullName;
        try
        {
            File.SetUnixFileMode(root, Shared);
            // The guard's own refusal for a folder without its two root-owned files, as on a computer without the .deb.
            var refused = Assert.ThrowsAny<IOException>(() => MachineLaunchGuard.OpenFixture(root, UnixPermissions.CurrentUserId));
            Assert.Equal(LaunchSetupProblem.EndpointUnavailable, Fault.Reason<LaunchSetupProblem>(refused));
            string explained = LaunchGuardSetup.Explain(refused);
            Assert.StartsWith(refused.Message, explained, StringComparison.Ordinal);
            Assert.Contains(".deb package", explained, StringComparison.Ordinal);
            Assert.Contains("sudo ./install-launch-guard.sh", explained, StringComparison.Ordinal);
            Assert.Contains(LaunchGuardSetup.DownloadPage, explained, StringComparison.Ordinal);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void A_missing_macOS_guard_endpoint_names_the_script()
    {
        if (!OperatingSystem.IsMacOS()) { Assert.Skip("The macOS machine launch guard."); return; }
        string top = Directory.CreateTempSubdirectory("filecat-guard-missing-").FullName;
        try
        {
            string root = Path.Join(UnixFiles.RealPath(top) ?? top, "launch-v1");
            Directory.CreateDirectory(root, Shared);
            var refused = Assert.ThrowsAny<IOException>(() =>
                MacLaunchGuard.OpenFixture(root, UnixPermissions.CurrentUserId, Environment.ProcessId));
            Assert.Equal(LaunchSetupProblem.EndpointUnavailable, Fault.Reason<LaunchSetupProblem>(refused));
            string explained = LaunchGuardSetup.Explain(refused);
            Assert.Contains("install-launch-guard.sh", explained, StringComparison.Ordinal);
            Assert.Contains("FileCat.app/Contents/Resources", explained, StringComparison.Ordinal);
            Assert.Contains(LaunchGuardSetup.DownloadPage, explained, StringComparison.Ordinal);
        }
        finally { Directory.Delete(top, recursive: true); }
    }

    [Fact]
    public void Windows_refusals_are_left_alone()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows has no pre-provisioned guard endpoint."); return; }
        var refused = LaunchRefusal.NotSetUp(LaunchRefusalCause.MissingEndpoint,
            Fault.New<IOException>(LocalizedText.Rendered("The pre-provisioned machine guard endpoint is missing or inaccessible.")));
        Assert.Equal(refused.Message, LaunchGuardSetup.Explain(refused));
    }
}
