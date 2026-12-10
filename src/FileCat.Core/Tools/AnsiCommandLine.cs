using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FileCat.Core.Tools;

/// <summary>
/// How a program that reads its command line in the Windows ANSI code page receives a character (H-19, review round 5).
/// Windows converts the command line with its best-fit table, so a letter the code page lacks may arrive as ASCII
/// punctuation: in code page 1252, U+02BC as ', U+02CB as a backquote, U+01C0 as | and U+02BA as ". Such a character
/// splits or ends words for that program, or turns a name into code.
/// </summary>
internal static partial class AnsiCommandLine
{
    /// <summary>The ASCII character that <paramref name="c"/> becomes in the ANSI code page by best fit; null where it is
    /// ASCII itself, held by the code page as it is, or has no mapping.</summary>
    [SupportedOSPlatform("windows")]
    internal static unsafe char? BestFit(char c)
    {
        if (c < 0x80 || char.IsSurrogate(c)) return null;
        byte* bytes = stackalloc byte[8];
        int usedDefault = 0;
        int length = WideCharToMultiByte(0, 0, &c, 1, bytes, 8, null, &usedDefault);
        return length == 1 && usedDefault == 0 && bytes[0] < 0x80 ? (char)bytes[0] : null;
    }

    /// <summary>kernel32's WideCharToMultiByte, with code page 0 (CP_ACP) and no flags, as Windows converts a command line
    /// for a program's ANSI main.</summary>
    [LibraryImport("kernel32.dll")]
    private static unsafe partial int WideCharToMultiByte(uint codePage, uint flags, char* wide, int wideLength, byte* multi,
        int multiLength, byte* defaultChar, int* usedDefault);
}
