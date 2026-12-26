using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>
/// The messages of one component in the order of its generated index, and what the index says about them
/// (<c>CATALOG_FORMAT.md</c> §10). Nothing here depends on a language, so a new language changes no index.
/// </summary>
internal sealed class ComponentIndex
{
    private readonly List<MessageLayout> _layouts;

    /// <param name="catalogs">The component's areas in the order of their file names.</param>
    public ComponentIndex(string component, IReadOnlyList<SourceCatalog> catalogs)
    {
        Component = component;
        Messages = [.. catalogs.SelectMany(c => c.Messages)];
        _layouts = [.. Messages.Select(LayoutOf)];
        Layouts = [.. _layouts.SelectMany(l => l.ToBytes())];
        ShapeHash = SHA256.HashData(Encoding.UTF8.GetBytes(ShapeOf(Messages)));
        Descriptors = DescriptorWriter.Write(Messages);
    }

    public string Component { get; }
    public IReadOnlyList<SourceMessage> Messages { get; }

    /// <summary>The hash that a catalog and the index it was compiled with have in common.</summary>
    public byte[] ShapeHash { get; }

    /// <summary>Four bytes per message.</summary>
    public byte[] Layouts { get; }

    /// <summary>What the runtime needs to render a stored reference to a message.</summary>
    public byte[] Descriptors { get; }

    public MessageLayout Layout(int message) => _layouts[message];

    private static MessageLayout LayoutOf(SourceMessage message)
    {
        var flags = MessageFlags.None;
        if (message.Sides) flags |= MessageFlags.Sides;
        if (message.English) flags |= MessageFlags.English;
        if (message.Role is "accessibleName" or "accessibleHelp" or "announcement") flags |= MessageFlags.Spoken;
        if (message.Role is "proposedName" or "typedWord" or "keywords") flags |= MessageFlags.Unmarked;
        if (message.Mnemonics.Count > 0) flags |= MessageFlags.Mnemonics;
        if (message.Role is "hint") flags |= MessageFlags.Keys;
        else if (message.Safety || message.Role is "question" or "dialogBody") flags |= MessageFlags.ReadBeforeActing;
        return new MessageLayout(message.Select?.Members.Count ?? 1, message.Plural is not null, Math.Max(message.Steps, 1), flags);
    }

    private static string ShapeOf(IEnumerable<SourceMessage> messages)
    {
        var shape = new StringBuilder();
        foreach (var message in messages.OrderBy(m => m.Id, StringComparer.Ordinal))
        {
            Line(message.Id);
            foreach (string member in message.Select?.Members ?? []) Line($"s:{member}");
            if (message.Plural is not null) Line("p");
            if (message.Steps > 0) Line("k:" + message.Steps.ToString(CultureInfo.InvariantCulture));
            foreach (var arg in message.Args) Line($"a:{arg.Name}:{PlaceholderType.Of(arg.Kind).Name}");
        }
        return shape.ToString();

        void Line(string text) => shape.Append(text).Append('\n');
    }
}
