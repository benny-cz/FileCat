// l10n-file: technical (the localization runtime itself: these texts go to the log and stay English)
using System.Diagnostics;

namespace FileCat.Core.Localization;

/// <summary>
/// FileCat's own texts in the language of its interface. The generated accessors call <see cref="Text"/> and
/// <see cref="Format"/>; neither throws, and neither returns a message's ID.
/// </summary>
public static partial class Loc
{
    private static readonly DiagnosticLines ProcessLines = new();
    private static readonly Lock Adding = KeptSystemError.NewLock();
    private static MessageTable[] s_tables = [];
    private static int s_openScopes;
    private static Rendering? s_process;

    /// <summary>The language that texts are in.</summary>
    public static UiLanguage Language => Current.Language;

    /// <summary>The numbers and dates of the operating system, which do not depend on the language.</summary>
    public static RegionalFormat Regional => Current.Formats;

    public static bool IsRightToLeft => Language.IsRightToLeft;

    /// <summary>
    /// Texts hold isolates, which keep a value from changing the order of the words around it. Only the desktop application
    /// switches them on, and it takes them out of what leaves its windows.
    /// </summary>
    public static bool IsolationEnabled
    {
        get => Current.Isolates;
        set => SetProcess(isolates: value);
    }

    /// <summary>The key map of the front end; null until it has one, and in a process that has none.</summary>
    public static ICommandKeySource? CommandKeys { get; set; }

    /// <summary>The system that this process runs on.</summary>
    public static HostSystem Host =>
        OperatingSystem.IsWindows() ? HostSystem.Windows : OperatingSystem.IsMacOS() ? HostSystem.MacOS : HostSystem.Linux;

    /// <summary>The process runs tests, which call the entry points many times.</summary>
    public static bool TestHost { get; set; }

    /// <summary>What went wrong with the texts since the start, until <see cref="FlushDiagnostics"/> has taken it.</summary>
    public static IReadOnlyList<string> PendingDiagnostics => Lines.Pending;

    /// <summary>Writes the pending lines, and every later one at once. An entry point calls it when its log is open.</summary>
    public static void FlushDiagnostics(Action<string> write) => Lines.Flush(write);

    /// <summary>The text of a message without placeholders.</summary>
    public static string Text(MessageTable table, int message) => table.Format(Current, message, 0, 0, false, 0, []);

    /// <summary>The text of a message with its values.</summary>
    /// <param name="variant">The position of the selector's member, or 0.</param>
    /// <param name="count">The number that chooses the plural form, when <paramref name="plural"/> is true.</param>
    /// <param name="args">One value per entry of the message's <c>args</c>, in their order.</param>
    public static string Format(MessageTable table, int message, int variant, long count, bool plural, params ReadOnlySpan<MessageArg> args) =>
        table.Format(Current, message, variant, count, plural, 0, args);

    /// <summary>The same as a text that is rendered later: for a log in English, for a record or for another width.</summary>
    /// <param name="step">The position of the text among those that the message has for narrower places, or 0.</param>
    public static LocalizedText Defer(MessageTable table, int message, int variant, long count, bool plural, int step, params ReadOnlySpan<MessageArg> args)
    {
        var kept = new MessageArg[args.Length];
        for (int i = 0; i < kept.Length; i++) kept[i] = args[i];
        return new LocalizedText(new MessageContent(table, message, variant, count, plural, step, kept));
    }

