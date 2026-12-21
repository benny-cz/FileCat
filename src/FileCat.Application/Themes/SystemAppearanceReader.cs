using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FileCat.Themes;

/// <summary>The operating system's appearance: whether high contrast is on, and whether apps are asked to be dark (null when unknown).</summary>
public sealed record OsAppearance(bool HighContrast, bool? Dark);

/// <summary>
/// Reads the operating system's light or dark setting and high-contrast mode without Avalonia (spec §3.2), for the desktop's
/// System choice as the terminal resolves it: the Windows personalization setting and SPI_GETHIGHCONTRAST, GNOME's
/// color-scheme and high-contrast settings through gsettings, and macOS's AppleInterfaceStyle and Increase contrast through
/// defaults. It may start a process, so callers run it off their loop with a time limit; it never throws.
/// </summary>
public static class SystemAppearanceReader
{
    /// <summary>The appearance, or null when the system cannot say within <paramref name="limit"/>.</summary>
    public static async Task<OsAppearance?> ReadAsync(TimeSpan limit)
    {
        var read = Task.Factory.StartNew(Read, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var done = await Task.WhenAny(read, Task.Delay(limit)).ConfigureAwait(false);
        return done == read ? await read.ConfigureAwait(false) : null;
    }

    private static OsAppearance? Read()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return ReadWindows();
            if (OperatingSystem.IsMacOS()) return ReadMac();
            if (OperatingSystem.IsLinux()) return ReadLinux();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
                                   System.ComponentModel.Win32Exception or System.Security.SecurityException)
        { }
        return null;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static OsAppearance ReadWindows()
    {
        bool? dark = null;
        using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            if (key?.GetValue("AppsUseLightTheme") is int light) dark = light == 0;
        var contrast = new HighContrastInfo { Size = (uint)Marshal.SizeOf<HighContrastInfo>() };
        bool high = SystemParametersInfo(0x0042, contrast.Size, ref contrast, 0) && (contrast.Flags & 1) != 0;
        return new OsAppearance(high, dark);
    }

    private static OsAppearance? ReadMac()
    {
        // "Dark" when dark; the key is absent (exit status 1) in light mode.
        var style = Run("/usr/bin/defaults", "read", "-g", "AppleInterfaceStyle");
        bool? dark = style is null ? null : style.Value.Code == 0 ? style.Value.Output.Trim().Equals("Dark", StringComparison.OrdinalIgnoreCase) : false;
        var contrast = Run("/usr/bin/defaults", "read", "com.apple.universalaccess", "increaseContrast");
        bool high = contrast is { Code: 0 } c && c.Output.Trim() == "1";
        return dark is null && contrast is null ? null : new OsAppearance(high, dark);
    }

    private static OsAppearance? ReadLinux()
    {
        string? gsettings = FileCat.Core.Platform.SystemPrograms.Find("gsettings") ?? (File.Exists("/usr/local/bin/gsettings") ? "/usr/local/bin/gsettings" : null);
        if (gsettings is null) return null;
        var scheme = Run(gsettings, "get", "org.gnome.desktop.interface", "color-scheme");
        bool? dark = null;
        if (scheme is { Code: 0 } s)
        {
            string value = s.Output.Trim().Trim('\'');
            if (value == "prefer-dark") dark = true;
            else if (value == "prefer-light") dark = false;
        }
        if (dark is null && Run(gsettings, "get", "org.gnome.desktop.interface", "gtk-theme") is { Code: 0 } theme)
            dark = theme.Output.Contains("dark", StringComparison.OrdinalIgnoreCase);
        var contrast = Run(gsettings, "get", "org.gnome.desktop.a11y.interface", "high-contrast");
        bool high = contrast is { Code: 0 } c && c.Output.Trim() == "true";
        return scheme is null && contrast is null ? null : new OsAppearance(high, dark);
    }

    private static (int Code, string Output)? Run(string program, params string[] arguments)
    {
        if (!File.Exists(program)) return null;
        var start = new ProcessStartInfo(program)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start);
        if (process is null) return null;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        _ = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(900))
        {
            try { process.Kill(); } catch (InvalidOperationException) { }
            return null;
        }
        return output.Wait(100) ? (process.ExitCode, output.Result) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrastInfo
    {
        public uint Size;
        public uint Flags;
        public nint DefaultScheme;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, ref HighContrastInfo value, uint update);
}
