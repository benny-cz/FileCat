using FileCat.Themes;

namespace FileCat.Terminal;

/// <summary>
/// The process's look: what the command line, the environment and the theme file chose at start, and each answer that
/// arrives later (the terminal's OSC 11 background, the OS's appearance for System, the picker). Every change builds a new
/// <see cref="TerminalLook.Current"/> and raises <see cref="Changed"/>, on which the screen repaints in full. FileCat's own
/// terminal queries are sent once per process and their answers reused after a handoff, a restart or a resume (spec §3.9).
/// </summary>
internal static class TerminalLookHost
{
    private static readonly object Gate = new();
    private static bool _started;

    /// <summary><c>--colors</c> and <c>--theme</c> as given on the command line, or null.</summary>
    internal static string? ColorsOption { get; set; }
    internal static string? ThemeOption { get; set; }

    internal static ColorDepthDetection Depth { get; private set; } = new(TerminalColorDepth.Colors16, 11, "no signal");
    internal static LookInputs Inputs { get; private set; } = new();
    internal static string? ThemeFilePath { get; private set; }
    internal static TerminalThemeState ThemeFile { get; private set; } = new();
    internal static string? ThemeFileProblem { get; private set; }

    /// <summary>Whether FileCat asked the terminal for its background (OSC 11) in this process.</summary>
    internal static bool BackgroundAsked { get; set; }

    /// <summary>Raised after <see cref="TerminalLook.Current"/> changed.</summary>
    internal static event Action? Changed;

