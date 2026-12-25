using FileCat.Core.Platform;
using System.Diagnostics;

namespace FileCat.Core.Tests;

public sealed class FreedesktopThemeOutputBudgetTests
{
    [Fact]
    public void An_exited_helper_cannot_wait_indefinitely_for_a_descendant_holding_stdout()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("The freedesktop theme helper is a Unix desktop command.");
        string root = Directory.CreateTempSubdirectory("filecat-owned-theme-open-pipe-").FullName;
        string helper = Path.Combine(root, "gsettings");
        string pidFile = helper + ".pid";
        try
        {
            File.WriteAllText(helper,
                "#!/bin/sh\n/bin/sleep 5 &\nprintf '%s\\n' \"$!\" > \"$0.pid\"\nprintf \"'Adwaita'\\n\"\n");
            File.SetUnixFileMode(helper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            bool reachedControl = false;
            for (int attempt = 0; attempt < 10 && !reachedControl; attempt++)
            {
                StopDescendant(pidFile);
                Assert.Null(FreedesktopIcons.QueryGsettings(helper, "org.gnome.desktop.interface", "icon-theme", 2000, out var times, out _));
                // Starting the helper is .NET's and the host's, and it can fail (ETXTBSY from another test's fork while
                // this new script is open for writing there): such an attempt never reached the descendant (R4-2).
                if (times.Started == 0) continue;
                // FileCat's own part, from the started helper to the call letting it go, is what must stay bounded.
                TimeSpan held = Stopwatch.GetElapsedTime(times.Started, times.Stopped);
                Assert.True(held < TimeSpan.FromSeconds(4), $"Theme detection waited {held} for a descendant-held output pipe.");
                reachedControl = File.Exists(pidFile);
            }
            Assert.True(reachedControl, "The owned descendant did not start in ten bounded attempts.");
        }
        finally
        {
            StopDescendant(pidFile);
            Directory.Delete(root, recursive: true);
        }
    }

    private static void StopDescendant(string pidFile)
    {
        if (!File.Exists(pidFile)) return;
        if (int.TryParse(File.ReadAllText(pidFile), out int pid))
        {
            try
            {
                using var child = Process.GetProcessById(pid);
                if (!child.HasExited) { child.Kill(); child.WaitForExit(2000); }
            }
            catch (ArgumentException) { }
        }
        File.Delete(pidFile);
    }

    [Fact]
    public void An_exited_theme_helper_cannot_publish_oversized_descendant_output()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("The freedesktop theme helper is a Unix desktop command.");
        string root = Directory.CreateTempSubdirectory("filecat-owned-theme-output-").FullName;
        byte[] bulk = Enumerable.Repeat((byte)'x', 128 * 1024).ToArray();
        try
        {
            bool reachedControl = false;
            // Each attempt has a helper of its own, so that a late descendant of an earlier one cannot stand in for it.
            for (int attempt = 0; attempt < 10 && !reachedControl; attempt++)
            {
                string helper = Path.Combine(Directory.CreateDirectory(Path.Combine(root, attempt.ToString())).FullName, "gsettings");
                File.WriteAllBytes(helper + ".bulk", bulk);
                File.WriteAllText(helper,
                    "#!/bin/sh\n(: > \"$0.started\"; /bin/cat \"$0.bulk\"; printf \"'Adwaita'\\n\") &\nexit 0\n");
                File.SetUnixFileMode(helper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                // Every attempt must refuse the output; only one whose descendant ran proves why. A start can fail
                // (ETXTBSY from another test's fork, R4-2), and then the descendant never ran.
                Assert.Null(FreedesktopIcons.QueryGsettings(helper, "org.gnome.desktop.interface", "icon-theme", 2000, out var times, out _));
                if (times.Started == 0 || !File.Exists(helper + ".started")) continue;
                Assert.Equal(bulk, File.ReadAllBytes(helper + ".bulk"));
                reachedControl = true;
            }
            Assert.True(reachedControl, "The owned descendant did not start its output control in ten bounded attempts.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Assert.False(Directory.Exists(root));
        }
    }
}
