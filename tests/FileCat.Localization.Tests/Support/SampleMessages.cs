extern alias tool;

using FileCat.Core.Localization;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests.Support;

/// <summary>The messages of one test class, compiled once for all its tests. Their area is <c>Sample</c>.</summary>
internal sealed class SampleMessages
{
    private readonly FixtureCatalogs _catalogs;

    /// <param name="messages">The entries of a source catalog.</param>
    /// <param name="translations">As <see cref="TestTranslations"/> takes them, without the area.</param>
    public SampleMessages(string messages, params (string Language, string Text, string Translation)[] translations)
    {
        using var repository = new FixtureRepository();
        repository.WriteMessages(messages);
        _catalogs = new FixtureCatalogs(repository, translations: new TestTranslations(translations.Select(t => t with { Text = "Sample." + t.Text })).Of);
        Table = _catalogs.Table();
    }

    public MessageTable Table { get; }

    /// <summary>A language of the fixture's list, which has the class's translations and English values.</summary>
    public UiLanguage Language(string id) => _catalogs.Language(id);

    /// <summary>The message without a choice of its text, as an accessor makes it.</summary>
    /// <param name="args">One value per entry of the message's <c>args</c>.</param>
    public LocalizedText Text(string message, params ReadOnlySpan<MessageArg> args) => Text(message, 0, null, 0, args);

    /// <param name="variant">The position of the selector's member, or 0.</param>
    /// <param name="count">The number that chooses the plural form, or null for a message without one.</param>
    public LocalizedText Text(string message, int variant, long? count, int step, params ReadOnlySpan<MessageArg> args) =>
        Loc.Defer(Table, _catalogs.Message(message), variant, count ?? 0, count is not null, step, args);

    /// <summary>The same table made anew, as another process has it.</summary>
    public MessageTable NewTable() => _catalogs.Table();
}
