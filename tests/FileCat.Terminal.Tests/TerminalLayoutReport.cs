using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using FileCat.Core.Localization;
using FileCat.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>One of FileCat's messages on a page at one size of the terminal, and what the page shows of it.</summary>
/// <param name="Message">The message's ID with its selector member; <see cref="TerminalLayoutReport.Rendered"/> for a text that came as a string.</param>
/// <param name="Occurrence">Counts the records of one message in one frame, from 1.</param>
/// <param name="Row">The row of the frame on which it begins.</param>
/// <param name="Rule">The rule of UI_AND_PLATFORMS.md §5.10 for a text of its kind.</param>
internal sealed record TerminalLayoutRecord(string Scenario, string Size, string Message, int Occurrence, int Row, string Rule)
{
    public required string Text { get; init; }

    /// <summary>What the rows show on which it stands.</summary>
    public required string Shown { get; init; }

    public bool Cut { get; init; }

    /// <summary>A mark says that a part is missing.</summary>
    public bool CutMark { get; init; }

    /// <summary>Which of the message's widths the page took, from 0.</summary>
    public int Step { get; init; }

    public int Steps { get; init; } = 1;

    /// <summary>How many rows a wrapped text took.</summary>
    public int Rows { get; init; } = 1;

    /// <summary>A row of keys still names the way out.</summary>
    public bool KeptRequired { get; init; } = true;

    internal (string, string, string, int) Key => (Scenario, Size, Message, Occurrence);
}

/// <summary>
/// What the pages of filecat-tui show of FileCat's texts in one language
/// (<c>docs/design/localization/UI_AND_PLATFORMS.md</c> §5.10): which text is cut, which width of a row was taken, over how many
/// rows a sentence runs. Compared with the English run it says what a translation loses.
/// </summary>
internal sealed record TerminalLayoutReport(string Language, IReadOnlyList<TerminalLayoutRecord> Records)
{
    /// <summary>The kind of page that each frame shows, by its scenario and size.</summary>
    internal IReadOnlyDictionary<(string Scenario, string Size), TerminalLayoutPage> Pages { get; init; } = new Dictionary<(string, string), TerminalLayoutPage>();

    internal const string FileName = "terminal-layout.json";
    internal const string KeyRow = "T-L1", ReadBeforeActing = "T-L4", OneRow = "T-L5";

    /// <summary>Stands for the ID of a text that reached the frame as a string.</summary>
    internal const string Rendered = "(rendered)";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly Dictionary<string, Dictionary<int, string>> s_names = [];

    internal static TerminalLayoutReport Of(TerminalScenarioRun run)
    {
        using var language = Loc.UseForTest(run.Language);
        return new TerminalLayoutReport(run.Language, [.. run.Frames.SelectMany(shown => Of(shown.Scenario, shown.Frame))])
        {
            Pages = run.Frames.ToDictionary(shown => (shown.Scenario, SizeOf(shown.Frame)), shown => new TerminalLayoutPage(shown.Frame.Page, SaysMore(shown.Frame))),
        };
    }

    /// <summary>One record a line, and one page, so that two reports can be compared as texts too.</summary>
    internal void Write(string file) => File.WriteAllText(file, $"{{ \"version\": 1, \"language\": \"{Language}\",\n  \"records\": [\n    " +
        string.Join(",\n    ", Records.Select(record => JsonSerializer.Serialize(record, Json))) + "\n  ],\n  \"pages\": [\n    " +
        string.Join(",\n    ", Pages.Select(shown => JsonSerializer.Serialize(new { shown.Key.Scenario, shown.Key.Size, shown.Value.Page, shown.Value.SaysMore }, Json))) + "\n  ] }\n");

