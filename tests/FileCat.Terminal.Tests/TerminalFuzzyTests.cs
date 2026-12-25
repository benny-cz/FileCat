namespace FileCat.Terminal.Tests;

/// <summary>The Actions menu's fuzzy filter (I-08): letters in order, ranked by word starts and closeness, ties in order.</summary>
public sealed class TerminalFuzzyTests
{
    [Fact]
    public void Letters_match_in_order_ignoring_case_and_spaces()
    {
        Assert.NotNull(TerminalFuzzy.Score("prop", "A Read local entry properties"));
        Assert.NotNull(TerminalFuzzy.Score("RLE", "A Read local entry properties"));
        Assert.NotNull(TerminalFuzzy.Score("copy path", "Ctrl+Shift+C Copy the path to the system clipboard"));
        Assert.Null(TerminalFuzzy.Score("porp", "properties"));
        Assert.Null(TerminalFuzzy.Score("xyz", "Find files"));
        Assert.Null(TerminalFuzzy.Score("too long for it", "short"));
        Assert.Equal(0, TerminalFuzzy.Score("  ", "anything"));
    }

    [Fact]
    public void Word_starts_and_close_letters_rank_first_and_ties_keep_their_order()
    {
        string[] entries =
        [
            "F3 View file",
            "F5 Review copy to TARGET",
            "Ctrl+W Close this tab (one stays per panel)",
            "Ctrl+Shift+C Copy the path to the system clipboard",
            "Alt+F5 Review a new archive in TARGET",
            "K Key capture: what each key sends here",
        ];
        // A key's name: both F5 entries match it alike, and keep their order.
        Assert.Equal(["F5 Review copy to TARGET", "Alt+F5 Review a new archive in TARGET"],
            TerminalFuzzy.Filter(entries, "f5", entry => entry));
        // Initials close together beat initials far apart.
        Assert.Equal("Ctrl+Shift+C Copy the path to the system clipboard", TerminalFuzzy.Filter(entries, "cp", entry => entry)[0]);
        // Contiguous words: "key cap" is Key capture.
        Assert.Equal("K Key capture: what each key sends here", TerminalFuzzy.Filter(entries, "key cap", entry => entry)[0]);
        // Nothing typed keeps every entry in order; nothing matching keeps none.
        Assert.Equal(entries, TerminalFuzzy.Filter(entries, "", entry => entry));
        Assert.Empty(TerminalFuzzy.Filter(entries, "qqq", entry => entry));
    }
}
