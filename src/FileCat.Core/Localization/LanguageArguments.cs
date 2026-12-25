namespace FileCat.Core.Localization;

/// <summary>
/// The option <c>--ui-language</c>. Each entry point takes it from one place of its command line alone, so that no path and
/// no other option's value is read as a language.
/// </summary>
public static class LanguageArguments
{
    [Technical]
    public const string Option = "--ui-language";

    /// <summary>Takes <c>--ui-language ID</c> or <c>--ui-language=ID</c> out of the arguments if it stands in its place.</summary>
    /// <param name="args">The arguments without the program's name.</param>
    /// <param name="slot">The index at which the option may stand. Anywhere else it is an argument like any other.</param>
    /// <returns>
    /// The ID as it was typed, or null, and the arguments without the option. Invalid is true when the option has no value or
    /// stands there twice: then it chooses no language, and is taken out all the same.
    /// </returns>
    public static (string? Id, string[] Remaining, bool Invalid) Take(ReadOnlySpan<string> args, int slot)
    {
        string? id = null;
        bool invalid = false;
        int next = slot;
        while (next < args.Length)
        {
            string? value;
            bool isRepeated = next > slot;
            if (args[next] == Option)
            {
                next++;
                value = next < args.Length && args[next].Length > 0 && !args[next].StartsWith("--", StringComparison.Ordinal) ? args[next++] : null;
            }
            else if (args[next].StartsWith(Option + "=", StringComparison.Ordinal)) value = args[next++][(Option.Length + 1)..];
            else break;
            invalid |= isRepeated || string.IsNullOrEmpty(value);
            id = value;
        }
        return next == slot
            ? (null, args.ToArray(), false)
            : (invalid ? null : id, [.. args[..slot], .. args[next..]], invalid);
    }

    /// <summary>
    /// What starts another process of FileCat in the language of this one. It is empty when this process is in English only
    /// because no other language fits: the other one would take "en" for a choice and ask Windows for English texts too.
    /// </summary>
    public static string[] ForChild() => Loc.Decision is { IsFallback: false } decision ? [Option, decision.Language.Id] : [];
}
