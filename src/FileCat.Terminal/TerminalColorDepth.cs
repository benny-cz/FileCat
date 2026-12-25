using System.Diagnostics;
using FileCat.Core.Localization;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

/// <summary>How many colors FileCat may write: none (NO_COLOR), the terminal's own 16, 256 indexed colors, or 24-bit.</summary>
internal enum TerminalColorDepth { Monochrome, Colors16, Colors256, TrueColor }

/// <summary>
/// The detected color depth (M-40), the step of the detection ladder that decided it (spec §3.5) and what that step read,
/// for Key capture. <paramref name="ForceColor"/> notes FORCE_COLOR or CLICOLOR_FORCE, which cannot change the result.
/// <paramref name="AskRgb"/> says whether an XTGETTCAP answer may still raise 16 or 256 colors to truecolor (step 10).
/// </summary>
internal sealed record ColorDepthDetection(TerminalColorDepth Depth, int Step, LocalizedText Signal, [Technical] string? ForceColor = null,
    bool AskRgb = false, LocalizedText? Problem = null)
{
    /// <summary>"truecolor", "256", "16" or "none", as <c>--colors</c> takes them.</summary>
    [return: Technical]
    internal static string Name(TerminalColorDepth depth) => depth switch
    {
        TerminalColorDepth.TrueColor => "truecolor",
        TerminalColorDepth.Colors256 => "256",
        TerminalColorDepth.Colors16 => "16",
        _ => "none",
    };

    /// <summary>One line for Key capture: the depth, and the step and signal that decided it.</summary>
    internal LocalizedText Describe() =>
        Fmt.Clauses(TerminalMsg.ColorDepthAndStepText(Name(Depth), Step, Signal),
            ForceColor is { } force ? TerminalMsg.ColorSettingNotedOnlyText(force) : null, Problem);
}

/// <summary>What the detection ladder asks outside the environment; tests stand in for the console, terminfo and tmux.</summary>
internal interface IColorDepthProbes
{
    /// <summary>A Windows console that accepts VT processing on Windows 10 1703 (build 15063) or later.</summary>
    bool WindowsConsoleTrueColor(out LocalizedText detail);

