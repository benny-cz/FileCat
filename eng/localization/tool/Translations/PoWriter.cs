using System.Globalization;
using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>
/// Writes a translation file in the one form that the repository holds (<c>CATALOG_FORMAT.md</c> §6): no line is wrapped, and
/// a text with line breaks has one string per line.
/// </summary>
internal static class PoWriter
{
    public const string LanguageField = "Language", PluralField = "Plural-Forms", ComponentField = "X-FileCat-Component", AreaField = "X-FileCat-Area";

    // Translators' tools write these, and the tool keeps them.
    private static readonly string[] s_kept = ["Last-Translator", "Language-Team"];

    /// <param name="old">The file's present header, from which the translator's fields and comments stay.</param>
    public static PoHeader HeaderOf(Language language, string component, string area, PoHeader? old) => new(
    [
        new("Project-Id-Version", "FileCat"),
        .. s_kept.Select(f => KeyValuePair.Create(f, old?[f] ?? "")).Where(f => f.Value.Length > 0),
        new(LanguageField, NameOf(language)),
        new("MIME-Version", "1.0"),
        new("Content-Type", "text/plain; charset=UTF-8"),
        new("Content-Transfer-Encoding", "8bit"),
        new(PluralField, language.PoPluralForms),
        new(ComponentField, component),
        new(AreaField, area),
        new("X-Generator", string.Create(CultureInfo.InvariantCulture, $"{ToolMain.Name} {ToolMain.FormatVersion}")),
    ]) { Comments = old?.Comments ?? [] };

    /// <summary>The language as gettext names it.</summary>
    public static string NameOf(Language language) => language.Posix.Count > 0 ? language.Posix[0] : language.Id;

    public static string Write(PoFile file)
    {
        var text = new StringBuilder();
        if (file.Header is { } header)
        {
            foreach (string comment in header.Comments) Comment(text, "#", comment);
            String(text, "", "msgid", "");
            String(text, "", "msgstr", string.Concat(header.Fields.Select(f => $"{f.Key}: {f.Value}\n")));
        }
        foreach (var entry in file.Entries)
        {
            if (text.Length > 0) text.Append('\n');
            Write(text, entry);
        }
        return text.ToString();
    }

    private static void Write(StringBuilder text, PoEntry entry)
    {
        foreach (string comment in entry.Comments) Comment(text, "#", comment);
        foreach (string comment in entry.Extracted) Comment(text, "#.", comment);
        if (entry.Flags.Count > 0) Comment(text, "#,", string.Join(", ", entry.Flags));
        var (current, previous) = entry.IsObsolete ? ("#~ ", "#~| ") : ("", "#| ");
        if (entry.Previous is { } before)
        {
            String(text, previous, "msgid", before[0]);
            if (before.Count > 1) String(text, previous, "msgid_plural", before[1]);
        }
        String(text, current, "msgctxt", entry.Id);
        String(text, current, "msgid", entry.English[0]);
        if (entry.IsPlural) String(text, current, "msgid_plural", entry.English[1]);
        foreach (var (form, translation) in entry.Texts.Index())
            String(text, current, entry.IsPlural ? string.Create(CultureInfo.InvariantCulture, $"msgstr[{form}]") : "msgstr", translation);
    }

    private static void Comment(StringBuilder text, string mark, string comment) => text.Append(comment.Length == 0 ? mark : mark + " " + comment).Append('\n');

    private static void String(StringBuilder text, string mark, string keyword, string value)
    {
        text.Append(mark).Append(keyword).Append(' ');
        if (!value.Contains('\n'))
        {
            Quoted(text, value).Append('\n');
            return;
        }
        text.Append("\"\"\n");
        for (int start = 0; start < value.Length;)
        {
            int end = value.IndexOf('\n', start) is >= 0 and var at ? at + 1 : value.Length;
            Quoted(text.Append(mark), value[start..end]).Append('\n');
            start = end;
        }
    }

    private static StringBuilder Quoted(StringBuilder text, string value)
    {
        text.Append('"');
        foreach (char c in value)
            _ = c switch
            {
                '"' => text.Append("\\\""),
                '\\' => text.Append("\\\\"),
                '\n' => text.Append("\\n"),
                '\t' => text.Append("\\t"),
                '\r' => text.Append("\\r"),
                _ => text.Append(c),
            };
        return text.Append('"');
    }
}
