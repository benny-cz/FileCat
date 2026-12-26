using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>A translated text and how far it has come; null where the language has none.</summary>
/// <param name="category">The plural category, one of the language's own, or null.</param>
/// <param name="step">The width step from 1, or null.</param>
internal delegate (MessageText Text, SlotState State)? Translation(SourceMessage message, string? member, string? category, int? step);

/// <summary>Writes one component's catalog in one language (<c>CATALOG_FORMAT.md</c> §10).</summary>
internal static class CatalogWriter
{
    private const string One = "one";
    private const string Other = "other";
    private static readonly IReadOnlyList<string?> NoChoice = [null];

    /// <param name="translation">The language's texts. The source language has none: its texts are those of the source catalogs.</param>
    public static byte[] Write(ComponentIndex index, Language language, Translation translation)
    {
        var firstSlots = new List<int> { 0 };
        var states = new List<SlotState>();
        var offsets = new List<int> { 0 };
        var texts = new ByteWriter();
        foreach (var message in index.Messages)
        {
            foreach (var (text, state) in Slots(message, language, translation))
            {
                states.Add(state);
                texts.Raw(Encoding.UTF8.GetBytes(Compiled(message, text)));
                offsets.Add(texts.Length);
            }
            firstSlots.Add(states.Count);
        }

        var catalog = new ByteWriter();
        catalog.Raw(CatalogFormat.Magic);
        catalog.UInt16(CatalogFormat.Version);
        catalog.UInt16((int)FlagsOf(language));
        catalog.Raw(index.ShapeHash);
        catalog.Int32(index.Messages.Count);
        catalog.Int32(states.Count);
        catalog.UInt16(language.Id.Length);
        catalog.Raw(Encoding.ASCII.GetBytes(language.Id));
        catalog.Align();
        foreach (int slot in firstSlots) catalog.Int32(slot);
        foreach (var state in states) catalog.Byte((int)state);
        catalog.Align();
        foreach (int offset in offsets) catalog.Int32(offset);
        catalog.Raw(texts.ToArray());
        return catalog.ToArray();
    }

    /// <summary>A text as the catalog holds it, with each placeholder as its position and each directive as its marks.</summary>
    public static string Compiled(SourceMessage message, MessageText text)
    {
        var compiled = new StringBuilder(text.Raw.Length);
        foreach (var part in text.Parts)
            _ = part.Kind switch
            {
                PartKind.Placeholder => compiled.Append(CompiledText.Placeholder)
                    .Append((char)(CompiledText.FirstPosition + message.PositionOf(message.Arg(part.Value)!))),
                PartKind.LeftToRight => compiled.Append(CompiledText.LeftToRight).Append(part.Value).Append(CompiledText.EndOfIsolate),
                PartKind.RightToLeft => compiled.Append(CompiledText.RightToLeft).Append(part.Value).Append(CompiledText.EndOfIsolate),
                PartKind.Key => compiled.Append(CompiledText.Key).Append(part.Value).Append(CompiledText.EndOfKey),
                _ => compiled.Append(part.Value),
            };
        return compiled.ToString();
    }

    private static CatalogFlags FlagsOf(Language language) =>
        (language.RightToLeft ? CatalogFlags.RightToLeft : 0)
        | (language.State == LanguageState.Reviewed ? CatalogFlags.Reviewed : 0)
        | (language.State == LanguageState.Test ? CatalogFlags.Test : 0);

    // In the order that MessageLayout.Slot counts them.
    private static IEnumerable<(MessageText Text, SlotState State)> Slots(SourceMessage message, Language language, Translation translation)
    {
        var members = message.Select is null ? NoChoice : message.Select.Members;
        var categories = message.Plural is null ? NoChoice : language.Plural;
        IReadOnlyList<int?> steps = message.Steps == 0 ? [null] : [.. Enumerable.Range(1, message.Steps)];
        foreach (string? member in members)
            foreach (string? category in categories)
                foreach (int? step in steps)
                {
                    // Only "one" and "other" have an English text. The runtime takes a missing plural text from the English
                    // catalog, by the English rule; the copy here serves where that catalog cannot be read.
                    var english = message.Text(member, category is null or One ? category : Other, step);
                    yield return language.State == LanguageState.Source || message.English ? (english, SlotState.Reviewed)
                        : translation(message, member, category, step) ?? (english, SlotState.Missing);
                }
    }
}
