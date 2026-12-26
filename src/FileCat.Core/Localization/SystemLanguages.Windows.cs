// l10n-file: technical (the localization runtime itself: names in the Windows Registry)
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FileCat.Core.Localization;

internal static unsafe partial class SystemLanguages
{
    private const uint LanguageNames = 0x8;       // MUI_LANGUAGE_NAME: "cs-CZ" and not "0405"
    private const uint ListOfStrings = 0x20;      // RRF_RT_REG_MULTI_SZ
    private const nint CurrentUser = unchecked((int)0x80000001);
    private const int MoreData = 234;

    /// <summary>
    /// The list of the Settings app, then the languages that Windows itself is shown in. An administrator can set those apart,
    /// and only the list has every language of the person.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static string[] ReadWindows() => OfWindows(ReadLanguageList(), ReadDisplayLanguages());

    /// <summary>
    /// Asks Windows for its own texts in a language, for this process alone; null takes that back. Where Windows does not have
    /// the language, its texts stay as they are.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static void SetForProcess(string? tag)
    {
        fixed (char* list = tag is null ? null : tag + "\0") SetProcessPreferredUILanguages(LanguageNames, list, out _); // The list ends with a second zero.
    }

    /// <param name="list">The value of the registry: texts that each end with a zero.</param>
    /// <param name="display">What the API has returned, in the same form.</param>
    internal static string[] OfWindows(string? list, string? display)
    {
        string[] chosen = Tags(list), shown = Tags(display);
        var all = new string[chosen.Length + shown.Length];
        chosen.CopyTo(all, 0);
        int count = chosen.Length;
        foreach (string tag in shown)
            if (!IsIn(chosen, tag)) all[count++] = tag;
        return all[..count];

        static bool IsIn(string[] tags, string wanted)
        {
            foreach (string tag in tags)
                if (tag.Equals(wanted, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static string[] Tags(string? texts) => (texts ?? "").Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    [SupportedOSPlatform("windows")]
    private static string? ReadLanguageList()
    {
        char[] buffer = new char[512];
        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint bytes = (uint)buffer.Length * sizeof(char);
            int error;
            fixed (char* key = @"Control Panel\International\User Profile", name = "Languages", texts = buffer)
                error = RegGetValue(CurrentUser, key, name, ListOfStrings, 0, texts, ref bytes);
            if (error == 0) return new string(buffer, 0, (int)bytes / sizeof(char));
            if (error != MoreData) return null;
            buffer = new char[bytes / sizeof(char) + 1];
        }
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static string? ReadDisplayLanguages()
    {
        char[] buffer = new char[256];
        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint length = (uint)buffer.Length;
            fixed (char* texts = buffer)
                if (GetUserPreferredUILanguages(LanguageNames, out _, texts, ref length)) return new string(buffer, 0, (int)length);
            if (length <= (uint)buffer.Length) return null; // It has failed for another reason than the room.
            buffer = new char[length];
        }
        return null;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "RegGetValueW")]
    private static partial int RegGetValue(nint key, char* subkey, char* value, uint kinds, nint kind, char* data, ref uint bytes);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetUserPreferredUILanguages(uint kinds, out uint count, char* texts, ref uint length);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessPreferredUILanguages(uint kinds, char* texts, out uint count);
}
