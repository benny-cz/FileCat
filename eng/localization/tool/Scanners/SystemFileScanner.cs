using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace FileCat.Localization.Tool;

/// <summary>
/// Rule A-11 for the files by which an operating system or a store presents FileCat: the Linux desktop entry, the AppStream
/// metainfo file, the policy of polkit, the macOS bundle and the manifests of winget. Names of products are no texts.
/// </summary>
internal static partial class SystemFileScanner
{
    private const string Packaging = "eng/";

    /// <summary>The script that writes the manifests of winget.</summary>
    private const string Winget = "eng/winget/New-FileCatManifest.ps1";

    /// <summary>The files to scan: those that hold the texts and the scripts that write them.</summary>
    public static bool Reads(string path) => path.EndsWith(".metainfo.xml", StringComparison.Ordinal) || path.EndsWith(".policy", StringComparison.Ordinal) || path.EndsWith(".plist", StringComparison.Ordinal)
        || path.EndsWith(".desktop", StringComparison.Ordinal) || path == Winget || IsScript(path);

    private static bool IsScript(string path) => path.StartsWith(Packaging, StringComparison.Ordinal) && path.EndsWith(".sh", StringComparison.Ordinal);

    public static void Scan(ScannedFile file)
    {
        string path = file.Report.Path;
        if (path.EndsWith(".metainfo.xml", StringComparison.Ordinal))
            ScanElements(file, e => e.Name.LocalName is "summary" or "keyword" or "caption" || e.Name.LocalName is "p" or "li" && e.Ancestors().Any(a => a.Name.LocalName == "description"));
        else if (path.EndsWith(".policy", StringComparison.Ordinal))
            ScanElements(file, e => e.Name.LocalName is "description" or "message" && e.Parent?.Name.LocalName == "action");
        else
        {
            foreach (Match comment in Comment().Matches(file.Text)) file.AddComment(comment.Groups[1].Value, comment.Index);
            if (path == Winget)
                foreach (Match field in ManifestField().Matches(file.Text)) Add("winget " + field.Groups["name"].Value, field.Groups["value"]);
            else
            {
                foreach (Match entry in DesktopEntry().Matches(file.Text)) Add("desktop entry " + entry.Groups["name"].Value, entry.Groups["value"]);
                // Why the application asks for something; its bundle has no such text yet.
                foreach (Match entry in UsageDescription().Matches(file.Text)) Add("Info.plist " + entry.Groups["name"].Value, entry.Groups["value"]);
            }
        }

        void Add(string name, Group value)
        {
            if (value.Value.Any(char.IsLetter)) file.Add(OtherText.InOtherFiles, name, OnOneLine(value.Value), value.Index, file.LineOf(value.Index));
        }
    }

    private static void ScanElements(ScannedFile file, Func<XElement, bool> isShown)
    {
        foreach (var element in XmlFile.Parse(file)?.DescendantsAndSelf().Where(isShown) ?? [])
            if (element.Value.Any(char.IsLetter))
                file.Add(OtherText.InOtherFiles, element.Name.LocalName, OnOneLine(element.Value), XmlFile.OffsetOf(file, element), ((IXmlLineInfo)element).LineNumber);
    }

    private static string OnOneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [GeneratedRegex(@"^[\t ]*#(?!!)([^\r\n]*)", RegexOptions.Multiline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"^(?<name>GenericName|Comment|Keywords)=(?<value>[^\r\n]*)", RegexOptions.Multiline)]
    private static partial Regex DesktopEntry();

    [GeneratedRegex(@"<key>(?<name>NS\w+UsageDescription)</key>\s*<string>(?<value>[^<]*)</string>")]
    private static partial Regex UsageDescription();

    /// <summary>A field with its value on the same line, or on the indented lines after it.</summary>
    [GeneratedRegex(@"^(?<name>ShortDescription|Description|Tags):[\t ]*(?:\|-?[\t ]*(?=\r?\n))?(?<value>[^\r\n]*(?:\r?\n[\t ]+[^\r\n]*)*)", RegexOptions.Multiline)]
    private static partial Regex ManifestField();
}
