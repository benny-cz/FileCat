using Avalonia.Headless.XUnit;
using System.Security.Cryptography;
using System.Text;
using FileCat.App.Services;
using FileCat.Core.Diagnostics;
using FileCat.Core.State;

namespace FileCat.App.Tests;

/// <summary>
/// Release plan V11 ("failed state writes"): when FileCat cannot save a state file — a full disk, a folder made
/// read-only — the user is told once, not every minute, and FileCat keeps trying. Before, every such failure went to
/// the log only, so changes silently did not survive a restart.
/// </summary>
public sealed class StateSaveFailureTests
{
    [Fact]
    public void Refused_volume_defers_full_retries_but_saves_the_latest_in_memory_change_after_recovery()
    {
        long clock = 0;
        var retry = new StateVolumeSaveRetryGate(() => clock, linuxVolumeRetry: true);
        bool volumeTypeSupported = false;
        int fullWrites = 0;
        int probes = 0;
        int liveValue = 0;
        int savedValue = 0;

        void Save()
        {
            if (!retry.ShouldAttempt(() =>
                {
                    probes++;
                    return volumeTypeSupported;
                })) return;
            fullWrites++;
            if (!volumeTypeSupported)
            {
                retry.Failed(StateSaveRefusal.UnverifiedVolume());
                return;
            }
            savedValue = liveValue;
            retry.Succeeded();
        }

        liveValue = 1;
        Save();
        for (int i = 2; i <= 100; i++)
        {
            liveValue = i;
            Save();
        }
        Assert.Equal(1, fullWrites);
        Assert.Equal(0, probes);
        Assert.Equal(0, savedValue);

        clock = 60_000;
        Save(); // the cheap volume probe still sees the refused type
        clock = 119_999;
        Save();
        Assert.Equal(1, probes);
        Assert.Equal(1, fullWrites);

        volumeTypeSupported = true;
        clock = 120_000;
        Save();
        Assert.Equal(2, fullWrites);
        Assert.Equal(100, savedValue);
        liveValue = 101;
        Save();
        Assert.Equal(3, fullWrites);
        Assert.Equal(101, savedValue);
        Assert.Equal(2, probes); // a verified success clears the retry hint

        retry.Failed(new IOException("The disk is full."));
        Assert.True(retry.ShouldAttempt(() => throw new InvalidOperationException("No probe needed.")));
    }

    [Fact]
    public void Refused_volume_probes_only_once_at_the_retry_boundary_under_concurrent_saves()
    {
        long clock = 0;
        var retry = new StateVolumeSaveRetryGate(() => clock, linuxVolumeRetry: true);
        retry.Failed(StateSaveRefusal.UnverifiedVolume());
        clock = 60_000;
        int probes = 0;
        Parallel.For(0, 128, _ => Assert.False(retry.ShouldAttempt(() =>
        {
            Interlocked.Increment(ref probes);
            return false;
        })));
        Assert.Equal(1, probes);
    }

    [Fact]
    public void NonLinux_state_failures_keep_the_existing_immediate_retry_behavior()
    {
        var retry = new StateVolumeSaveRetryGate(() => 0, linuxVolumeRetry: false);
        retry.Failed(StateSaveRefusal.UnverifiedVolume());
        Assert.True(retry.ShouldAttempt(() => throw new InvalidOperationException("No Linux type probe expected.")));

        var hostDefault = new StateVolumeSaveRetryGate(() => 0);
        hostDefault.Failed(StateSaveRefusal.UnverifiedVolume());
        Assert.Equal(!OperatingSystem.IsLinux(),
            hostDefault.ShouldAttempt(() => throw new InvalidOperationException("The first retry needs no probe.")));
    }

    [AvaloniaFact]
    public void Oversized_settings_and_history_are_loaded_read_only_and_never_saved_over()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-state-budget", Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AppPaths.Resolve(overrideRoot: Path.Combine(root, "data"));
            Directory.CreateDirectory(paths.SettingsDirectory);
            foreach (string path in new[] { paths.SettingsFile, paths.HistoryFile })
            {
                using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
                writer.Write("{\"SchemaVersion\":1,\"padding\":\"");
                char[] padding = new char[64 * 1024];
                Array.Fill(padding, 'A');
                for (int i = 0; i < 129; i++) writer.Write(padding);
                writer.Write("\"}");
            }
            string settingsBefore;
            string historyBefore;
            using (var stream = File.OpenRead(paths.SettingsFile)) settingsBefore = Convert.ToHexString(SHA256.HashData(stream));
            using (var stream = File.OpenRead(paths.HistoryFile)) historyBefore = Convert.ToHexString(SHA256.HashData(stream));

