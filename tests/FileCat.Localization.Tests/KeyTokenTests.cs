extern alias tool;

using KeyTokens = tool::FileCat.Localization.Tool.KeyTokens;

namespace FileCat.Localization.Tests;

/// <summary>What names a key in an English text (<c>CONVERSION_RULES.md</c> §8.3, "Key tokens").</summary>
public sealed class KeyTokenTests
{
    /// <param name="keys">The tokens that name keys, and with a question mark those that a person decides.</param>
    [Theory]
    [InlineData("Enter a name", "")]
    [InlineData("Press Enter", "Enter")]
    [InlineData("Enter or F3", "Enter F3")]
    [InlineData("Home folder", "")]
    [InlineData("Home/End", "Home End")]
    [InlineData("Press the Enter key to go on.", "Enter")]
    [InlineData("Hold Shift+Tab, or use Up and Down.", "Shift+Tab Up Down")]
    [InlineData("F5 copies and Ctrl+Shift+F12 does not.", "F5 Ctrl+Shift+F12")]
    [InlineData("Esc goes back, PgDn goes on.", "Esc PgDn")]
    [InlineData("Num+ marks files.", "Num+")]
    [InlineData("Type Y to go on.", "Y")]
    [InlineData("Answer Y/N", "Y N")]
    [InlineData("Plan B is ready.", "")]
    [InlineData("The device reported a hardware or I/O error.", "")]
    [InlineData("The Up-to-date files are left out.", "")]
    [InlineData("Look at the end of the space.", "")]
    [InlineData("SF5 and F55 are no keys.", "")]
    [InlineData("Left, Right", "Left? Right?")]
    [InlineData("Tab", "Tab?")]
    public void Key_token_rule(string text, string keys) => Assert.Equal(keys, Found(text, isHint: false));

    [Theory]
    [InlineData("Enter Open   Tab Other panel   Esc Back", "Enter Tab Esc")]
    [InlineData("Type a name   Enter Create", "Enter")]
    // "A" may be an article here, so that a person decides.
    [InlineData("A folder   Esc Back", "A? Esc")]
    [InlineData("D Discard   K Keep", "D K")]
    [InlineData("Copy this End   Esc Back", "End? Esc")]
    public void Item_of_a_row_begins_with_its_key(string text, string keys) => Assert.Equal(keys, Found(text, isHint: true));

    private static string Found(string text, bool isHint) => string.Join(' ', KeyTokens.Find(text, isHint).Select(t => t.Decision.ToString() switch
    {
        "Key" => t.Text,
        "Ambiguous" => t.Text + "?",
        _ => "",
    }).Where(t => t.Length > 0));
}