    /// <summary>The messages of one frame, in the order in which the page drew them.</summary>
    internal static IEnumerable<TerminalLayoutRecord> Of(string scenario, TerminalScenarioFrame frame)
    {
        string size = SizeOf(frame);
        bool saysMore = SaysMore(frame);
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var rows in Placed(frame.Texts))
        {
            var first = rows[0];
            string shown = string.Join('\n', rows.Select(row => row.Shown));
            bool isWrapped = first.Wrapped.Count > 0, isWhole = !isWrapped || rows.Count == first.Wrapped.Count;
            // A row of keys that is too wide drops items by its own rule. It is cut only when it loses the way out. A page that moves
            // says that more of its text follows, so the lines that it has no row for now are not lost.
            var cut = rows.Any(row => row.Cut == TextCut.Unmarked) ? TextCut.Unmarked
                : rows.Any(row => row.Cut == TextCut.Marked || row.LosesTheWayOut) ? TextCut.Marked : isWhole || saysMore ? TextCut.None : TextCut.Unmarked;
            foreach (var message in first.Sources.SelectMany(MessagesIn))
            {
                var (id, info) = Named(message);
                string text = TerminalText.Shown(message);
                bool isCut = cut != TextCut.None && !Contains(shown, text) && !Contains(shown, message.ToString());
                yield return new TerminalLayoutRecord(scenario, size, id, occurrences[id] = occurrences.GetValueOrDefault(id) + 1, first.Row,
                    first.IsListRow && RuleOf(info) == ReadBeforeActing ? OneRow : RuleOf(info))
                {
                    Text = text, Shown = shown, Cut = isCut, CutMark = isCut && cut == TextCut.Marked,
                    Step = (message.Content as MessageContent)?.Step ?? 0, Steps = info?.Steps ?? 1, Rows = rows.Count, KeptRequired = !rows.Any(row => row.LosesTheWayOut),
                };
            }
        }
    }

    private static string SizeOf(TerminalScenarioFrame frame) => $"{frame.Width}x{frame.Height}";

    /// <summary>
    /// Whether the page says that it shows a part: with the marks at its right edge, or with a text such as "Lines 1-18/40", whose
    /// values are called so.
    /// </summary>
    private static bool SaysMore(TerminalScenarioFrame frame) => frame.Texts.Any(text => text.Text is "▲" or "▼" || text.Text == TerminalGlyphs.MoreBothWays ||
        text.Sources.SelectMany(MessagesIn).Any(message => Named(message).Info is { } info &&
            info.Placeholders.Any(value => value.Name == "first") && info.Placeholders.Any(value => value.Name == "last")));

    /// <summary>The texts as they were put, the lines of a wrapped one together.</summary>
    private static List<List<TerminalPutRecord>> Placed(IEnumerable<TerminalPutRecord> texts)
    {
        var placed = new List<List<TerminalPutRecord>>();
        foreach (var text in texts.Where(text => text.IsLocalizedText))
        {
            // The lines of one text follow each other, though another text may stand beside them.
            var before = text.Wrapped.Index == 0 ? null : placed.FindLast(rows => rows[0].Wrapped.Count == text.Wrapped.Count &&
                ReferenceEquals(rows[0].Sources[0], text.Sources[0]) && rows[^1].Wrapped.Index < text.Wrapped.Index);
            if (before is null) placed.Add([text]);
            else before.Add(text);
        }
        return placed;
    }

    /// <summary>
    /// The messages of a text, each before the ones that are values of it. What only joins texts has no words, so its parts count
    /// alone.
    /// </summary>
    internal static IEnumerable<LocalizedText> MessagesIn(LocalizedText text)
    {
        switch (text.Content)
        {
            case MessageContent message:
                bool isJoint = message.Table.Component == "FileCat.Core" && NameOf(message).StartsWith("Core.Lists.", StringComparison.Ordinal);
                IEnumerable<LocalizedText> inner = message.Args.Where(value => !value.IsNone).Select(value => value.Message).OfType<LocalizedText>().SelectMany(MessagesIn);
                return isJoint ? inner : inner.Prepend(text);
            case ValueContent { Value.Message: { } value }: return MessagesIn(value);
            case FirstSentence: return [text];
            case RenderedContent { Text.Length: > 0 } or StoredContent: return [text];
            default: return [];
        }
    }

    private static (string Id, MessageInfo? Info) Named(LocalizedText text)
    {
        if ((text.Content is FirstSentence sentence ? sentence.Text : text).Content is not MessageContent message) return (Rendered, null);
        string name = NameOf(message);
        if (!name.Contains('.')) return (name, null); // a catalog that a test has made
        var info = CatalogForTests.Find(name);
        return (name + info.VariantKeys[message.Variant], info);
    }

    /// <summary>The ID that the generated index of the message's component gives its position.</summary>
    private static string NameOf(MessageContent message)
    {
        string component = message.Table.Component;
        lock (s_names)
        {
            if (!s_names.TryGetValue(component, out var names))
            {
                var index = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(component + ".Messages.MessageIndex")).FirstOrDefault(type => type is not null);
                string prefix = component["FileCat.".Length..] + ".";
                s_names[component] = names = index?.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Where(field => field.IsLiteral && field.FieldType == typeof(int))
                    .ToDictionary(field => (int)field.GetRawConstantValue()!, field => prefix + field.Name[..field.Name.IndexOf('_')] + "." + field.Name[(field.Name.IndexOf('_') + 1)..]) ?? [];
            }
            return names.GetValueOrDefault(message.Message) ?? $"{component}#{message.Message}".Replace('.', '-');
        }
    }

    internal static string RuleOf(MessageInfo? message) => message switch
    {
        { Role: "hint" } => KeyRow,
        { Safety: true } or { Role: "question" or "dialogBody" } => ReadBeforeActing,
        _ => OneRow,
    };

    /// <summary>Whether rows show a text whole. A line break may stand for a space, or between two characters of a script without spaces.</summary>
    private static bool Contains(string rows, string text) => Solid(rows).Contains(Solid(text), StringComparison.Ordinal);

    private static string Solid(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
}