    /// <summary>The words of a text of the role <c>keywords</c>, which has a semicolon between them; none for null.</summary>
    /// <param name="english">In English, whatever the language of the interface is.</param>
    public static IReadOnlyList<string> Keywords(LocalizedText? keywords, bool english = false) =>
        (english ? keywords?.ToEnglish() : keywords?.ToString())?.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];

    /// <summary>What an accessor calls for an enum member that its message has no text for: the first text serves.</summary>
    public static int MissingVariant(MessageTable table, int message)
    {
        if (table.IsFirstWithoutVariant(message)) Report($"l10n-missing-variant {table.DescribeMessage(message)}");
        Debug.Fail($"{table.DescribeMessage(message)} has no text for this member.");
        return 0;
    }

    /// <summary>Texts are in English, with invariant numbers and ISO dates, until the result is disposed: for a document that is kept.</summary>
    public static IDisposable EnglishScope() => new Scope(Rendering.Record, Lines);

    /// <summary>Texts are in another language until the result is disposed: for a question about that language.</summary>
    public static IDisposable LanguageScope(UiLanguage language) => new Scope(Like(language), Lines);

    /// <summary>
    /// Texts are in another language until the result is disposed, for the current asynchronous flow alone. What is not given
    /// stays as it is.
    /// </summary>
    /// <exception cref="ArgumentException">The build does not register the language.</exception>
    public static IDisposable UseForTest(string languageId, bool? isolation = null, KeyNameUse? keyNames = null, RegionalFormat? regional = null) =>
        LanguageRegistry.TryGet(languageId, out var language)
            ? UseForTest(language, isolation, keyNames, regional)
            : throw new ArgumentException($"This build has no language {languageId}. A test language needs a build with -p:FileCatTestLanguages=true.", nameof(languageId));

    /// <summary>The same for a language that a test has read from a registry of its own.</summary>
    internal static IDisposable UseForTest(UiLanguage language, bool? isolation = null, KeyNameUse? keyNames = null, RegionalFormat? regional = null) =>
        new Scope(Like(language, isolation, keyNames, regional), new DiagnosticLines(), LanguageDecision.OfArgument(language));

    /// <summary>
    /// Makes the messages of these components known to the process, as an entry point does, so that a stored reference to one
    /// of them can be read back.
    /// </summary>
    internal static void AddCatalogsForTest(params ReadOnlySpan<MessageTable> catalogs) => AddCatalogs(catalogs);

    private static void AddCatalogs(ReadOnlySpan<MessageTable> catalogs)
    {
        lock (Adding)
            foreach (var catalog in catalogs)
                if (!IsKnown(catalog)) s_tables = [.. s_tables, catalog];

        static bool IsKnown(MessageTable catalog)
        {
            foreach (var table in s_tables)
                if (ReferenceEquals(table, catalog)) return true;
            return false;
        }
    }

    /// <summary>The message that a stored reference names, if one of the process's components has it.</summary>
    /// <param name="id">The ID without a member.</param>
    internal static (MessageTable Table, MessageDescriptor Message)? FindMessage(string id)
    {
        foreach (var table in s_tables)
            if (table.Describe(id) is { } message) return (table, message);
        return null;
    }

    /// <summary>Records a problem with the texts themselves, in English. A check finds these lines by their first word.</summary>
    internal static void Report(string problem) => Lines.Add("Localization: " + problem);

    /// <summary>How texts are written now.</summary>
    internal static Rendering Current => ActiveScope?.Rendering ?? Process;

    /// <summary>Changes what a front end decides for the whole process.</summary>
    internal static void SetProcess(bool? isolates = null, KeyNameUse? keyNames = null) =>
        s_process = new Rendering(Process.Language, Process.Regional, isolates ?? Process.Isolates, keyNames ?? Process.KeyNames);

    // Made at the first use: the registry of languages reports its own problems here.
    private static Rendering Process => s_process ?? FirstProcess();

    private static Rendering FirstProcess()
    {
        using var kept = new KeptSystemError();
        return s_process ??= new Rendering(LanguageRegistry.English, null, isolates: false, KeyNameUse.Display);
    }

    private static Rendering Like(UiLanguage language, bool? isolates = null, KeyNameUse? keyNames = null, RegionalFormat? regional = null)
    {
        var current = Current.IsRecord ? Process : Current;
        return new Rendering(language, regional ?? current.Regional, isolates ?? current.Isolates, keyNames ?? current.KeyNames);
    }

    private static Scope? ActiveScope => Volatile.Read(ref s_openScopes) == 0 ? null : Scope.OfThisFlow.Value;

    private static DiagnosticLines Lines => ActiveScope?.Lines ?? ProcessLines;

    /// <summary>An override for one asynchronous flow. That of a test has lines of its own, so that parallel tests do not mix theirs.</summary>
    private sealed class Scope : IDisposable
    {
        public static readonly AsyncLocal<Scope?> OfThisFlow = new();

        private readonly Scope? _outer = OfThisFlow.Value;
        private bool _isDisposed;

        public Scope(Rendering rendering, DiagnosticLines lines, LanguageDecision? decision = null)
        {
            (Rendering, Lines, Decision) = (rendering, lines, decision ?? _outer?.Decision);
            OfThisFlow.Value = this;
            Interlocked.Increment(ref s_openScopes);
        }

        public Rendering Rendering { get; }
        public DiagnosticLines Lines { get; }

        /// <summary>What a test has overridden, or null: the other scopes change how texts are written and no decision.</summary>
        public LanguageDecision? Decision { get; }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            OfThisFlow.Value = _outer;
            Interlocked.Decrement(ref s_openScopes);
        }
    }

    /// <summary>The lines of a process that has no log yet.</summary>
    private sealed class DiagnosticLines
    {
        private const int Most = 32;
        private readonly Lock _gate = KeptSystemError.NewLock();
        private List<string>? _pending;
        private Action<string>? _write;

        public IReadOnlyList<string> Pending
        {
            get { lock (_gate) return _pending is null ? [] : [.. _pending]; }
        }

        public void Add(string line)
        {
            lock (_gate)
            {
                if (_write is not null) _write(line);
                else if ((_pending ??= []).Count < Most) _pending.Add(line);
            }
        }

        public void Flush(Action<string> write)
        {
            lock (_gate)
            {
                foreach (string line in _pending ?? []) write(line);
                _pending = null;
                _write = write;
            }
        }
    }
}