            using (var services = AppServices.CreateForPaths(paths))
            {
                Assert.Equal(StateLoadStatus.OversizedReadOnly, services.SettingsStatus);
                Assert.Equal(StateLoadStatus.OversizedReadOnly, services.HistoryStatus);
                Assert.True(services.SettingsReadOnly);
                services.Settings.ShowHidden = !services.Settings.ShowHidden;
                services.SaveSettings();
                services.SaveHistory();
            }
            using (var stream = File.OpenRead(paths.SettingsFile)) Assert.Equal(settingsBefore, Convert.ToHexString(SHA256.HashData(stream)));
            using (var stream = File.OpenRead(paths.HistoryFile)) Assert.Equal(historyBefore, Convert.ToHexString(SHA256.HashData(stream)));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void A_failed_save_is_told_once_and_tried_again()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-v11-save", Guid.NewGuid().ToString("N"));
        try
        {
            using var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: Path.Combine(root, "data")));
            var told = new List<string>();
            services.StateSaveFailed += text => told.Add(text);

            // Block the destination on Unix, where saves deliberately use a fresh temporary sibling;
            // retain the fixed temporary-path control on Windows.
            string blocker = OperatingSystem.IsWindows()
                ? services.Paths.SettingsFile + ".tmp"
                : services.Paths.SettingsFile;
            Directory.CreateDirectory(blocker);
            services.Settings.ShowHidden = !services.Settings.ShowHidden;
            services.SaveSettings();
            services.SaveSettings();
            services.SaveSettings();
            Assert.Single(told);
            Assert.Contains("settings", told[0], StringComparison.Ordinal);
            Assert.Contains("will not survive a restart", told[0], StringComparison.Ordinal);
            Assert.Equal(1, File.ReadAllLines(AppLog.CurrentLogFile).Count(line =>
                line.Contains("Saving settings failed", StringComparison.Ordinal)));

            // Once the cause is gone, the next save goes through, and nothing more is said.
            Directory.Delete(blocker);
            services.SaveSettings();
            Assert.Single(told);
            Assert.Contains($"\"ShowHidden\": {services.Settings.ShowHidden.ToString().ToLowerInvariant()}", File.ReadAllText(services.Paths.SettingsFile), StringComparison.Ordinal);
            Assert.Equal(1, File.ReadAllLines(AppLog.CurrentLogFile).Count(line =>
                line.Contains("Saving settings failed", StringComparison.Ordinal)));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void A_recovered_save_can_log_a_later_failure_with_the_same_cause()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-v11-recovered-log", Guid.NewGuid().ToString("N"));
        try
        {
            using var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: Path.Combine(root, "data")));
            var told = new List<string>();
            services.StateSaveFailed += text => told.Add(text);
            for (int i = 0; i < 3; i++) services.ReportSaveFailure(StateFileKind.Settings, new IOException("state volume refused"));
            Assert.Single(told);
            Assert.Equal(1, File.ReadAllLines(AppLog.CurrentLogFile).Count(line =>
                line.Contains("Saving settings failed", StringComparison.Ordinal)));

            services.Settings.ShowHidden = !services.Settings.ShowHidden;
            services.SaveSettings();
            Assert.True(File.Exists(services.Paths.SettingsFile));
            services.ReportSaveFailure(StateFileKind.Settings, new IOException("state volume refused"));
            Assert.Single(told); // the user warning remains once per session
            Assert.Equal(2, File.ReadAllLines(AppLog.CurrentLogFile).Count(line =>
                line.Contains("Saving settings failed", StringComparison.Ordinal)));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void A_refused_linux_state_volume_explains_the_selected_path_and_privacy_of_a_workaround()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "The local volume advice is specific to Linux.");
        string root = Path.Combine(Path.GetTempPath(), "filecat-state-volume-advice", Guid.NewGuid().ToString("N"));
        try
        {
            using var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: Path.Combine(root, "data")));
            var told = new List<string>();
            services.StateSaveFailed += text => told.Add(text);
            services.ReportSaveFailure(StateFileKind.Settings, StateSaveRefusal.UnverifiedVolume());
            Assert.Single(told);
            Assert.Contains(services.Paths.SettingsDirectory, told[0], StringComparison.Ordinal);
            Assert.Contains("--data <directory>", told[0], StringComparison.Ordinal);
            Assert.Contains("XDG_CONFIG_HOME", told[0], StringComparison.Ordinal);
            Assert.Contains("unencrypted", told[0], StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
