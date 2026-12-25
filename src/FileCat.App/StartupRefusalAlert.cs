using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using FileCat.App.Messages;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.App;

internal static partial class StartupRefusalAlert
{
    internal enum Package { LinuxInstalled, LinuxTarball, LinuxAppImage, MacApplication, Flatpak }

    internal static Package PackageForThisProcess()
    {
        if (OperatingSystem.IsMacOS()) return Package.MacApplication;
        if (Services.DesktopReleaseFeatures.FlatpakRoute) return Package.Flatpak;
        return LinuxPackage(AppContext.BaseDirectory, !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("APPIMAGE")));
    }

    internal static Package LinuxPackage(string directory, bool appImage)
    {
        if (appImage) return Package.LinuxAppImage;
        return directory.StartsWith("/usr/lib/filecat/", StringComparison.Ordinal) ||
               directory.StartsWith("/opt/filecat/", StringComparison.Ordinal)
            ? Package.LinuxInstalled : Package.LinuxTarball;
    }

    /// <summary>What shows the messages of the Flatpak's host service.</summary>
    [Technical]
    private const string HostServiceLog = "journalctl -u filecat-account-bridge";

    internal static LocalizedText Format(Exception refusal, Package package)
    {
        var cause = LaunchRefusal.CauseOf(refusal);
        LocalizedText reason = cause switch
        {
            LaunchRefusalCause.MissingEndpoint => StartupMsg.LaunchGuardEndpointMissingText,
            LaunchRefusalCause.MissingOrInaccessibleEndpoint => StartupMsg.LaunchGuardMissingOrInaccessibleText,
            LaunchRefusalCause.UnverifiableEndpoint => StartupMsg.LaunchGuardNotVerifiedText,
            LaunchRefusalCause.LegacyPeer => StartupMsg.AnotherFileCatOutsideLaunchGuardText,
            LaunchRefusalCause.CensusIncomplete when package == Package.Flatpak => StartupMsg.HostServiceCouldNotLookThroughProcessesText(HostServiceLog),
            LaunchRefusalCause.CensusIncomplete => StartupMsg.OtherProcessesNotVerifiedText,
            LaunchRefusalCause.HostServiceMissing => StartupMsg.HostServiceMissingText(LaunchGuardSetup.FlatpakHostPackage, LaunchGuardSetup.DownloadPage),
            LaunchRefusalCause.HostServiceOutdated => StartupMsg.HostServiceOutdatedText(LaunchGuardSetup.FlatpakHostPackage),
            LaunchRefusalCause.FlatpakOutdated => StartupMsg.FlatpakOutdatedText,
            LaunchRefusalCause.HostKernelOutdated => StartupMsg.HostKernelOutdatedText,
            LaunchRefusalCause.HostServiceFailed or LaunchRefusalCause.HostServiceCrowded => StartupMsg.HostServiceCouldNotLetItStartText(HostServiceLog),
            // A scan, another session's file changes, or a session that runs alone (elevated filecat-tui or its Snap).
            _ => LaunchRefusal.BusyAdvice(cause) ?? ErrorText.ForPeople(refusal),
        };
        bool setUp = cause is LaunchRefusalCause.MissingEndpoint or LaunchRefusalCause.MissingOrInaccessibleEndpoint or LaunchRefusalCause.UnverifiableEndpoint;
        return Fmt.Sentences(StartupMsg.FileCatDidNotStartText, reason, setUp ? SetUpStep(package) : null);
    }

    /// <summary>What sets up the launch guard of each package.</summary>
    private static LocalizedText SetUpStep(Package package) => package switch
    {
        Package.MacApplication => StartupMsg.SetUpLaunchGuardMacApplicationText("install-launch-guard.sh"),
        Package.LinuxAppImage => StartupMsg.SetUpLaunchGuardAppImageText(LaunchGuardSetup.DownloadPage),
        Package.LinuxInstalled => StartupMsg.SetUpLaunchGuardInstalledText,
        Package.Flatpak => StartupMsg.SetUpLaunchGuardFlatpakText(LaunchGuardSetup.FlatpakHostPackage),
        _ => StartupMsg.SetUpLaunchGuardTarballText("sudo ./install-launch-guard.sh"),
    };

    internal static int Refuse(LocalizedText text, Action<LocalizedText> write, Func<bool> canPresent, Action<string> present)
    {
        write(text);
        try { if (canPresent()) present(text); }
        catch (Exception failure) when (failure is not (OutOfMemoryException or InsufficientExecutionStackException))
        { /* The original refusal and status survive a failed display connection or alert. */ }
        return 1;
    }

    internal static bool CanPresent()
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return false;
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return false;
        if (HasControllingTerminal()) return false;
        if (OperatingSystem.IsLinux())
            return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")) ||
                   !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        if (!OperatingSystem.IsMacOS() || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SSH_CONNECTION"))) return false;
        nint session = CGSessionCopyCurrentDictionary();
        if (session == 0) return false;
        CFRelease(session);
        return true;
    }

    private static bool HasControllingTerminal()
    {
        try
        {
            using var terminal = File.OpenHandle("/dev/tty", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return true;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static void Show(string text) => Services.LocalizedApplication.Configure(AppBuilder.Configure(() => new RefusalApplication(text))
        .UsePlatformDetect()).StartWithClassicDesktopLifetime([]);

    internal sealed class RefusalApplication(string text) : Avalonia.Application
    {
        // As App.axaml names the main application: assistive technology and the desktop otherwise saw "Avalonia
        // Application" for this window, and on Linux Orca met its layout by class name ("VisualLayerManager",
        // "Border") above the focused Close button (RC rehearsal, 17-18 December 2026).
        public override void Initialize()
        {
            Name = "FileCat";
            Styles.Add(new FluentTheme());
            Controls.AtSpiLayoutNames.Install(this);
            Services.LocalizedApplication.Install(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var button = new Button { Content = StartupMsg.Close, IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
                var window = new RefusalWindow
                {
                    Title = StartupMsg.FileCatStartup, SizeToContent = SizeToContent.Height, Width = 480,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    Content = new StackPanel
                    {
                        Margin = new Thickness(20), Spacing = 16,
                        Children = { new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, button },
                    },
                };
                button.Click += (_, _) => window.Close();
                window.Opened += (_, _) => button.Focus();
                desktop.MainWindow = window;
            }
            base.OnFrameworkInitializationCompleted();
        }
    }

    /// <summary>
    /// The alert's window, with the peer of FileCat's own windows: on Linux its bridge gives the application object
    /// the desktop as its parent before Avalonia embeds the application, without which Orca 51 ignores the alert.
    /// </summary>
    private sealed class RefusalWindow : Window
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new Controls.DescendantFocusWindowAutomationPeer(this);
    }

    [LibraryImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static partial nint CGSessionCopyCurrentDictionary();
    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial void CFRelease(nint value);
}
