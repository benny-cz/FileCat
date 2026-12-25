// l10n-file: technical (the localization runtime itself: these texts go to the log and stay English)
using System.Globalization;
using System.Runtime.Versioning;
using FileCat.Core.State;

namespace FileCat.Core.Localization;

// The language of the process: chosen before the first text, and fixed when the person's settings are known.
public static partial class Loc
{
    private static readonly Lock Starting = KeptSystemError.NewLock();
    private static LanguageInputs s_inputs;
    private static LanguageDecision? s_decision;
    private static bool s_isFrozen, s_hasSystemFormats;
    private static RegionalFormat? s_systemFormats;
    private static string? s_askedOfWindows;
    private static CultureInfo? s_systemUICulture;

    /// <summary>
    /// The language of the process and why it is that one, as <see cref="Start"/> and then <see cref="OpenProfile"/> have
    /// decided. It is English before them, and in a test host.
    /// </summary>
    public static LanguageDecision Decision => ActiveScope?.Decision ?? s_decision ?? LanguageDecision.NotStarted;

    /// <summary>
    /// The language that .NET took from the system, before FileCat has set its own. A person's own labels of commands are
    /// looked up by it.
    /// </summary>
    public static CultureInfo SystemUICulture => s_systemUICulture ?? CultureInfo.CurrentUICulture;

    /// <summary>
    /// Chooses the language. Every program calls it before it words anything, with the ID that
    /// <see cref="LanguageArguments.Take"/> has found. It never throws, and a second call changes nothing.
    /// </summary>
    /// <param name="catalogs">The texts of all the program's components, so that a stored reference to one can be read.</param>
    public static LanguageDecision Start(string? argumentLanguage, StartKind kind, params ReadOnlySpan<MessageTable> catalogs) =>
        Start(argumentLanguage, kind, LanguageRegistry.All, SystemLanguages.Read, catalogs);

    /// <summary>The same with a registry and a system's list that are given, for the child process of a test.</summary>
    internal static LanguageDecision Start(string? argumentLanguage, StartKind kind, IReadOnlyList<UiLanguage> languages,
        Func<IReadOnlyList<string>> systemLanguages, ReadOnlySpan<MessageTable> catalogs)
    {
        AddCatalogs(catalogs);
        lock (Starting)
        {
            if (s_decision is not null) return s_decision;
            var inputs = InputsOf(argumentLanguage, kind, languages, systemLanguages);
            var decision = LanguageSelection.Decide(inputs);
            if (TestHost) return decision;
            s_inputs = inputs;
            s_hasSystemFormats = kind != StartKind.Worker;
            if (kind == StartKind.Terminal) KeyNames.DefaultUse = KeyNameUse.Terminal;
            Apply(decision);
            if (kind == StartKind.Worker) Fix(decision);
            return decision;
        }
    }

    /// <summary>
    /// Chooses again, now with the choice that the person's settings hold, and fixes the language. A front end calls it once,
    /// before its first window, frame or dialog.
    /// </summary>
    /// <param name="settingsDirectory">The folder of the settings, or null for a process that reads none.</param>
    /// <param name="canShow">Whether the front end can show a language; null when it can show every one.</param>
    /// <exception cref="InvalidOperationException">The process has not started, or its language is fixed already.</exception>
    public static LanguageDecision OpenProfile(string? settingsDirectory, Func<UiLanguage, bool>? canShow = null)
    {
        lock (Starting)
        {
            if (!TestHost) RequireUnfixed();
            var inputs = TestHost ? InputsOf(null, StartKind.Application, LanguageRegistry.All, SystemLanguages.Read) : s_inputs;
            var stored = settingsDirectory is null || inputs.ElevatedOrRoot ? null : LanguageChoiceFile.Read(settingsDirectory);
            var decision = LanguageSelection.Decide(inputs with { Stored = stored, CanShow = canShow });
            if (TestHost) return decision;
            Apply(decision);
            Fix(decision);
            return decision;
        }
    }

    /// <summary>Fixes the language of a process that has no settings.</summary>
    /// <exception cref="InvalidOperationException">The process has not started, or its language is fixed already.</exception>
    public static void Freeze()
    {
        if (TestHost) return;
        lock (Starting)
        {
            RequireUnfixed();
            Fix(s_decision!);
        }
    }

    /// <summary>
    /// The language that FileCat would run in if it were started now with this stored choice, "System" or an ID. The system is
    /// asked again; an argument or a variable that decides this run does not count, and nothing changes.
    /// </summary>
    /// <param name="canShow">Whether the front end can show a language; null when it can show every one.</param>
    public static UiLanguage Resolve(string choice, Func<UiLanguage, bool>? canShow = null) =>
        Resolve(choice, canShow, SystemLanguages.Read(), LanguageRegistry.All);

