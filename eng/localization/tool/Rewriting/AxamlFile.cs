using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace FileCat.Localization.Tool;

/// <summary>A text in an attribute of an AXAML file.</summary>
/// <param name="Site">The conversion, planned from a statement of C# with the same text on the same line.</param>
/// <param name="Value">The place of the text in the file, without its quotation marks.</param>
internal sealed record AxamlText(SitePlan Site, TextSpan Value);

/// <summary>An AXAML file with the texts of its attributes, which become accessors (C-13).</summary>
internal sealed partial class AxamlFile
{
    private const string Prefix = "m";

    private AxamlFile(string text, XElement root, int rootAt) => (Text, _root, _rootAt) = (text, root, rootAt);

    private readonly XElement _root;
    private readonly int _rootAt;

    public string Text { get; }
    public IReadOnlyList<AxamlText> Texts { get; private init; } = [];

    /// <summary>Plans each text as if code gave it to the property, so that the rules for texts in code judge it too.</summary>
    /// <param name="project">Any compilation of the file's project.</param>
    /// <returns>Null for a file without texts, and for one that is no XML.</returns>
    public static AxamlFile? Read(ScannedFile file, PartsFile parts, CommandTable commands, CSharpCompilation project)
    {
        if (XmlFile.Parse(file) is not { } root) return null;
        var texts = AxamlScanner.TextsIn(root).Where(t => !file.IsMarked(t.Element)).ToArray();
        if (texts.Length == 0) return null;

        var code = new StringBuilder("class Texts { void Of(string text) {");
        int line = 1;
        foreach (var (_, attribute) in texts)
        {
            for (int at = file.LineOf(XmlFile.OffsetOf(file, attribute)); line < at; line++) code.Append('\n');
            code.Append(" text = ").Append(SymbolDisplay.FormatLiteral(attribute.Value, quote: true)).Append(';');
        }
        string path = file.Report.Path;
        var tree = CSharpSyntaxTree.ParseText(code.Append(" } }").ToString(), path: path);
        var source = new ProductFile(path, file.Report.Project, tree, CSharpCompilation.Create("axaml", [tree], project.References, project.Options));
        var model = source.Compilation.GetSemanticModel(tree);
        var planner = new TextPlanner(new PlaceholderRules(_ => false), commands);
        string? type = root.Attributes().FirstOrDefault(a => a.Name.LocalName == "Class")?.Value;

        var planned = new List<AxamlText>();
        foreach (var ((element, attribute), statement) in texts.Zip(tree.GetRoot().DescendantNodes().OfType<ExpressionStatementSyntax>()))
        {
            var site = new SitePlan(source, statement);
            planned.Add(new AxamlText(site, ValueOf(file, attribute)));
            var literal = ((AssignmentExpressionSyntax)statement.Expression).Right;
            var area = parts.AreaOf(path);
            var context = new TextContext(area ?? s_nowhere, RoleOf(element.Name.LocalName, AxamlScanner.PropertyOf(element, attribute), attribute.Value), IsRoleKnown: true)
                { Mnemonics = type is null ? null : "dialog." + type[(type.LastIndexOf('.') + 1)..] };
            var plan = planner.Plan([CodeValue.Of(literal, model)], context);
            site.Texts.Add(new PlannedText(new TextRoot(literal, [literal], new Place(PlaceKind.Other, statement)), context, plan));
            if (area is null) site.Problem("§8.4: no row of parts.json gives the file an area");
            else if ((plan.Problem ?? plan.Doubts.FirstOrDefault()) is { } problem) site.Problem(problem);
            else if (plan.Messages.Any(m => m.Placeholders.Count > 0) || plan.Messages.Count() != 1) site.Problem("C-13: the text needs a value, and an attribute gives none; set it in the code-behind");
        }
        return new AxamlFile(file.Text, root, XmlFile.OffsetOf(file, root)) { Texts = planned };
    }

    /// <summary>Puts the accessor of a text in its place.</summary>
    /// <param name="name">The name of the text's only message.</param>
    public static CodeEdit EditOf(AxamlText text, string name) => new(text.Value, $"{{x:Static {Prefix}:{text.Site.Messages.Single().Call(name, deferred: false)}}}");

    /// <summary>Declares the namespace of the accessors on the root element, after the last declaration there.</summary>
    public IEnumerable<CodeEdit> NamespaceEdits(string component)
    {
        string space = $"using:{component}.Messages";
        if (_root.Attributes().Any(a => a.IsNamespaceDeclaration && a.Name.LocalName == Prefix && a.Value == space)) yield break;
        var last = Declaration().Matches(Text[_rootAt..Text.IndexOf('>', _rootAt)]).Last();
        yield return new CodeEdit(new TextSpan(_rootAt + last.Index + last.Length, 0), $"{last.Groups[1].Value.ReplaceLineEndings("\n")}xmlns:{Prefix}=\"{space}\"");
    }

    // An area for the plan of a text that has none; its messages are never written.
    private static readonly AreaRow s_nowhere = new(new FileSet([]), null, null, "", "", "none", "", null, null, null);

    private static string RoleOf(string element, string attribute, string text) => attribute switch
    {
        "ToolTip.Tip" => "tooltip",
        "AutomationProperties.Name" => "accessibleName",
        "AutomationProperties.HelpText" => "accessibleHelp",
        "Watermark" or "PlaceholderText" => "placeholderText",
        "Title" => "title",
        "Header" => element.EndsWith("MenuItem", StringComparison.Ordinal) ? "menuItem" : "title",
        "Content" when element is "CheckBox" or "RadioButton" or "ToggleSwitch" or "ComboBoxItem" or "ListBoxItem" => "choice",
        "Content" when element.EndsWith("Button", StringComparison.Ordinal) => "button",
        "Text" or "Content" or "Label" => "label",
        _ => RoleFinder.ByWords(text),
    };

    private static TextSpan ValueOf(ScannedFile file, XAttribute attribute)
    {
        int quote = file.Text.IndexOfAny(['"', '\''], XmlFile.OffsetOf(file, attribute));
        return TextSpan.FromBounds(quote + 1, file.Text.IndexOf(file.Text[quote], quote + 1));
    }

    /// <summary>The declaration of a namespace with the white space before it.</summary>
    [GeneratedRegex("""(\s+)xmlns(?::\w+)?\s*=\s*(?:"[^"]*"|'[^']*')""")]
    private static partial Regex Declaration();
}
