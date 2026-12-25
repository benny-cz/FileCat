using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace FileCat.Localization.Tool;

/// <summary>
/// A checked-in English file from which <c>system</c> makes the one that a package installs. Its texts are those of an area of
/// <c>FileCat.System</c>: which element has which message follows from its place (<c>CONVERSION_RULES.md</c> §9.5).
/// </summary>
internal sealed record SystemTemplate(string Path, string Area)
{
    /// <summary>
    /// How the messages begin that belong to this file alone. Every other text of the area stands in this file too, unless the file has
    /// a message of its own in its place. Empty for the file that has the area's own texts.
    /// </summary>
    public string Own { get; private init; } = "";

    /// <summary>What polkit fills in behind a question: who asks and what the answer is about. It is no part of the message.</summary>
    public const string QuestionTail = "$(filecat.requester)$(filecat.target)$(filecat.scope)$(filecat.changes)";

    /// <summary>
    /// The most bytes of a question before that tail. The broker's details follow it, an authentication agent that has too little
    /// room cuts off their end, and the agents were checked with questions of this length.
    /// </summary>
    private const int LongestQuestion = 100;

    private const string Question = "message";

    public static SystemTemplate Metainfo { get; } = new("eng/linux/io.github.benny_cz.FileCat.metainfo.xml", "AppStream");
    public static SystemTemplate FlatpakMetainfo { get; } = new("eng/flatpak/eu.filecat.FileCat.metainfo.xml", "AppStream") { Own = "Flatpak" };
    public static SystemTemplate Policy { get; } = new("src/FileCat.Permissions.Linux/org.filecat.permissions.policy", "Policy");

    public string FileName => System.IO.Path.GetFileName(Path);

    /// <summary>The file, after each of its texts has been found in the catalog and each message of the catalog in the file.</summary>
    /// <returns>Null, with a finding, for a file that is missing or is no XML.</returns>
    public string? Read(Repository repository, SourceCatalog catalog, Findings findings)
    {
        if (!repository.Has(Path))
        {
            findings.Error(Path, Generated.Rule, "the file is missing");
            return null;
        }
        string text = File.ReadAllText(repository.Full(Path), new UTF8Encoding(false, throwOnInvalidBytes: true)).ReplaceLineEndings("\n");
        List<Field> fields;
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
            fields = [.. Fields(XDocument.Load(reader, LoadOptions.SetLineInfo).Root!)];
        }
        catch (XmlException problem)
        {
            findings.Add(new Finding(Path, problem.LineNumber, problem.LinePosition, FindingLevel.Error, Generated.Rule, problem.Message));
            return null;
        }

        var expected = catalog.Messages.Where(IsInThisFile).ToList();
        foreach (var (name, english, element) in fields)
        {
            var message = expected.Find(m => m.Name == name || m.Name == Own + name);
            if (message is null) Error(element, $"the text {Findings.Quote(english)} has no message {Area}.{name}");
            else if (message.Variants[0].Text.Skeleton != english)
                Error(element, $"the text {Findings.Quote(english)} is not that of the message {message.Id}, {Findings.Quote(message.Variants[0].Text.Skeleton)}");
            // Polkit keeps only the last piece of a text that its XML reader hands over in several, as it does at an entity.
            if (this == Policy && element.Name.LocalName == Question)
            {
                if (!element.Value.EndsWith(QuestionTail, StringComparison.Ordinal)) Error(element, $"the question does not end in {QuestionTail}");
                if (!text.Contains($"<{Question}>{element.Value}</{Question}>", StringComparison.Ordinal)) Error(element, "the question is not one piece of text on one line");
            }
        }
        foreach (var message in expected.Where(m => fields.All(f => f.Message != m.Name && Own + f.Message != m.Name)))
            findings.Error(catalog.Source, message.Offset, Generated.Rule, $"{message.Id}: {FileName} has no text of that name");
        return text;

        bool IsInThisFile(SourceMessage message) => IsOf(FlatpakMetainfo, message) ? this == FlatpakMetainfo
            : Own.Length == 0 || catalog.Messages.All(m => m.Name != Own + message.Name);

        void Error(XElement element, string message)
        {
            IXmlLineInfo place = element;
            findings.Add(new Finding(Path, place.LineNumber, place.LinePosition, FindingLevel.Error, Generated.Rule, message));
        }
    }

    private static bool IsOf(SystemTemplate template, SourceMessage message) => template.Area == message.Catalog.Area && message.Name.StartsWith(template.Own, StringComparison.Ordinal);

    /// <summary>What rule V-09 says about a question of polkit in any language; null for one that is short enough and for every other message.</summary>
    public static string? LengthProblem(SourceMessage message, string text) =>
        message.Catalog.Component == SystemVerb.Component && message.Catalog.Area == Policy.Area && message.Name.EndsWith("Message", StringComparison.Ordinal)
            && Encoding.UTF8.GetByteCount(text) is > LongestQuestion and var bytes
            ? string.Create(CultureInfo.InvariantCulture, $"the question takes {bytes} bytes in UTF-8; the most is {LongestQuestion}") : null;

    /// <summary>A text of the file, the message that it belongs to, and the element that holds it or begins the list that does.</summary>
    private sealed record Field(string Message, string Text, XElement Element);

    private IEnumerable<Field> Fields(XElement root) => this == Policy ? ActionsOf(root) : ComponentOf(root);

    private static IEnumerable<Field> ComponentOf(XElement root)
    {
        // The elements of one kind are numbered in the order of the file.
        foreach (var (kind, elements) in new[]
                 {
                     ("Summary", root.Elements("summary")), ("Paragraph", InDescription("p")), ("Item", InDescription("li")), ("Caption", root.Descendants("caption")),
                 })
            foreach (var (i, element) in elements.Index())
                yield return new Field(kind == "Summary" ? kind : $"{kind}{i + 1}", OnOneLine(element), element);
        var words = root.Descendants("keyword").ToList();
        if (words.Count > 0) yield return new Field("Keywords", string.Join(SystemVerb.BetweenWords, words.Select(OnOneLine)), words[0]);

        IEnumerable<XElement> InDescription(string name) => root.Elements("description").Descendants(name);

        static string OnOneLine(XElement element) => string.Join(' ', element.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static IEnumerable<Field> ActionsOf(XElement root)
    {
        foreach (var action in root.Elements("action"))
        {
            string last = ((string?)action.Attribute("id") ?? "").Split('.')[^1];
            string name = string.Concat(last.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
            foreach (var description in action.Elements("description")) yield return new Field(name + "Description", description.Value, description);
            foreach (var question in action.Elements(Question))
                yield return new Field(name + "Message", question.Value.EndsWith(QuestionTail, StringComparison.Ordinal) ? question.Value[..^QuestionTail.Length] : question.Value, question);
        }
    }
}
