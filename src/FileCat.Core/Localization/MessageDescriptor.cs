using FileCat.Core.Commands;

namespace FileCat.Core.Localization;

/// <summary>
/// What a stored reference to a message is checked against (<c>docs/design/localization/CATALOG_FORMAT.md</c> §10.2). Only a
/// deferred message has one.
/// </summary>
/// <param name="Id">The ID without a member, for example "Core.JobTitles.CopyName".</param>
/// <param name="Plural">The position of the number that chooses the plural form, or -1.</param>
/// <param name="Signature">A hash of the values' names and types. A message that takes other values has another one.</param>
internal sealed record MessageDescriptor(string Id, int Message, int Plural, string Signature, IReadOnlyList<ArgumentDescriptor> Args)
{
    private const int NoPlural = 255;
    private const int SignatureLength = 32;

    /// <summary>The members that the message has texts for; empty for a message without a selector.</summary>
    public string[] Members => Args.FirstOrDefault(a => a.Kind == PlaceholderKind.Enum)?.Members ?? [];

    /// <summary>The descriptors of a component by their IDs, or null for a table that is damaged.</summary>
    /// <param name="messages">The number of the component's messages.</param>
    public static IReadOnlyDictionary<string, MessageDescriptor>? Read(ReadOnlySpan<byte> table, int messages)
    {
        var descriptors = new Dictionary<string, MessageDescriptor>();
        var reader = new ByteReader(table, 0, table.Length);
        for (int count = reader.Int32(); count > 0 && !reader.Failed; count--)
        {
            string id = reader.Text();
            int message = reader.Int32(), plural = reader.Byte();
            reader.Byte(); // the number of width steps, which a stored text does not keep
            string signature = Convert.ToHexStringLower(reader.Raw(SignatureLength));
            var args = new ArgumentDescriptor[reader.Byte()];
            for (int i = 0; i < args.Length; i++) args[i] = ArgumentDescriptor.Read(ref reader);
            reader.Failed |= (uint)message >= (uint)messages || plural != NoPlural && plural >= args.Length
                || !descriptors.TryAdd(id, new MessageDescriptor(id, message, plural == NoPlural ? -1 : plural, signature, args));
        }
        return reader.Failed || reader.Position != table.Length ? null : descriptors;
    }
}

/// <summary>One placeholder: its type and the options of its value.</summary>
internal sealed record ArgumentDescriptor(PlaceholderKind Kind, byte Style, int Max)
{
    /// <summary>An enum's members in the order of the message's texts.</summary>
    public string[] Members { get; private init; } = [];

    /// <summary>The keys that the catalog names; empty when the caller passes one.</summary>
    public KeyChord[] Chords { get; private init; } = [];

    public string? CommandId { get; private init; }

    /// <summary>The value is in the catalog, so a stored text does not hold it.</summary>
    public bool IsFixed => Chords.Length > 0 || CommandId is not null;

    public static ArgumentDescriptor Read(ref ByteReader reader)
    {
        int kind = reader.Byte();
        byte style = (byte)reader.Byte();
        int max = reader.UInt16();
        if (kind >= PlaceholderType.All.Count || style != 0 && PlaceholderType.Of((PlaceholderKind)kind).StyleName(style) is null)
        {
            reader.Failed = true;
            return new ArgumentDescriptor(default, 0, 0);
        }
        var type = PlaceholderType.Of((PlaceholderKind)kind);
        var argument = new ArgumentDescriptor(type.Kind, style, max == 0 ? type.Max : max);
        switch (type.Kind)
        {
            case PlaceholderKind.Enum: return argument with { Members = reader.Texts() };
            case PlaceholderKind.Command: return argument with { CommandId = reader.Text() };
            case PlaceholderKind.Key:
                var chords = new List<KeyChord>();
                foreach (string text in reader.Texts())
                {
                    reader.Failed |= !KeyNames.TryChord(text, out var chord);
                    chords.Add(chord);
                }
                return argument with { Chords = [.. chords] };
            default: return argument;
        }
    }
}
