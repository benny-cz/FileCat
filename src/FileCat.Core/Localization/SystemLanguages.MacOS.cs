using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FileCat.Core.Localization;

internal static unsafe partial class SystemLanguages
{
    [Technical]
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    /// <summary>The list of System Settings, or the language that a person has set there for FileCat alone.</summary>
    [SupportedOSPlatform("macos")]
    private static string[] ReadMacOS()
    {
        nint list = CFLocaleCopyPreferredLanguages();
        if (list == 0) return [];
        try
        {
            return OfMacOS((int)CFArrayGetCount(list), i => TextOf(CFArrayGetValueAtIndex(list, i)));
        }
        finally
        {
            CFRelease(list);
        }
    }

    /// <param name="count">The length of the system's array.</param>
    /// <param name="item">Reads an item of the array; null for one that is no text.</param>
    internal static string[] OfMacOS(int count, Func<int, string?> item)
    {
        var tags = new string[count];
        int read = 0;
        for (int i = 0; i < count; i++)
            if (item(i) is { Length: > 0 } tag) tags[read++] = tag;
        return tags[..read];
    }

    private static string? TextOf(nint text)
    {
        if (text == 0) return null;
        char[] characters = new char[CFStringGetLength(text)];
        fixed (char* first = characters) CFStringGetCharacters(text, new TextRange(0, characters.Length), first);
        return new string(characters);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct TextRange(nint Location, nint Length);

    [LibraryImport(CoreFoundation)]
    private static partial nint CFLocaleCopyPreferredLanguages();

    [LibraryImport(CoreFoundation)]
    private static partial nint CFArrayGetCount(nint array);

    [LibraryImport(CoreFoundation)]
    private static partial nint CFArrayGetValueAtIndex(nint array, nint index);

    [LibraryImport(CoreFoundation)]
    private static partial nint CFStringGetLength(nint text);

    [LibraryImport(CoreFoundation)]
    private static partial void CFStringGetCharacters(nint text, TextRange range, char* buffer);

    [LibraryImport(CoreFoundation)]
    private static partial void CFRelease(nint value);
}
