using System.Diagnostics;

namespace FileCat.Terminal;

/// <summary>How many colors FileCat may write: none (NO_COLOR), the terminal's own 16, 256 indexed colors, or 24-bit.</summary>
internal enum TerminalColorDepth { Monochrome, Colors16, Colors256, TrueColor }

/// <summary>
/// The detected color depth (M-40), the step of the detection ladder that decided it (spec §3.5) and what that step read,
/// for Key capture. <paramref name="ForceColor"/> notes FORCE_COLOR or CLICOLOR_FORCE, which cannot change the result.
/// <paramref name="AskRgb"/> says whether an XTGETTCAP answer may still raise 16 or 256 colors to truecolor (step 10).
/// </summary>
internal sealed record ColorDepthDetection(TerminalColorDepth Depth, int Step, string Signal, string? ForceColor = null,
    bool AskRgb = false, string? Problem = null)
{
    /// <summary>"truecolor", "256", "16" or "none", as <c>--colors</c> takes them.</summary>
    internal static string Name(TerminalColorDepth depth) => depth switch
    {
        TerminalColorDepth.TrueColor => "truecolor",
        TerminalColorDepth.Colors256 => "256",
        TerminalColorDepth.Colors16 => "16",
        _ => "none",
    };

    /// <summary>One line for Key capture: the depth, and the step and signal that decided it.</summary>
    internal string Describe() =>
        $"Colors: {Name(Depth)} (step {Step}: {Signal})" +
        (ForceColor is { } force ? $"; {force} is noted, it cannot raise the depth" : "") +
        (Problem is { } problem ? "; " + problem : "");
}

/// <summary>What the detection ladder asks outside the environment; tests stand in for the console, terminfo and tmux.</summary>
internal interface IColorDepthProbes
{
    /// <summary>A Windows console that accepts VT processing on Windows 10 1703 (build 15063) or later.</summary>
    bool WindowsConsoleTrueColor(out string detail);

    /// <summary>Whether the terminfo entry for <paramref name="term"/> has the RGB or Tc capability; null when it cannot be read.</summary>
    bool? TerminfoDirectColor(string term, out string detail);

    /// <summary>Whether tmux (3.2 and later) lists RGB among its client's terminal features; null when tmux does not answer.</summary>
    bool? TmuxClientRgb();
}

/// <summary>
/// The color-depth ladder of spec §3.5, first match wins: an explicit <c>--colors</c> or <c>FILECAT_COLORS</c>;
/// <c>NO_COLOR</c>; <c>FORCE_COLOR</c>/<c>CLICOLOR_FORCE</c> (noted only); <c>COLORTERM</c> and <c>WT_SESSION</c> (each
/// skipped inside tmux and GNU screen); the SSH rule; a Windows console with VT processing on build 15063 or later;
/// terminfo <c>RGB</c> or <c>Tc</c> (inside tmux, its client features) or a <c>-direct</c> <c>TERM</c>; a <c>-256color</c>
/// <c>TERM</c>; else 16 colors, which an XTGETTCAP answer may still raise (step 10).
/// </summary>
internal static class ColorDepthDetector
{
    /// <summary>The Windows build from which a console that accepts VT processing draws 24-bit color (Windows 10 1703).</summary>
    internal const int WindowsTrueColorBuild = 15063;

    /// <summary>Parses a <c>--colors</c> or <c>FILECAT_COLORS</c> value; null for anything else.</summary>
    internal static TerminalColorDepth? ParseChoice(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "none" => TerminalColorDepth.Monochrome,
        "16" => TerminalColorDepth.Colors16,
        "256" => TerminalColorDepth.Colors256,
        "truecolor" => TerminalColorDepth.TrueColor,
        _ => null,
    };

    /// <summary>Whether a FORCE_COLOR or CLICOLOR_FORCE value counts as set: not empty, "0" or "false" (force-color.org).</summary>
    internal static bool ForceSet(string? value) =>
        !string.IsNullOrEmpty(value) && value != "0" && !value.Equals("false", StringComparison.OrdinalIgnoreCase);

    /// <summary>Inside tmux or GNU screen, where COLORTERM and WT_SESSION may be inherited from the outer terminal.</summary>
    internal static bool InsideMultiplexer(Func<string, string?> env)
    {
        string term = env("TERM") ?? "";
        return Has(env, "TMUX") || Has(env, "STY") || term.StartsWith("screen", StringComparison.Ordinal) ||
            term.StartsWith("tmux", StringComparison.Ordinal);
    }

    /// <summary>Inside GNU screen (and not a tmux that names itself screen), whose versions before 5.0 have no 24-bit SGR.</summary>
    internal static bool InsideScreen(Func<string, string?> env) =>
        Has(env, "STY") || !Has(env, "TMUX") && (env("TERM") ?? "").StartsWith("screen", StringComparison.Ordinal);

    /// <summary>An SSH session: the client's terminal is unknown, so the local console says nothing about it.</summary>
    internal static bool InsideSsh(Func<string, string?> env) =>
        Has(env, "SSH_CONNECTION") || Has(env, "SSH_CLIENT") || Has(env, "SSH_TTY");

    /// <summary>The current process's depth: <paramref name="colorsOption"/> is <c>--colors</c>, or null when not given.</summary>
    internal static ColorDepthDetection Current(string? colorsOption) =>
        Detect(Environment.GetEnvironmentVariable, colorsOption, SystemColorDepthProbes.Instance, OperatingSystem.IsWindows());

