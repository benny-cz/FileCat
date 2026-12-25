using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Archives;

/// <summary>Bounded plain-text previews. The underlying exact names and reviewed keys never change.</summary>
internal static class ArchiveJobReviewText
{
    internal const int MaximumCharacters = 8192, MaximumNameCharacters = 256, MaximumSamples = 128;
    private static readonly JsonSerializerOptions readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The first of the names as a screen reader hears it after the sentences of a question; null when there is none.</summary>
    internal static LocalizedText? Example(IEnumerable<string> names) =>
        names.Take(1).ToList() is { Count: > 0 } first ? ArchivesMsg.SpokenExampleText(LocalizedText.Rendered(Samples(first))) : null;

    [DisplayText]
    internal static string Samples(IEnumerable<string> names)
    {
        var output = new StringBuilder(); int count = 0;
        string omitted = ArchivesMsg.AdditionalNamesOmitted;
        foreach (string name in names)
        {
            if (count++ == MaximumSamples) { More(); break; }
            string preview = name;
            if (name.Length > MaximumNameCharacters)
            {
                int head = MaximumNameCharacters / 2, tail = name.Length - MaximumNameCharacters / 2;
                if (char.IsHighSurrogate(name[head - 1])) head--;
                if (char.IsLowSurrogate(name[tail])) tail++;
                preview = string.Concat(name.AsSpan(0, head), "…", name.AsSpan(tail));
            }
            bool escaped = preview.Any(character => char.GetUnicodeCategory(character) is UnicodeCategory.Format or
                UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark);
            string quoted = JsonSerializer.Serialize(preview, escaped ? null : readable);
            string suffix = name.Length > MaximumNameCharacters ? " " + ArchivesMsg.CharactersOfShortenedName(name.Length) : "";
            if (output.Length + quoted.Length + suffix.Length + 1 > MaximumCharacters - Math.Max(64, omitted.Length + 1)) { More(); break; }
            if (output.Length != 0) output.Append('\n'); output.Append(quoted).Append(suffix);
        }
        return output.ToString();
        void More() { if (output.Length != 0) output.Append('\n'); output.Append(omitted); }
    }
}
