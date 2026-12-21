using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using FileCat.Core.State;

namespace FileCat.App;

internal static partial class StartupRefusalAlert
{
    internal enum Package { LinuxInstalled, LinuxTarball, LinuxAppImage, MacApplication }

    internal static Package PackageForThisProcess()
    {
        if (OperatingSystem.IsMacOS()) return Package.MacApplication;
        return LinuxPackage(AppContext.BaseDirectory, !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("APPIMAGE")));
    }

    internal static Package LinuxPackage(string directory, bool appImage)
    {
        if (appImage) return Package.LinuxAppImage;
        return directory.StartsWith("/usr/lib/filecat/", StringComparison.Ordinal) ||
               directory.StartsWith("/opt/filecat/", StringComparison.Ordinal)
            ? Package.LinuxInstalled : Package.LinuxTarball;
    }

    internal static string Format(Exception refusal, Package package)
    {
        const string prefix = "FileCat did not start. No FileCat profile was opened. ";
        string setup = package switch
        {
            Package.MacApplication => "Run install-launch-guard.sh with sudo from FileCat.app/Contents/Resources.",
            Package.LinuxAppImage => "Follow the AppImage launch guard setup on " + LaunchGuardSetup.DownloadPage,
            Package.LinuxInstalled => "Repair or reinstall the FileCat package so it provisions the launch guard.",
            _ => "Run sudo ./install-launch-guard.sh from the unpacked FileCat tarball.",
        };
        var cause = LaunchRefusal.CauseOf(refusal);
        return prefix + (cause switch
        {
            LaunchRefusalCause.MissingEndpoint => "A machine launch guard endpoint is missing. " + setup,
            LaunchRefusalCause.MissingOrInaccessibleEndpoint => "FileCat could not tell whether the machine launch guard was missing or inaccessible. " + setup,
            LaunchRefusalCause.UnverifiableEndpoint => "FileCat could not verify the installed launch guard. " + setup,
            LaunchRefusalCause.LegacyPeer => "Another FileCat process is running outside the machine launch guard. Close older or unguarded FileCat processes and start again.",
            LaunchRefusalCause.CensusIncomplete => "FileCat could not verify the other processes. Retry and include this message if the problem persists.",
            // A scan, another session's file changes, or a session that runs alone (elevated filecat-tui or its Snap).
            _ => LaunchRefusal.BusyAdvice(cause) ?? refusal.Message,
        });
    }

    internal static int Refuse(string text, TextWriter error, Func<bool> canPresent, Action<string> present)
    {
        error.WriteLine(text);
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

    internal static void Show(string text) => AppBuilder.Configure(() => new RefusalApplication(text))
        .UsePlatformDetect().StartWithClassicDesktopLifetime([]);

    internal sealed class RefusalApplication(string text) : Application
    {
        // As App.axaml names the main application: assistive technology and the desktop otherwise saw "Avalonia
        // Application" for this window, and on Linux Orca met its layout by class name ("VisualLayerManager",
        // "Border") above the focused Close button (RC rehearsal, 17-18 December 2026).
        public override void Initialize()
        {
            Name = "FileCat";
            Styles.Add(new FluentTheme());
            Controls.AtSpiLayoutNames.Install(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var button = new Button { Content = "Close", IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
                var window = new RefusalWindow
                {
                    Title = "FileCat startup", SizeToContent = SizeToContent.Height, Width = 480,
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
