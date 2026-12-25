namespace FileCat.Localization.Tool;

/// <summary>
/// What a drafter is told about a role: what such a text is, and how the English one is written (<c>TRANSLATION_GUIDE.md</c>
/// §4, whose table this is).
/// </summary>
internal static class RoleNotes
{
    private static readonly (string[] Roles, string What, string Convention)[] s_rows =
    [
        (["button", "choice"], "A button, a check box, a radio button, a list choice", "Sentence case; no final period; a verb for an action"),
        (["menuHeader", "menuItem", "commandTitle", "keyBar"], "Menu texts, command names, function-key labels",
            "Sentence case; \"…\" at the end when the command asks for more before it acts; keyBar labels are one short word"),
        (["commandDescription", "tooltip", "accessibleHelp", "help"], "Explains what something does",
            "Full sentences with final period; a tooltip takes the final punctuation of its English text, which often has none"),
        (["title", "label", "column", "inspectorLabel", "placeholderText"],
            "Names of things on screen. The title of an operation (\"Copy 5 items to D:\\Backup\") names what the operation does and takes the form a language gives the title of an action",
            "Sentence case; no final period. A label keeps a colon where the English text has one, in the language's own spacing; where FileCat joins a label and a value itself, the label has none"),
        (["inspectorValue"], "A value in an inspector row", "As short as the fact allows; no final period"),
        (["status", "notification", "announcement"], "What happened or is happening", "Full sentences with final period; a progress text may end with \"…\""),
        (["dialogBody", "question"], "The text of a dialog", "Full sentences; a question ends with a question mark and can be answered by the buttons"),
        (["error"], "What went wrong", "A full sentence that names what FileCat could not do and, where known, why; no blame, no \"please\""),
        (["report"], "A line of a report", "Label-like or a full sentence, as the English is"),
        (["accessibleName"], "What a screen reader says for a control", "A noun phrase; no final period; no \"button\" or \"list\" (the screen reader adds the control type)"),
        (["hint"], "A terminal row of keys and actions", "Key first, then one or two words; no period"),
        ([TypedWords.Role], "A word the user must type to confirm", "Lower case; typeable without an input method"),
        (["proposedName"], "A name FileCat proposes for a file or an item", "A valid file name: no \\ / : * ? \" < > |, no final period or space"),
        (["keywords"], "Search words for a command, separated by ;", "Lower case; add the words a user of your language would type, including common English ones"),
        (["consoleHelp"], "Text printed in a terminal before the screen starts", "Plain sentences; option names stay as they are"),
        (["installer", "native", "system"], "Setup pages, start-up refusals, texts in system files",
            "Full sentences. Installer and system texts appear before a user can choose a language, so a language's are shipped only once they are reviewed. A native program shows its texts only in the language that the user chose, so those ship with the language like its other drafts"),
    ];

    private static readonly Dictionary<string, string> s_byRole = s_rows.SelectMany(r => r.Roles.Select(role => (role, Text: $"{r.What}. {r.Convention}."))).ToDictionary(r => r.role, r => r.Text, StringComparer.Ordinal);

    public static string Of(string role) => s_byRole[role];
}
