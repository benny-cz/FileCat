using System.Xml;
using System.Xml.Linq;

namespace FileCat.Localization.Tool;

/// <summary>Rule A-10: the texts in the attributes of <c>*.axaml</c> files.</summary>
internal static class AxamlScanner
{
    public const string Ending = ".axaml";

    // The attributes that show their value to people or to a screen reader.
    private static readonly HashSet<string> s_attributes = new(StringComparer.Ordinal)
    {
        "Text", "Content", "Header", "Watermark", "PlaceholderText", "ToolTip.Tip", "AutomationProperties.Name", "AutomationProperties.HelpText", "Title", "Label",
        "Description",
    };

    public static void Scan(ScannedFile file)
    {
        if (XmlFile.Parse(file) is not { } root) return;
        foreach (var (element, attribute) in TextsIn(root))
            file.Add(OtherText.InAxaml, $"{element.Name.LocalName}.{PropertyOf(element, attribute)}", attribute.Value, XmlFile.OffsetOf(file, attribute), ((IXmlLineInfo)element).LineNumber);
    }

    /// <summary>The attributes with a text, in the order of the file. A value in braces is a binding, a resource or an accessor.</summary>
    public static IEnumerable<(XElement Element, XAttribute Attribute)> TextsIn(XElement root) => root.DescendantsAndSelf().SelectMany(e => e.Attributes()
        .Where(a => s_attributes.Contains(PropertyOf(e, a)) && !a.Value.StartsWith('{') && a.Value.Any(char.IsLetter)).Select(a => (e, a)));

    /// <summary>The property that an attribute gives a value to. The setter of a style names it in another attribute, an attached one also in parentheses.</summary>
    public static string PropertyOf(XElement element, XAttribute attribute)
    {
        if (element.Name.LocalName != "Setter" || attribute.Name.LocalName != "Value" || element.Attribute("Property")?.Value is not { } property) return attribute.Name.LocalName;
        property = property.Trim('(', ')');
        return property[(property.IndexOf(':', StringComparison.Ordinal) + 1)..];
    }
}

/// <summary>What the scanners of XML files share.</summary>
internal static class XmlFile
{
    /// <summary>The root element, after the file has got the comments that are markers. Null, with a finding, for a file that is no XML.</summary>
    public static XElement? Parse(ScannedFile file)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(file.Text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
            var document = XDocument.Load(reader, LoadOptions.SetLineInfo);
            foreach (var comment in document.DescendantNodes().OfType<XComment>())
                file.AddComment(comment.Value, OffsetOf(file, comment));
            return document.Root;
        }
        catch (XmlException problem)
        {
            file.Report.Findings.Add(new Finding(file.Report.Path, problem.LineNumber, problem.LinePosition, FindingLevel.Error, "L10N-XML", problem.Message));
            return null;
        }
    }

    public static int OffsetOf(ScannedFile file, IXmlLineInfo place) => file.StartOf(place.LineNumber) + place.LinePosition - 1;
}