    /// <summary>Whether the terminfo entry for <paramref name="term"/> has the RGB or Tc capability; null when it cannot be read.</summary>
    bool? TerminfoDirectColor(string term, out LocalizedText detail);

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
        LocalizedText? problem = null;
        // 1. An explicit choice wins, as no-color.org advises; an unknown value is reported and the ladder goes on.
        if (colorsOption is not null)
        {
            if (ParseChoice(colorsOption) is { } chosen) return new(chosen, 1, TerminalText.Code("--colors=" + ColorDepthDetection.Name(chosen)));
            problem = TerminalMsg.ColorSettingIgnoredText(Setting("--colors", colorsOption));
        }
        if (env("FILECAT_COLORS") is { Length: > 0 } variable)
        {
            if (ParseChoice(variable) is { } chosen)
                return new(chosen, 1, TerminalText.Code("FILECAT_COLORS=" + ColorDepthDetection.Name(chosen)), Problem: problem);
            problem ??= TerminalMsg.ColorSettingIgnoredText(Setting("FILECAT_COLORS", variable));
        }
        // 2. NO_COLOR set (non-empty): monochrome.
        if (Has(env, "NO_COLOR")) return new(TerminalColorDepth.Monochrome, 2, TerminalText.Code("NO_COLOR"), Problem: problem);
        // 3. FORCE_COLOR and CLICOLOR_FORCE are noted: every later step gives at least 16 colors anyway.
        string? force = ForceVariables.FirstOrDefault(name => ForceSet(env(name)));
        bool multiplexed = InsideMultiplexer(env);
        string term = env("TERM") ?? "";
        // 4. COLORTERM, unless inherited into tmux or GNU screen.
        if (!multiplexed && env("COLORTERM") is "truecolor" or "24bit")
            return new(TerminalColorDepth.TrueColor, 4, Setting("COLORTERM", env("COLORTERM")!), force, Problem: problem);
        // 5. Windows Terminal, outside tmux and GNU screen.
        if (!multiplexed && Has(env, "WT_SESSION"))
            return new(TerminalColorDepth.TrueColor, 5, TerminalText.Code("WT_SESSION"), force, Problem: problem);
        // 6 and 7. A local Windows console that accepts VT processing; over SSH the client's terminal is unknown.
        bool ssh = InsideSsh(env);
        if (windows && !ssh && probes.WindowsConsoleTrueColor(out var console))
            return new(TerminalColorDepth.TrueColor, 7, console, force, Problem: problem);
        // 8. terminfo RGB or Tc (inside tmux: its client features), or a -direct TERM.
        if (term.EndsWith("-direct", StringComparison.Ordinal))
            return new(TerminalColorDepth.TrueColor, 8, Setting("TERM", term), force, Problem: problem);
        if (Has(env, "TMUX") && probes.TmuxClientRgb() == true)
            return new(TerminalColorDepth.TrueColor, 8, TerminalMsg.TmuxListsRgbText, force, Problem: problem);
        if (term.Length > 0 && probes.TerminfoDirectColor(term, out var capability) == true)
            return new(TerminalColorDepth.TrueColor, 8, capability, force, Problem: problem);
        // 10 is asked later (an XTGETTCAP answer may raise these), never inside GNU screen.
        bool ask = !InsideScreen(env);
        // 9. A -256color TERM.
        if (term.EndsWith("-256color", StringComparison.Ordinal))
            return new(TerminalColorDepth.Colors256, 9, Setting("TERM", term), force, ask, problem);
        // 11. Otherwise 16 colors.
        var signal = ssh ? TerminalMsg.SshSessionNoOtherSignalText
            : term.Length > 0 ? TerminalMsg.SettingNoOtherSignalText(Setting("TERM", term)) : TerminalMsg.NoSignalText;
        return new(TerminalColorDepth.Colors16, 11, signal, force, ask, problem);
    }

    [Technical]
    private static readonly string[] ForceVariables = ["FORCE_COLOR", "CLICOLOR_FORCE"];

    /// <summary>An option or a variable with the value it has.</summary>
    private static LocalizedText Setting([Technical] string name, string value) => TerminalEvidence.OutsideText(name + "=" + value);

    private static bool Has(Func<string, string?> env, [Technical] string name) => !string.IsNullOrEmpty(env(name));
}

/// <summary>The real console, terminfo database and tmux server.</summary>
internal sealed class SystemColorDepthProbes : IColorDepthProbes
{
    internal static readonly SystemColorDepthProbes Instance = new();

    [Technical]
    private const string Tmux = "tmux";

    public bool WindowsConsoleTrueColor(out LocalizedText detail)
    {
        int build = Environment.OSVersion.Version.Build;
        if (!OperatingSystem.IsWindows() || !WindowsConsole.AcceptsVirtualTerminal())
        {
            detail = TerminalMsg.ConsoleWithoutVtProcessingText;
            return false;
        }
        if (build < ColorDepthDetector.WindowsTrueColorBuild)
        {
            detail = TerminalMsg.ConsoleBuildTooOldText(build, ColorDepthDetector.WindowsTrueColorBuild);
            return false;
        }
        detail = TerminalMsg.ConsoleWithVtProcessingText(build);
        return true;
    }

    public bool? TerminfoDirectColor(string term, out LocalizedText detail)
    {
        var entry = Terminfo.Find(term, Environment.GetEnvironmentVariable);
        if (entry is null)
        {
            detail = TerminalMsg.NoTerminfoEntryText(TerminalEvidence.OutsideText(term));
            return null;
        }
        string? capability = DirectColorCapabilities.FirstOrDefault(entry.Has);
        var name = TerminalEvidence.OutsideText(term);
        detail = capability is null ? TerminalMsg.TerminfoWithoutRgbOrTcText(name) : TerminalMsg.TerminfoHasCapabilityText(capability, name);
        return capability is not null;
    }

    /// <summary>What terminfo calls 24-bit color: the first that an entry has.</summary>
    [Technical]
    private static readonly string[] DirectColorCapabilities = ["RGB", "Tc"];

    public bool? TmuxClientRgb()
    {
        if (OperatingSystem.IsWindows() || TerminalHandoff.Resolve(Tmux, out _) is not { } tmux) return null;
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
