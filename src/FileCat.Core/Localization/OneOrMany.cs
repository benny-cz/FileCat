namespace FileCat.Core.Localization;

/// <summary>
/// The selector of a text that depends on a number without showing it ("This item…", "These items…"). A plural category is
/// not a number: the category "one" of Russian holds 21 too.
/// </summary>
public enum OneOrMany { One, Many }

public static class Count
{
    /// <summary><see cref="Localization.OneOrMany.One"/> for exactly 1.</summary>
    public static OneOrMany OneOrMany(long n) => n == 1 ? Localization.OneOrMany.One : Localization.OneOrMany.Many;
}
