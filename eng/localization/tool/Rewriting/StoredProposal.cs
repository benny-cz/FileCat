using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis.Text;

namespace FileCat.Localization.Tool;

/// <summary>A proposal as a report holds it: accepting it gives what the person has read, whatever the rules say by then.</summary>
/// <param name="Site">The place of the statement in the version of the file that the report was written for; so are the edits'.</param>
internal sealed record StoredProposal(string File, TextSpan Site, IReadOnlyList<CodeEdit> Edits, IReadOnlyList<string> Namespaces, IReadOnlyList<(MessageId Id, JsonObject Entry)> Messages)
{
    public static StoredProposal Of(ConvertedSite conversion)
    {
        var site = conversion.Site;
        return new StoredProposal(site.File.Path, site.Node.Span, conversion.Edits, [.. site.AllNamespaces.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            [.. site.Messages.Zip(conversion.Names, (m, n) => (new MessageId(m.Area.Component, m.Area.Area, n), m.ToJson())).DistinctBy(m => m.Item1)]);
    }

    public static StoredProposal Of(JsonNode entry) => new((string)entry["file"]!, SpanOf(entry["site"]!), [.. entry["edits"]!.AsArray().Select(e => new CodeEdit(SpanOf(e!), (string)e![2]!))],
        [.. entry["usings"]!.AsArray().Select(u => (string)u!)], [.. entry["messages"]!.AsArray().Select(m => (MessageId.Parse((string)m!["id"]!)!, m["entry"]!.AsObject()))]);

    public JsonObject ToJson() => new()
    {
        ["file"] = File,
        ["site"] = new JsonArray(Site.Start, Site.Length),
        ["edits"] = new JsonArray([.. Edits.Select(e => (JsonNode)new JsonArray(e.Span.Start, e.Span.Length, e.Text))]),
        ["usings"] = new JsonArray([.. Namespaces.Select(n => (JsonNode)n)]),
        ["messages"] = new JsonArray([.. Messages.Select(m => (JsonNode)new JsonObject { ["id"] = m.Id.ToString(), ["entry"] = m.Entry.DeepClone() })]),
    };

    private static TextSpan SpanOf(JsonNode place) => new((int)place[0]!, (int)place[1]!);
}
