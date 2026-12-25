using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>
/// The JSON files that the drafting workflow hands around (<c>TRANSLATION_GUIDE.md</c> §7). They are not in the repository,
/// and people and agents write them with any program, so their encoding and line ends are of no account.
/// </summary>
internal static class WorkFile
{
    /// <summary>Null, with a finding, when there is no such file or it is not JSON.</summary>
    public static (SourceText Source, JsonValue Root)? Read(Repository repository, string path, string rule, Findings findings)
    {
        string shown = repository.Relative(path);
        if (!File.Exists(path))
        {
            findings.Error(shown, rule, "the file is missing");
            return null;
        }
        string text;
        try
        {
            // UTF-8 with or without a mark, or UTF-16 with one.
            using var reader = new StreamReader(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            findings.Error(shown, rule, "the file is neither UTF-8 nor UTF-16 with a byte-order mark");
            return null;
        }
        var source = SourceText.Of(shown, Encoding.UTF8.GetBytes(Composed(text).ReplaceLineEndings("\n")), findings);
        return source is not null && JsonValue.Parse(source, findings) is { } root ? (source, root) : null;
    }

    /// <summary>Letters with their marks as one character, as the translation files have them. A broken text stays as it is; the rules say what is wrong with it.</summary>
    public static string Composed(string text) => CharacterRules.IsWellFormed(text) ? text.Normalize(NormalizationForm.FormC) : text;
}
