using FileCat.Core.Localization;

namespace FileCat.App.Controls;

/// <summary>What a screen reader is told of a text that a window shows.</summary>
internal static class AccessibleText
{
    /// <summary>The text of a menu or a button as a name: without the mark of its access key and without direction marks.</summary>
    [DisplayText]
    public static string From([DisplayText] string text) => AccessKeys.Strip(TextDirection.StripIsolates(text));
}
