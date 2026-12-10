namespace FileCat.Terminal;

/// <summary>
/// One rule for destructive confirmations (M-44): an action that deletes, overwrites or replaces data without a
/// recoverable copy needs the verb shown typed, compared ordinally and without regard to case, then Enter. Every review in
/// scope says it in the same words: <c>delete</c> for permanent deletes (local, server, device, archive member, Registry,
/// copy cleanup, an archive recovery's retained previous version), <c>replace</c> for a Windows replace that deletes the
/// old file, <c>move</c>, <c>replace</c>, <c>rebase</c> or <c>discard</c> for archive rewrites, <c>finish</c> or
/// <c>rollback</c> for a hex-save journal, and <c>overwrite</c>, <c>create</c> or <c>discard</c> for a server file's
/// edit. A held or repeating key cannot type a word, so none of these proceeds on a bare letter.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    /// <summary>Whether <paramref name="typed"/> is exactly <paramref name="word"/>, in any case.</summary>
    private static bool Typed(string typed, string word) => string.Equals(typed, word, StringComparison.OrdinalIgnoreCase);

    /// <summary>The field's label, the same on every review: "Type delete > ".</summary>
    private static string TypeWordLabel(string word) => "Type " + word + " > ";

    /// <summary>What a refused Enter says, the same on every review.</summary>
    private static string TypeWordRefusal(string word, string action) => $"Type {word}, then press Enter, to {action}.";

    /// <summary>The rule shown on every review in scope.</summary>
    private static string TypeWordRule(string word) => $"This cannot be undone: type {word}, then press Enter.";

    /// <summary>The words of a hex-save journal's two outcomes.</summary>
    private const string FinishWord = "finish", RollbackWord = "rollback";

    /// <summary>Which hex-save outcome the typed text asks for: finish (false), roll back (true), or neither (null).</summary>
    private static bool? TypedHexOutcome(string typed) =>
        Typed(typed, FinishWord) ? false : Typed(typed, RollbackWord) ? true : null;
}
