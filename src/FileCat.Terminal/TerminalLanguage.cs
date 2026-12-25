using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.Terminal;

/// <summary>Why a terminal cannot show a language.</summary>
internal enum CannotShowReason
{
    /// <summary>It gets ASCII only.</summary>
    NotUtf8,

    /// <summary>The language is written from right to left, and FileCat has not been seen to control the order of this terminal's cells.</summary>
    RightToLeftNotChecked,
}

/// <summary>The terminals that FileCat recognizes by their own variable and in which its right-to-left text was checked.</summary>
[Flags]
internal enum RightToLeftTerminals { None = 0, WindowsTerminal = 1, Vte = 2 }

/// <summary>
/// Which languages this terminal can show (<c>docs/design/localization/UI_AND_PLATFORMS.md</c> §5.5). It asks nothing that the
/// terminal answers only later, for the language is chosen before the first frame.
/// </summary>
internal static class TerminalLanguage
{
    internal static bool CanShow(UiLanguage language) => Reason(language) is null;

    /// <summary>Why this session cannot show a language, or null when it can. The look has to be started.</summary>
    internal static CannotShowReason? Reason(UiLanguage language) => Reason(language, TerminalText.AsciiOnly, TerminalText.RightToLeft,
        Environment.GetEnvironmentVariable, ProcessAuthority.IsElevatedOrRoot, TerminalModes.CheckedForRightToLeft);

    internal static CannotShowReason? Reason(UiLanguage language, bool asciiOnly, RightToLeftNames names, Func<string, string?> env,
        bool elevatedOrRoot, RightToLeftTerminals checkedTerminals)
    {
        if (language.State == LanguageState.Source) return null;
        if (asciiOnly) return CannotShowReason.NotUtf8;
        return language.IsRightToLeft && !TerminalModes.RightToLeftInterface(env, names, elevatedOrRoot, checkedTerminals)
            ? CannotShowReason.RightToLeftNotChecked : null;
    }
}
