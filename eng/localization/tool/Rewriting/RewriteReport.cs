using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>What the rewriter would do with a statement when a person accepts it.</summary>
/// <param name="Refused">Why the compiler or a catalog rule does not take the conversion; null when they do.</param>
internal sealed record Proposal(int Number, ConvertedSite Conversion, string? Refused)
{
    public SitePlan Site => Conversion.Site;
}

/// <summary>
/// The report of a run (<c>CONVERSION_RULES.md</c> §8.3, step 6): Markdown for the person who converts, with one block at its
/// end from which <c>--accept</c> reads the files and the proposals.
/// </summary>
internal static partial class RewriteReport
{
    private const string DataStart = "<!-- filecat-l10n rewrite\n", DataEnd = "\n-->";
    private const string ReviewNote = "Proposed by the rewriter: check the meaning.";
    private const int LongestCode = 1200, ShortNote = 4;

    /// <summary>What a report says about the run that wrote it.</summary>
    /// <param name="Files">The files that were read, with their SHA-256 after the run.</param>
    /// <param name="Proposals">Each has its place as its number, from 1.</param>
    public sealed record Data(IReadOnlyDictionary<string, string> Files, IReadOnlyList<StoredProposal> Proposals);

    /// <summary>The order in which proposals are numbered: those of one rule together, so that a range can name them.</summary>
    public static IEnumerable<SitePlan> Ordered(IEnumerable<SitePlan> sites) =>
        sites.OrderBy(s => RuleOf(s.Doubts[0]), StringComparer.Ordinal).ThenBy(s => s.File.Path, StringComparer.Ordinal).ThenBy(s => s.Node.SpanStart).ThenBy(s => s.Node.Span.End);

    public static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <exception cref="UsageException">The file is no report of this tool.</exception>
    public static Data Read(string report)
    {
        string text = report.ReplaceLineEndings("\n");
        int start = text.LastIndexOf(DataStart, StringComparison.Ordinal), end = text.LastIndexOf(DataEnd, StringComparison.Ordinal);
        if (start < 0 || end < start) throw new UsageException("the file is no report of rewrite, or its end is missing");
        var data = JsonNode.Parse(text[(start + DataStart.Length)..end])!;
        return new Data(data["files"]!.AsObject().ToDictionary(f => f.Key, f => (string)f.Value!, StringComparer.Ordinal), [.. data["proposals"]!.AsArray().Select(p => StoredProposal.Of(p!))]);
    }

    /// <param name="again">What was converted as a person had decided before.</param>
    public static string Write(string title, IReadOnlyDictionary<string, string> files, IReadOnlyList<AcceptedConversion> again, IReadOnlyList<ConvertedSite> converted, IReadOnlyList<Proposal> proposals, IReadOnlyList<SitePlan> byHand,
        Func<string, IEnumerable<string>> testsWith)
    {
        var report = new StringBuilder();
        report.Append(CultureInfo.InvariantCulture, $"# Conversion report: {title}\n\n");
        report.Append(CultureInfo.InvariantCulture, $"{files.Count} files. Converted: {converted.Count} statements with {converted.Sum(c => c.Site.Texts.Count)} texts. ");
        report.Append(CultureInfo.InvariantCulture, $"Proposals: {proposals.Count} statements with {proposals.Sum(p => p.Site.Texts.Count)} texts, {proposals.Count(p => p.Refused is not null)} of them refused by the compiler or a catalog rule. ");
        report.Append(CultureInfo.InvariantCulture, $"By hand: {byHand.Count} statements with {byHand.Sum(s => s.Texts.Count)} texts.\n");

        WriteCounts(report, files.Keys, converted, proposals, byHand);
        WriteProposals(report, proposals);
        WriteByHand(report, byHand);
        var all = converted.Select(c => (c.Site, c.Names, IsProposal: false)).Concat(proposals.Select(p => (p.Site, p.Conversion.Names, IsProposal: true))).ToArray();
        WriteChanges(report, all.Select(a => (a.Site, a.IsProposal)), testsWith);
        WriteKeyWords(report, all.Select(a => a.Site).Concat(byHand));
        WriteMessages(report, all);
        WriteConverted(report, converted);
        if (again.Count > 0)
            report.Append(CultureInfo.InvariantCulture, $"\n## Converted as before\n\n{string.Concat(again.GroupBy(a => a.File).OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"- {f.Key}: {string.Join(", ", f.SelectMany(a => a.Messages).Distinct(StringComparer.Ordinal))}\n"))}");
        report.Append(DataStart).Append(new JsonObject
        {
            ["files"] = new JsonObject(files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => KeyValuePair.Create(f.Key, (JsonNode?)f.Value))),
            ["proposals"] = new JsonArray([.. proposals.Select(Stored)]),
        }.ToJsonString()).Append(DataEnd).Append('\n');
        return report.ToString();

