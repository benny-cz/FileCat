using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FileCat.Localization.Probe;

/// <summary>The languages that this process has asked Windows for, in place of the account's.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class WindowsLanguages
{
    private const uint LanguageNames = 0x8; // MUI_LANGUAGE_NAME: "cs-CZ" and not "0405"

    public static string[] OfProcess()
    {
        char* list = stackalloc char[512];
        uint length = 512;
        if (!GetProcessPreferredUILanguages(LanguageNames, out _, list, ref length)) throw new Win32Exception();
        return new string(list, 0, (int)length).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessPreferredUILanguages(uint kinds, out uint count, char* texts, ref uint length);
}