/// <summary>One frame of a report: what kind of page it shows, and whether that says that it has more than it shows.</summary>
internal sealed record TerminalLayoutPage(string Page, bool SaysMore);

/// <summary>
/// Two layout reports side by side: the English one and another language's. A text is a finding where a rule of
/// UI_AND_PLATFORMS.md §5.10 says so.
/// </summary>
internal sealed class TerminalLayoutComparison
{
    /// <summary>What the rules about texts that a person reads before acting look at.</summary>
    private static readonly string[] ReadingSizes = ["80x24", "120x40"];

    internal TerminalLayoutComparison(TerminalLayoutReport english, TerminalLayoutReport other)
    {
        var twins = english.Records.ToDictionary(record => record.Key);
        OtherPages = [.. english.Pages.Keys.Union(other.Pages.Keys).Where(frame => english.Pages.GetValueOrDefault(frame)?.Page != other.Pages.GetValueOrDefault(frame)?.Page)
            .Select(frame => $"{frame.Scenario} {frame.Size}: {english.Pages.GetValueOrDefault(frame)?.Page ?? "nothing"}, {other.Pages.GetValueOrDefault(frame)?.Page ?? "nothing"}")];
        var matched = other.Records.Select(record => record.Key).ToHashSet();
        List<TerminalLayoutRecord> alone = [.. english.Records.Where(record => !matched.Contains(record.Key))];
        Unmatched = [.. alone.Where(record => record.Rule == TerminalLayoutReport.ReadBeforeActing && ReadingSizes.Contains(record.Size) &&
            other.Pages.GetValueOrDefault((record.Scenario, record.Size)) is not { SaysMore: true })];
        LeftOut = alone.Count - Unmatched.Count;
        LostWaysOut = [.. other.Records.Where(record => record is { Rule: TerminalLayoutReport.KeyRow, KeptRequired: false })];
        CutBeforeActing = [.. other.Records.Where(record => record is { Rule: TerminalLayoutReport.ReadBeforeActing, Cut: true } && ReadingSizes.Contains(record.Size) &&
            twins.TryGetValue(record.Key, out var twin) && !twin.Cut)];
        CutWithoutMark = [.. other.Records.Where(record => record is { Cut: true, CutMark: false } && !(twins.TryGetValue(record.Key, out var twin) && twin is { Cut: true, CutMark: false }))];
        CutOneRow = other.Records.Count(record => record is { Rule: TerminalLayoutReport.OneRow, Cut: true } && twins.TryGetValue(record.Key, out var twin) && !twin.Cut);
    }

    /// <summary>Frames that show another kind of page than the English run: the two did not go the same way.</summary>
    internal IReadOnlyList<string> OtherPages { get; }

    /// <summary>
    /// Texts that a person has to read before acting, which English shows and the other language does not have on its page at all.
    /// A page that says it has more shows them after a key.
    /// </summary>
    internal IReadOnlyList<TerminalLayoutRecord> Unmatched { get; }

    /// <summary>
    /// How many other texts only the English run has. A page takes a shorter text, leaves a key out or shows fewer rows of a list
    /// where the width asks for it, as the English pages do between their own sizes: a number for the evidence, not a finding.
    /// </summary>
    internal int LeftOut { get; }

    /// <summary>Rows of keys that lost the way out (rule T-L1).</summary>
    internal IReadOnlyList<TerminalLayoutRecord> LostWaysOut { get; }

    /// <summary>Texts that a person has to read before acting and that are cut where English shows them whole (rule T-L4).</summary>
    internal IReadOnlyList<TerminalLayoutRecord> CutBeforeActing { get; }

    /// <summary>Texts whose cut nothing shows, where the English run has none.</summary>
    internal IReadOnlyList<TerminalLayoutRecord> CutWithoutMark { get; }

    /// <summary>How many texts of one row are cut where English shows them whole: a number for the evidence, not a finding (rule T-L5).</summary>
    internal int CutOneRow { get; }

    internal static string Lines(IEnumerable<TerminalLayoutRecord> records) => string.Join('\n', records.Take(60)
        .Select(record => $"{record.Scenario} {record.Size} row {record.Row}: {record.Message}: {ShownTexts.Escaped(record.Text)}  shows  {ShownTexts.Escaped(record.Shown)}"));
}