        static JsonNode Stored(Proposal proposal)
        {
            var entry = StoredProposal.Of(proposal.Conversion).ToJson();
            entry["review"] = true;
            entry["note"] = ReviewNote;
            return entry;
        }
    }

    private static void WriteCounts(StringBuilder report, IEnumerable<string> files, IReadOnlyList<ConvertedSite> converted, IReadOnlyList<Proposal> proposals, IReadOnlyList<SitePlan> byHand)
    {
        var (done, open, rest) = (converted.ToLookup(c => c.Site.File.Path), proposals.ToLookup(p => p.Site.File.Path), byHand.ToLookup(s => s.File.Path));
        report.Append("\n| File | Converted | Proposals | By hand |\n|---|--:|--:|--:|\n");
        foreach (string file in files.Order(StringComparer.Ordinal).Where(f => done.Contains(f) || open.Contains(f) || rest.Contains(f)))
            report.Append(CultureInfo.InvariantCulture, $"| {file} | {done[file].Count()} | {open[file].Count()} | {rest[file].Count()} |\n");
    }

    private static void WriteProposals(StringBuilder report, IReadOnlyList<Proposal> proposals)
    {
        report.Append(CultureInfo.InvariantCulture, $"\n## Proposals\n\n{ReviewNote}\n");
        foreach (var rule in proposals.GroupBy(p => RuleOf(p.Site.Doubts[0])))
        {
            report.Append(CultureInfo.InvariantCulture, $"\n### {rule.Key} ({rule.First().Number} to {rule.Last().Number})\n");
            foreach (var proposal in rule)
            {
                report.Append(CultureInfo.InvariantCulture, $"\n**{proposal.Number}.** {proposal.Site.File.Path}:{proposal.Site.Line} — {string.Join("; ", proposal.Site.Doubts)}\n");
                if (proposal.Refused is not null) report.Append(CultureInfo.InvariantCulture, $"**Refused: {proposal.Refused}**\n");
                report.Append(CultureInfo.InvariantCulture, $"```csharp\n{Shown(proposal.Conversion.Before)}\n// →\n{Shown(proposal.Conversion.After)}\n```\n");
                foreach (var (message, name) in proposal.Site.Messages.Zip(proposal.Conversion.Names).DistinctBy(m => m.Second)) report.Append(Line(message, name));
            }
        }
    }

    private static void WriteByHand(StringBuilder report, IReadOnlyList<SitePlan> byHand)
    {
        if (byHand.Count == 0) return;
        report.Append("\n## By hand\n");
        foreach (var rule in byHand.GroupBy(s => RuleOf(s.Problems[0])).OrderBy(r => r.Key, StringComparer.Ordinal))
        {
            report.Append(CultureInfo.InvariantCulture, $"\n### {rule.Key}\n\n");
            foreach (var site in rule) report.Append(CultureInfo.InvariantCulture, $"- {site.File.Path}:{site.Line} ({site.Texts.Count}): {string.Join("; ", site.Problems)}\n");
        }
    }

    /// <summary>The English texts that read otherwise than before (§6), and the tests that hold the old ones.</summary>
    private static void WriteChanges(StringBuilder report, IEnumerable<(SitePlan Site, bool IsProposal)> sites, Func<string, IEnumerable<string>> testsWith)
    {
        var changes = sites.SelectMany(s => s.Site.Texts.SelectMany(t => t.Plan.Changes).Select(c => (s.Site, s.IsProposal, Change: c))).ToArray();
        if (changes.Length == 0) return;
        report.Append("\n## Changed English texts\n\n");
        foreach (var (site, isProposal, change) in changes)
        {
            report.Append(CultureInfo.InvariantCulture, $"- {change.Rules}, {site.File.Path}:{site.Line}{(isProposal ? " (proposal)" : "")}: “{OneLine(change.Before)}” → “{OneLine(change.After)}”\n");
            foreach (string test in site.Texts.SelectMany(t => t.Root.Steps).SelectMany(s => TextShape.PiecesIn(s, site.File.Compilation.GetSemanticModel(site.File.Tree)) ?? [TextShape.Piece(s)])
                         .Select(p => p.Literal).OfType<string>().Where(l => TextShape.IsProse(l)).SelectMany(testsWith).Distinct(StringComparer.Ordinal))
                report.Append(CultureInfo.InvariantCulture, $"  - in the test {test}\n");
        }
    }

    private static void WriteKeyWords(StringBuilder report, IEnumerable<SitePlan> sites)
    {
        var words = sites.SelectMany(s => s.Texts.SelectMany(t => t.Plan.KeyWords).Distinct(StringComparer.Ordinal).Select(w => (Word: w, Place: $"{s.File.Path}:{s.Line}"))).ToArray();
        if (words.Length == 0) return;
        report.Append("\n## Key names that stayed words\n\n");
        foreach (var word in words.GroupBy(w => w.Word).OrderBy(w => w.Key, StringComparer.Ordinal))
            report.Append(CultureInfo.InvariantCulture, $"- {word.Key}: {string.Join(", ", word.Select(w => w.Place))}\n");
    }

    /// <summary>What was converted, by files, with the line that each statement had.</summary>
    private static void WriteConverted(StringBuilder report, IReadOnlyList<ConvertedSite> converted)
    {
        if (converted.Count == 0) return;
        report.Append("\n## Converted statements\n");
        foreach (var file in converted.GroupBy(c => c.Site.File.Path).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            report.Append(CultureInfo.InvariantCulture, $"\n### {file.Key}\n\n");
            foreach (var statement in file.OrderBy(c => c.Site.Line))
                foreach (var (message, name) in statement.Site.Messages.Zip(statement.Names).DistinctBy(m => m.Second)) report.Append(Line(message, name, $"{statement.Site.Line}: "));
        }
    }

    /// <summary>What a person reads in the new messages: the notes, the access keys, the widths, the names that stay as they are.</summary>
    private static void WriteMessages(StringBuilder report, IEnumerable<(SitePlan Site, IReadOnlyList<string> Names, bool IsProposal)> sites)
    {
        var messages = sites.SelectMany(s => s.Site.Messages.Zip(s.Names, (m, n) => (Message: m, Name: $"{m.Area.Area}.{n}", s.IsProposal))).DistinctBy(m => m.Name).ToArray();
        List("Access keys", messages.Where(m => m.Message.Mnemonics is not null).Select(m => $"{m.Message.Mnemonics}: {m.Name} “{m.Message.MainText}”").Order(StringComparer.Ordinal));
        List("Messages with a length, a width or two sides", messages.Select(m => (Limit: LimitOf(m.Message), m.Name)).Where(m => m.Limit.Length > 0).GroupBy(m => m.Limit)
            .Select(l => $"{l.Key}: {string.Join(", ", l.Select(m => m.Name))}"));
        List("Texts that take another one inside a clause (C-07)", messages.Where(m => m.Message.Texts.Any(t => TakesPhrase(m.Message, t.Text))).Select(m => $"{m.Name} “{OneLine(m.Message.MainText)}”"));
        List("Roles that no table gives", messages.Where(m => !m.Message.IsRoleKnown).GroupBy(m => m.Message.Role).Select(r => $"{r.Key}: {string.Join(", ", r.Select(m => m.Name))}"));
        List("Names and words in capitals, with digits, or of the command line", messages.SelectMany(m => Token().Matches(m.Message.MainText).Select(t => (Token: t.Value, m.Name)))
            .GroupBy(t => t.Token).OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{t.Key}: {string.Join(", ", t.Select(m => m.Name).Distinct(StringComparer.Ordinal).Take(6))}"));
        List("Notes to read, short texts first", messages.Where(m => !m.IsProposal && (string?)m.Message.ToJson()["note"] is not null)
            .OrderBy(m => SourceRules.Words.Count(m.Message.MainText) < ShortNote ? 0 : 1).Select(m => $"{m.Name} “{OneLine(m.Message.MainText)}”: {(string?)m.Message.ToJson()["note"]}"));

        // At the start of a text, after a colon and in parentheses another text can stand in any language.
        static bool TakesPhrase(MessageDraft message, string text)
        {
            var before = new StringBuilder();
            foreach (var part in MessageText.Parse(text).Parts)
            {
                if (part.Kind == PartKind.Placeholder && message.Placeholders.Any(p => p.Name == part.Value && p.Draft.Type == "msg") && before.ToString() is { Length: > 0 } words
                    && !words.EndsWith(": ", StringComparison.Ordinal) && words.Count(c => c == '(') <= words.Count(c => c == ')')) return true;
                before.Append(part.Kind == PartKind.Placeholder ? MessageText.Hole : part.Value);
            }
            return false;
        }

        static string LimitOf(MessageDraft message)
        {
            var entry = message.ToJson();
            return string.Join(", ", new[] { "max", "cells", "sides" }.Where(entry.ContainsKey).Select(f => $"{f} {entry[f]!.ToJsonString()}"));
        }

        void List(string title, IEnumerable<string> lines)
        {
            string[] all = [.. lines];
            if (all.Length > 0) report.Append(CultureInfo.InvariantCulture, $"\n## {title}\n\n{string.Concat(all.Select(l => $"- {l}\n"))}");
        }
    }

    /// <summary>A message in one line: its name, its role and its texts, then what its placeholders are.</summary>
    private static string Line(MessageDraft message, string name, string start = "")
    {
        var line = new StringBuilder($"- {start}`{message.Area.Area}.{name}` {message.Role}{(message.IsRoleKnown ? "" : "?")}");
        foreach (var texts in message.Texts.GroupBy(t => t.Text))
        {
            var keys = texts.Select(t => string.Join('#', new[] { t.Member, t.Category }.OfType<string>()) + (message.Steps > 1 ? $"@{t.Step}" : "")).Where(k => k.Length > 0);
            line.Append(CultureInfo.InvariantCulture, $" {string.Join(", ", keys)}{(keys.Any() ? " " : "")}“{OneLine(texts.Key)}”");
        }
        if (message.Placeholders.Count > 0) line.Append(CultureInfo.InvariantCulture, $" ({string.Join(", ", message.Placeholders.Select(p => $"{p.Name}: {Kind(p.Draft)}"))})");
        return line.Append('\n').ToString();

        static string Kind(PlaceholderDraft draft) => draft.Type + (draft.Style is null ? "" : $" {draft.Style}") + (draft.Chord is null ? "" : $" {draft.Chord}") + (draft.CommandId is null ? "" : $" {draft.CommandId}")
            + (draft.EnumType is null ? "" : $" {draft.EnumType[(draft.EnumType.LastIndexOf('.') + 1)..]}");
    }

    private static string RuleOf(string reason) => reason[..reason.IndexOf(':', StringComparison.Ordinal)];

    private static string Shown(string code) => code.ReplaceLineEndings("\n") is var text && text.Length <= LongestCode ? text : text[..LongestCode] + "\n…";

    private static string OneLine(string text) => text.Replace("\n", "⏎", StringComparison.Ordinal);

    /// <summary>Three or more capitals or digits, letters mixed with digits, an option, an extension.</summary>
    [GeneratedRegex(@"(?<![\p{L}\p{N}{}._-])(?:--[a-z][a-z0-9-]*|\.[a-z][a-z0-9]{1,5}\b|(?=[\p{L}\p{N}-]*\p{L})[\p{Lu}\p{N}][\p{Lu}\p{N}-]{2,}|(?=[\p{L}-]*\p{N})(?=[\p{N}-]*\p{L})[\p{L}\p{N}-]{2,})(?![\p{L}\p{N}{}])")]
    private static partial Regex Token();
}