    /// <summary>
    /// Removes <c>--theme NAME</c>, <c>--theme=NAME</c>, <c>--colors VALUE</c> and <c>--colors=VALUE</c> from the arguments
    /// and keeps their values; an option without a value stays for the entry's own parser to refuse.
    /// </summary>
    internal static string[] TakeOptions(string[] args)
    {
        var rest = new List<string>(args.Length);
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.StartsWith("--theme=", StringComparison.Ordinal) && arg.Length > 8) ThemeOption = arg[8..];
            else if (arg.StartsWith("--colors=", StringComparison.Ordinal) && arg.Length > 9) ColorsOption = arg[9..];
            else if (arg == "--theme" && i + 1 < args.Length && args[i + 1].Length > 0) ThemeOption = args[++i];
            else if (arg == "--colors" && i + 1 < args.Length && args[i + 1].Length > 0) ColorsOption = args[++i];
            // --charset (M-75) belongs to the screen's text, read here with the look's other options.
            else if (arg.StartsWith("--charset=", StringComparison.Ordinal) && arg.Length > 10) TerminalText.CharsetOption = arg[10..];
            else if (arg == "--charset" && i + 1 < args.Length && args[i + 1].Length > 0) TerminalText.CharsetOption = args[++i];
            else rest.Add(arg);
        }
        return [.. rest];
    }

    /// <summary>Reads the environment, the theme file and the console once per process, and builds the first look.</summary>
    internal static void Start(ITerminalSessionPaths paths)
    {
        lock (Gate)
        {
            if (_started) return;
            _started = true;
        }
        Func<string, string?> env = Environment.GetEnvironmentVariable;
        Depth = ColorDepthDetector.Current(ColorsOption);
        ThemeFilePath = TerminalThemes.PathBeside(paths.KeyOverridesPath);
        ThemeFile = TerminalThemes.Load(ThemeFilePath, out string? problem);
        ThemeFileProblem = problem;
        string? settingsFolder = paths.KeyOverridesPath is { } keys ? Path.GetDirectoryName(keys) : null;
        var choice = paths.ElevatedReadOnly ? ThemeChoice.Ansi :
            TerminalThemes.Choose(ThemeOption, env, ThemeFile, () => TerminalThemes.DesktopTheme(settingsFolder));
        if (TerminalText.CharsetOption is { } charset && TerminalText.CharsetOverride(charset, null) is null)
            try { Console.Error.WriteLine("filecat-tui: --charset takes utf-8 or ascii; " + TerminalText.Evidence(charset) + " is ignored."); }
            catch (IOException) { }
        // An unknown name prints a one-line warning; Key capture lists it too.
        // The warning is raw: escaped once here, as Key capture escapes it where it shows it (core review round 2, #6).
        if (choice.Warning is { } warning)
            try { Console.Error.WriteLine("filecat-tui: " + TerminalText.Evidence(warning)); } catch (IOException) { }
        bool windows = OperatingSystem.IsWindows();
        bool hidden = WindowsConsole.IsHiddenPseudoConsole(env);
        var (tier, tierReason) = TerminalGlyphs.Detect(env, TerminalText.LocaleIsUtf8(), windows, hidden);
        TerminalGlyphs.Tier = tier;
        TerminalGlyphs.LinuxConsole = env("TERM") == "linux";
        // Right-to-left names: put in order by FileCat where the terminal draws cells in order, escaped where it may reorder
        // them itself (M-66); Key capture names the choice and why.
        var (rightToLeft, rightToLeftReason) = TerminalModes.DetectRightToLeft(env);
        TerminalText.RightToLeft = rightToLeft;
        // The ASCII tier maps every drawn symbol to ASCII, so names must be escaped first, as in a non-UTF-8 locale.
        if (tier == GlyphTier.Ascii) TerminalText.AsciiOnly = true;
        bool multiplexed = ColorDepthDetector.InsideMultiplexer(env);
        bool windowsTerminal = !multiplexed && !string.IsNullOrEmpty(env("WT_SESSION")) || hidden;
        // The first guess at the background: COLORFGBG, else dark; the OSC 11 answer replaces it (spec §3.6). A local console's
        // own color table is a measurement of the colors the person sees.
        var background = BackgroundSource.Default;
        bool light = false;
        if (LightBackground(env("COLORFGBG")) is { } fgbg)
        {
            light = fgbg;
            background = BackgroundSource.ColorFgBg;
        }
        TerminalPalette? measured = null;
        if (Depth.Depth != TerminalColorDepth.Monochrome && WindowsConsole.IsLocalConhost(env) && WindowsConsole.ReadColorTable() is { } table)
        {
            measured = new TerminalPalette("the console's color table", Rgb.FromPacked(table.Background), Rgb.FromPacked(table.Foreground),
                table.Ansi.Select(color => (Rgb?)Rgb.FromPacked(color)).ToArray());
            light = measured.IsLight;
            background = BackgroundSource.ConsoleTable;
        }
        var ls = paths.ElevatedReadOnly || ThemeFile.LsColors.Equals("off", StringComparison.OrdinalIgnoreCase) || Depth.Depth == TerminalColorDepth.Monochrome
            ? null : LsColors.FromEnvironment(env, OperatingSystem.IsMacOS());
        Rebuild(new LookInputs
        {
            Theme = choice,
            Depth = Depth,
            Light = light,
            Background = background,
            Measured = measured,
            WindowsTerminal = windowsTerminal,
            LsColors = ls,
            Tier = tier,
            TierReason = tierReason,
            RightToLeft = (rightToLeft == RightToLeftNames.Reorder ? "put in order by FileCat" : "escaped") + " (" + rightToLeftReason + ")",
            LocalSession = !ColorDepthDetector.InsideSsh(env),
        });
        // System follows the OS's appearance in a local session, read off the loop with a one-second limit.
        if (choice.IsSystem && Inputs.LocalSession) ReadSystemAppearance();
    }

    private static void ReadSystemAppearance() =>
        _ = Task.Run(async () =>
        {
            if (await SystemAppearanceReader.ReadAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false) is { } appearance)
                Update(inputs => inputs with { System = new SystemAppearance(appearance.HighContrast, appearance.Dark) });
        });

    /// <summary>The terminal answered OSC 11: its background is light or dark. The answer replaces COLORFGBG's guess.</summary>
    internal static void BackgroundAnswered(bool light) =>
        Update(inputs => inputs.Background == BackgroundSource.Osc11 && inputs.Light == light ? inputs
            : inputs with { Light = light, Background = BackgroundSource.Osc11 });

    /// <summary>
    /// The width probe's answer (M-66): the terminal draws East Asian Ambiguous characters in two cells. Names then show them
    /// escaped and other text counts them as two cells, and FileCat's own glyphs take the narrow tier (spec §3.9). The
    /// geometry decides over FILECAT_GLYPHS=full or safe, whose box-drawing and block glyphs are ambiguous too: drawn wide,
    /// a panel divider would cover the next panel's first cell. The screen is drawn again in full either way.
    /// </summary>
    internal static void AmbiguousWideAnswered()
    {
        TerminalText.AmbiguousWide = true;
        if (Inputs.Tier is GlyphTier.Narrow or GlyphTier.Ascii)
        {
            Update(inputs => inputs with { AmbiguousWide = true });
            return;
        }
        string reason = "the terminal draws East Asian Ambiguous characters wide" +
            (Inputs.TierReason.StartsWith("FILECAT_GLYPHS=", StringComparison.Ordinal) ? ", over " + Inputs.TierReason : "");
        TerminalGlyphs.Tier = GlyphTier.Narrow;
        Update(inputs => inputs with { Tier = GlyphTier.Narrow, TierReason = reason, AmbiguousWide = true });
    }

    /// <summary>
    /// The picker chose a theme: it applies at once and is saved to the theme file with followDesktop turned off. Null with
    /// the saved file, or the reason it was not saved.
    /// </summary>
    internal static string? Choose(string id)
    {
        var file = ThemeFile;
        var choice = TerminalThemes.Named(id, file, TerminalThemes.FileName);
        file.Theme = choice.Id;
        file.FollowDesktop = false;
        ThemeFile = file;
        // While --theme or FILECAT_THEME decides, the saved choice waits; the preview still shows it.
        Update(inputs => inputs with { Theme = choice });
        if (choice.IsSystem && Inputs.LocalSession && Inputs.System is null) ReadSystemAppearance();
        return TerminalThemes.Save(ThemeFilePath, file, out string? problem) ? null : problem;
    }

    /// <summary>Shows a theme without saving it (the picker's preview); <see cref="Restore"/> goes back.</summary>
    internal static void Preview(string id) => Update(inputs => inputs with { Theme = TerminalThemes.Named(id, ThemeFile, "the picker's preview") });

    internal static void Restore(ThemeChoice choice) => Update(inputs => inputs with { Theme = choice });

    /// <summary>What decides the theme over the theme file: --theme or FILECAT_THEME, or null when the file does.</summary>
    internal static string? Override =>
        ThemeOption is not null ? "--theme" : !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FILECAT_THEME")) ? "FILECAT_THEME" : null;

    internal static void Update(Func<LookInputs, LookInputs> change)
    {
        lock (Gate)
        {
            var next = change(Inputs);
            if (ReferenceEquals(next, Inputs)) return;
            Rebuild(next);
        }
        Changed?.Invoke();
    }

    private static void Rebuild(LookInputs inputs)
    {
        Inputs = inputs;
        TerminalLook.Current = TerminalLook.Build(inputs);
    }

    /// <summary>
    /// COLORFGBG ("15;0", "0;default;15") names the terminal's background color last: 7 (white) or 15 (bright white) is light,
    /// 0-6 and 8 dark; anything else says nothing.
    /// </summary>
    internal static bool? LightBackground(string? colorFgBg)
    {
        if (colorFgBg?.Split(';') is not { Length: >= 2 } parts) return null;
        return parts[^1].Trim() switch
        {
            "7" or "15" => true,
            "0" or "1" or "2" or "3" or "4" or "5" or "6" or "8" => false,
            _ => null,
        };
    }

    /// <summary>For tests: forget the process's start so a test can start again with its own environment.</summary>
    internal static void ResetForTests(LookInputs? inputs = null, TerminalThemeState? themeFile = null)
    {
        lock (Gate)
        {
            _started = false;
            BackgroundAsked = false;
            ThemeOption = ColorsOption = null;
            ThemeFile = themeFile ?? new TerminalThemeState();
            Rebuild(inputs ?? new LookInputs());
        }
    }
}
