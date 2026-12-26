using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using FileCat.Core.Localization;

namespace FileCat.Terminal.Tests;

/// <summary>One text of a fixture catalog. <c>{0}</c> is the first value, and <c>{key:Enter}</c> is a key that the text writes out.</summary>
internal readonly record struct FixtureText(string Text, MessageFlags Flags = MessageFlags.None, bool IsMissing = false);

/// <summary>
/// Compiled catalogs that a test makes (<c>docs/design/localization/CATALOG_FORMAT.md</c> §10): a table of a few texts in one
/// language, and a copy of one of FileCat's own catalogs with other words for some messages.
/// </summary>
internal sealed class FixtureTexts
{
    private readonly MessageTable _table;

    /// <summary>Messages without a selector, a plural and width steps. A text that is missing in the language is shown in English.</summary>
    internal FixtureTexts(UiLanguage language, params FixtureText[] texts)
    {
        byte[] hash = new byte[CatalogFormat.ShapeHashLength];
        byte[] layout = [.. texts.SelectMany(text => new byte[] { 1, 0, 1, (byte)text.Flags })];
        _table = MessageTable.ForTest("FileCat.Fixture", new Dictionary<string, byte[]>
        {
            [language.Id] = Compile(language, texts, hash),
            [LanguageRegistry.English.Id] = Compile(LanguageRegistry.English, texts, hash),
        }, hash, layout, new byte[4]);
    }

    /// <summary>One of the texts, by its place in the list, with its values.</summary>
    internal LocalizedText Of(int text, params ReadOnlySpan<MessageArg> args) => Loc.Defer(_table, text, 0, 0, false, 0, args);

    private static byte[] Compile(UiLanguage language, FixtureText[] texts, byte[] hash)
    {
        using var catalog = new MemoryStream();
        using var writer = new BinaryWriter(catalog);
        byte[] id = Encoding.ASCII.GetBytes(language.Id);
        writer.Write(CatalogFormat.Magic);
        writer.Write((ushort)CatalogFormat.Version);
        writer.Write((ushort)(language.IsRightToLeft ? CatalogFlags.RightToLeft : CatalogFlags.None));
        writer.Write(hash);
        writer.Write(texts.Length);
        writer.Write(texts.Length);
        writer.Write((ushort)id.Length);
        writer.Write(id);
        Align();
        for (int i = 0; i <= texts.Length; i++) writer.Write(i);
        foreach (var text in texts) writer.Write((byte)(text.IsMissing ? SlotState.Missing : SlotState.Reviewed));
        Align();
        byte[][] compiled = [.. texts.Select(text => Encoding.UTF8.GetBytes(Marked(text.Text)))];
        int offset = 0;
        foreach (byte[] text in compiled)
        {
            writer.Write(offset);
            offset += text.Length;
        }
        writer.Write(offset);
        foreach (byte[] text in compiled) writer.Write(text);
        return catalog.ToArray();

        void Align()
        {
            while (catalog.Length % 4 != 0) writer.Write((byte)0);
        }
    }

    /// <summary>The marks that the compiler of the catalogs writes for a value and for a key.</summary>
    private static string Marked(string text)
    {
        var marked = new StringBuilder();
        for (int i = 0; i < text.Length; i++)
        {
            int end = text[i] == '{' ? text.IndexOf('}', i) : -1;
            if (end < 0)
            {
                marked.Append(text[i]);
                continue;
            }
            string inside = text[(i + 1)..end];
            if (inside.StartsWith("key:", StringComparison.Ordinal)) marked.Append(CompiledText.Key).Append(inside, 4, inside.Length - 4).Append(CompiledText.EndOfKey);
            else marked.Append(CompiledText.Placeholder).Append((char)(CompiledText.FirstPosition + int.Parse(inside, System.Globalization.CultureInfo.InvariantCulture)));
            i = end;
        }
        return marked.ToString();
    }

    /// <summary>A resource of the assembly that has <paramref name="type"/>, for example its English catalog.</summary>
    internal static byte[] Resource(Type type, string name)
    {
        using var stream = type.Assembly.GetManifestResourceStream(name) ??
            throw new InvalidOperationException($"{type.Assembly.GetName().Name} has no resource {name}.");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>The position of a message in its component's index, by the name that the index gives it.</summary>
    internal static int Position(Type index, string message) =>
        (int)(index.GetField(message, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public) ??
            throw new ArgumentException($"{index} has no message {message}.", nameof(message))).GetRawConstantValue()!;

    /// <summary>
    /// A compiled catalog with other texts for some of its messages. The texts of one message stand in the order of its slots.
    /// Values are written as in <see cref="FixtureText"/>.
    /// </summary>
    /// <param name="othersAreMissing">All other texts are the English ones, and say that they are.</param>
    internal static byte[] With(byte[] catalog, IReadOnlyDictionary<int, string[]> texts, bool othersAreMissing = false)
    {
        int messages = At(40), slots = At(44), firstSlots = Aligned(CatalogFormat.HeaderLength + BinaryPrimitives.ReadUInt16LittleEndian(catalog.AsSpan(48)));
        int states = firstSlots + 4 * (messages + 1), offsets = Aligned(states + slots), oldTexts = offsets + 4 * (slots + 1);
        var bySlot = new Dictionary<int, byte[]>();
        foreach (var (message, own) in texts)
            for (int i = 0; i < own.Length; i++) bySlot.Add(At(firstSlots + 4 * message) + i, Encoding.UTF8.GetBytes(Marked(own[i])));
        using var changed = new MemoryStream();
        using var body = new MemoryStream();
        changed.Write(catalog, 0, offsets);
        for (int slot = 0; slot <= slots; slot++)
        {
            byte[] offset = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(offset, (int)body.Length);
            changed.Write(offset);
            if (slot == slots) break;
            int start = At(offsets + 4 * slot);
            body.Write(bySlot.TryGetValue(slot, out byte[]? other) ? other : catalog.AsSpan(oldTexts + start, At(offsets + 4 * (slot + 1)) - start));
        }
        body.WriteTo(changed);
        byte[] result = changed.ToArray();
        if (othersAreMissing)
            for (int slot = 0; slot < slots; slot++)
                if (!bySlot.ContainsKey(slot)) result[states + slot] = (byte)SlotState.Missing;
        return result;

        int At(int position) => BinaryPrimitives.ReadInt32LittleEndian(catalog.AsSpan(position));

        static int Aligned(int position) => (position + 3) & ~3;
    }
}