    internal static ColorDepthDetection Detect(Func<string, string?> env, string? colorsOption, IColorDepthProbes probes, bool windows)
    {
        string? problem = null;
        // 1. An explicit choice wins, as no-color.org advises; an unknown value is reported and the ladder goes on.
        if (colorsOption is not null)
        {
            if (ParseChoice(colorsOption) is { } chosen) return new(chosen, 1, "--colors=" + ColorDepthDetection.Name(chosen));
            problem = $"--colors={colorsOption} is not none, 16, 256 or truecolor and was ignored";
        }
        if (env("FILECAT_COLORS") is { Length: > 0 } variable)
        {
            if (ParseChoice(variable) is { } chosen)
                return new(chosen, 1, "FILECAT_COLORS=" + ColorDepthDetection.Name(chosen), Problem: problem);
            problem ??= $"FILECAT_COLORS={variable} is not none, 16, 256 or truecolor and was ignored";
        }
        // 2. NO_COLOR set (non-empty): monochrome.
        if (Has(env, "NO_COLOR")) return new(TerminalColorDepth.Monochrome, 2, "NO_COLOR", Problem: problem);
        // 3. FORCE_COLOR and CLICOLOR_FORCE are noted: every later step gives at least 16 colors anyway.
        string? force = ForceSet(env("FORCE_COLOR")) ? "FORCE_COLOR" : ForceSet(env("CLICOLOR_FORCE")) ? "CLICOLOR_FORCE" : null;
        bool multiplexed = InsideMultiplexer(env);
        string term = env("TERM") ?? "";
        // 4. COLORTERM, unless inherited into tmux or GNU screen.
        if (!multiplexed && env("COLORTERM") is "truecolor" or "24bit")
            return new(TerminalColorDepth.TrueColor, 4, "COLORTERM=" + env("COLORTERM"), force, Problem: problem);
        // 5. Windows Terminal, outside tmux and GNU screen.
        if (!multiplexed && Has(env, "WT_SESSION"))
            return new(TerminalColorDepth.TrueColor, 5, "WT_SESSION", force, Problem: problem);
        // 6 and 7. A local Windows console that accepts VT processing; over SSH the client's terminal is unknown.
        bool ssh = InsideSsh(env);
        if (windows && !ssh && probes.WindowsConsoleTrueColor(out string console))
            return new(TerminalColorDepth.TrueColor, 7, console, force, Problem: problem);
        // 8. terminfo RGB or Tc (inside tmux: its client features), or a -direct TERM.
        if (term.EndsWith("-direct", StringComparison.Ordinal))
            return new(TerminalColorDepth.TrueColor, 8, "TERM=" + term, force, Problem: problem);
        if (Has(env, "TMUX") && probes.TmuxClientRgb() == true)
            return new(TerminalColorDepth.TrueColor, 8, "tmux client features list RGB", force, Problem: problem);
        if (term.Length > 0 && probes.TerminfoDirectColor(term, out string capability) == true)
            return new(TerminalColorDepth.TrueColor, 8, capability, force, Problem: problem);
        // 10 is asked later (an XTGETTCAP answer may raise these), never inside GNU screen.
        bool ask = !InsideScreen(env);
        // 9. A -256color TERM.
        if (term.EndsWith("-256color", StringComparison.Ordinal))
            return new(TerminalColorDepth.Colors256, 9, "TERM=" + term, force, ask, problem);
        // 11. Otherwise 16 colors.
        string signal = ssh ? "SSH session, no other signal" : term.Length > 0 ? "TERM=" + term + ", no other signal" : "no signal";
        return new(TerminalColorDepth.Colors16, 11, signal, force, ask, problem);
    }

    private static bool Has(Func<string, string?> env, string name) => !string.IsNullOrEmpty(env(name));
}

/// <summary>The real console, terminfo database and tmux server.</summary>
internal sealed class SystemColorDepthProbes : IColorDepthProbes
{
    internal static readonly SystemColorDepthProbes Instance = new();

    public bool WindowsConsoleTrueColor(out string detail)
    {
        int build = Environment.OSVersion.Version.Build;
        if (!OperatingSystem.IsWindows() || !WindowsConsole.AcceptsVirtualTerminal())
        {
            detail = "no console with VT processing";
            return false;
        }
        if (build < ColorDepthDetector.WindowsTrueColorBuild)
        {
            detail = $"Windows console build {build}, before 15063";
            return false;
        }
        detail = $"Windows console with VT processing, build {build}";
        return true;
    }

    public bool? TerminfoDirectColor(string term, out string detail)
    {
        var entry = Terminfo.Find(term, Environment.GetEnvironmentVariable);
        if (entry is null)
        {
            detail = "no terminfo entry for " + term;
            return null;
        }
        string? capability = entry.Has("RGB") ? "RGB" : entry.Has("Tc") ? "Tc" : null;
        detail = capability is null ? "terminfo " + term + " has neither RGB nor Tc" : $"terminfo {capability} ({term})";
        return capability is not null;
    }

    public bool? TmuxClientRgb()
    {
        if (OperatingSystem.IsWindows() || TerminalHandoff.Resolve("tmux", out _) is not { } tmux) return null;
        try
        {
            var start = new ProcessStartInfo(tmux)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add("display");
            start.ArgumentList.Add("-p");
            start.ArgumentList.Add("#{client_termfeatures}");
            using var process = Process.Start(start);
            if (process is null) return null;
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(800))
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                return null;
            }
            if (process.ExitCode != 0 || !output.Wait(200)) return null;
            return TmuxFeaturesListRgb(output.Result);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Whether tmux's comma-separated client features ("256,RGB,bpaste,…") include RGB.</summary>
    internal static bool TmuxFeaturesListRgb(string features) =>
        features.Trim().Split(',').Any(feature => feature.Trim().Equals("RGB", StringComparison.Ordinal));
}
