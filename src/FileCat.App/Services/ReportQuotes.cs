using System.Text.Json;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

/// <summary>Values that a report writes whole, between quotation marks and with the escapes of JSON, so that hidden characters stay exact.</summary>
internal static class ReportQuotes
{
    internal static LocalizedText Path(string path) => LocalizedText.Of(MessageArg.Path(PathValue.Local(path), quoted: true));

    /// <summary>An identity, a code or a text of another program. A value that is not there is the null of JSON.</summary>
    [return: Technical]
    internal static string Code([Technical] string? value) => JsonSerializer.Serialize(value);

    /// <summary>One of FileCat's own texts. JSON would write each mark that sets a name apart as six characters, so it holds none.</summary>
    internal static LocalizedText Text(LocalizedText text) => LocalizedText.Rendered(Quoted(text));

    [DisplayText]
    private static string Quoted(LocalizedText text) => JsonSerializer.Serialize(text.Render(Loc.Current.Bare));
}
