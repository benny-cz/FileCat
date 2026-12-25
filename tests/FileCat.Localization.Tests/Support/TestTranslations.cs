extern alias tool;

using tool::FileCat.Localization.Tool;
using CompiledState = tool::FileCat.Core.Localization.SlotState;

namespace FileCat.Localization.Tests.Support;

/// <summary>The texts that a test gives to other languages. A message without one is in English there.</summary>
/// <param name="texts">
/// A language, the text that is translated ("Units.Bytes.few", "Lists.ListAndTwo[other]") and its translation as a file of
/// <c>lang</c> would have it.
/// </param>
internal sealed class TestTranslations(IEnumerable<(string Language, string Text, string Translation)> texts)
{
    private readonly Dictionary<(string, string), string> _texts = texts.ToDictionary(t => (t.Language, t.Text), t => t.Translation);

    public Translation Of(string language) => (message, member, category, _) =>
        _texts.TryGetValue((language, message.Catalog.Area + "." + message.Name + (member is null ? "" : $"[{member}]") + (category is null ? "" : $".{category}")), out string? text)
            ? (MessageText.Parse(text), CompiledState.Reviewed)
            : null;
}