    /// <summary>The same with a system's list and a registry that are given.</summary>
    internal static UiLanguage Resolve(string choice, Func<UiLanguage, bool>? canShow, IReadOnlyList<string> systemLanguages, IReadOnlyList<UiLanguage> registry)
    {
        // Which offers have been answered does not matter: "System" uses no preview language, before its offer or after it.
        var inputs = InputsOf(null, StartKind.Application, registry, () => systemLanguages) with
        {
            EnvironmentValue = null, Stored = LanguageChoice.Default with { Language = choice }, CanShow = canShow,
        };
        return LanguageSelection.Decide(inputs).Language;
    }

    /// <summary>Texts are written alike from now on, so a rendered one can be kept.</summary>
    internal static bool IsFixed => Volatile.Read(ref s_isFrozen) && ActiveScope is null;

    /// <summary>
    /// The numbers and dates of a process that no override changes. A test host follows the culture, which tests set. A program
    /// that speaks to people has those of the system, read at the first use; a worker has the invariant ones.
    /// </summary>
    internal static RegionalFormat ProcessRegional =>
        TestHost ? RegionalFormat.Of(CultureInfo.CurrentCulture)
        : s_hasSystemFormats ? s_systemFormats ??= RegionalFormat.Detect(Environment.GetEnvironmentVariable, CultureInfo.CurrentCulture, unix: Host == HostSystem.Linux)
        : RegionalFormat.Invariant;

    private static LanguageInputs InputsOf(string? argument, StartKind kind, IReadOnlyList<UiLanguage> languages, Func<IReadOnlyList<string>> systemLanguages)
    {
        // A worker may run where asking for anything else is refused.
        bool isElevated = kind != StartKind.Worker && ProcessAuthority.IsElevatedOrRoot, asksFurther = kind != StartKind.Worker && !isElevated;
        return new LanguageInputs(argument, asksFurther ? Environment.GetEnvironmentVariable(LanguageSelection.EnvironmentVariable) : null, null,
            asksFurther ? systemLanguages() : [], isElevated, kind, languages,
            kind == StartKind.Terminal ? FrontEnd.Terminal : FrontEnd.Desktop, null);
    }

    private static void RequireUnfixed()
    {
        if (s_decision is null) throw new InvalidOperationException("Loc.Start has not run in this process.");
        if (s_isFrozen) throw new InvalidOperationException("The language of this process is fixed already.");
    }

    private static void Apply(LanguageDecision decision)
    {
        bool isNew = s_decision?.Language != decision.Language;
        s_decision = decision;
        s_process = new Rendering(decision.Language, null, Process.Isolates, Process.KeyNames);
        if (isNew && s_inputs.Kind != StartKind.Worker && !IsGlobalizationInvariant())
        {
            s_systemUICulture ??= CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture =
                (decision.Language.State == LanguageState.Test ? LanguageRegistry.English : decision.Language).Culture;
        }
        if (OperatingSystem.IsWindows()) AskWindows(decision);
    }

    private static void Fix(LanguageDecision decision)
    {
        foreach (string line in decision.Diagnostics) ProcessLines.Add(line);
        Volatile.Write(ref s_isFrozen, true);
    }

    /// <summary>
    /// Windows' own texts in this process, for example those of an error, follow a language that somebody has chosen or that
    /// fits the system's list. When FileCat falls back to English, they stay in the person's language.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void AskWindows(LanguageDecision decision)
    {
        string? tag = decision.IsFallback ? null : decision.MatchedSystemTag ?? decision.Language.WindowsName;
        if (tag == s_askedOfWindows) return;
        SystemLanguages.SetForProcess(tag);
        s_askedOfWindows = tag;
    }

    /// <summary>
    /// The runtime has no cultures, and making one can throw. This is the order in which .NET itself looks, and it makes no
    /// culture either.
    /// </summary>
    private static bool IsGlobalizationInvariant()
    {
        string? variable = Environment.GetEnvironmentVariable("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT");
        if (variable == "1" || string.Equals(variable, "true", StringComparison.OrdinalIgnoreCase)) return true;
        if (variable == "0" || string.Equals(variable, "false", StringComparison.OrdinalIgnoreCase)) return false;
        return AppContext.TryGetSwitch("System.Globalization.Invariant", out bool isInvariant) && isInvariant;
    }
}
