using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>
/// Writes <c>MessageIndex.g.cs</c>, which the accessors of a component call into. The build writes it into its intermediate
/// folder, so two branches that add messages to one component never conflict in it.
/// </summary>
internal static class IndexWriter
{
    public const string FileName = "MessageIndex.g.cs";
    private const int BytesPerLine = 32;

    /// <summary>The component's name without dots, for example <c>PlatformWindowsCatalog</c>.</summary>
    public static string DefaultCatalogClass(string component) => SourceCatalog.ShortNameOf(component).Replace(".", "", StringComparison.Ordinal) + "Catalog";

    /// <param name="catalogClass">The public class that names the component's table for an entry point.</param>
    public static string Write(ComponentIndex index, string catalogClass)
    {
        var file = new StringBuilder(Generated.BuildHeader).Append($"using FileCat.Core.Localization;\nnamespace {index.Component}.Messages;\n\ninternal static class MessageIndex\n{{\n");
        foreach (var (position, message) in index.Messages.Index())
            file.Append($"    internal const int {message.Catalog.Area}_{message.Name} = {position};\n");
        if (index.Messages.Count > 0) file.Append('\n');
        file.Append($"    internal static readonly MessageTable Table = new(typeof(MessageIndex).Assembly, {Generated.Literal(index.Component)}, ShapeHash, SlotLayout, static () => Descriptors);\n");
        AppendBytes("ShapeHash", index.ShapeHash);
        AppendBytes("SlotLayout", index.Layouts);
        AppendBytes("Descriptors", index.Descriptors);
        return file.Append($"}}\n\n/// <summary>The texts of {index.Component}, as an entry point lists them.</summary>\npublic static class {catalogClass}\n{{\n")
            .Append("    public static MessageTable Table => MessageIndex.Table;\n}\n").ToString();

        void AppendBytes(string name, byte[] bytes)
        {
            file.Append($"\n    private static ReadOnlySpan<byte> {name} =>\n    [\n");
            foreach (byte[] line in bytes.Chunk(BytesPerLine)) file.Append("        ").AppendJoin(", ", line).Append(",\n");
            file.Append("    ];\n");
        }
    }
}
