using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace FileCat.Core.Localization;

/// <summary>What the choice of the language and of the encoding of a console text depends on.</summary>
/// <param name="IsConsole">On Windows: the stream leads to a console and not into a file or another program.</param>
/// <param name="ConsoleOutputCodePage">On Windows: that of the console that the process belongs to; null without one.</param>
/// <param name="UnixUtf8">Elsewhere: the locale is a UTF-8 one.</param>
/// <param name="RightToLeft">The language of the interface is written from right to left, which few consoles can show.</param>
internal readonly record struct ConsoleState(bool Windows, bool IsConsole, int? ConsoleOutputCodePage, bool UnixUtf8, bool RightToLeft);

/// <summary>
/// What a program prints on the console while it has no screen: the answer to <c>--help</c>, a refusal, a question for a key.
/// The text is in the language of the interface where whoever reads the output can show it, and else in English
/// (<c>docs/design/localization/UI_AND_PLATFORMS.md</c> §5.7).
/// </summary>
public static partial class ConsoleText
{
    public enum Target { Out, Error }

    private const int StandardOutput = -11, StandardError = -12, Ascii = 20127, Utf8 = 65001;

    /// <summary>So many characters every Windows takes in one call.</summary>
    private const int ConsoleBlock = 8192;

    [Technical]
    private static readonly string[] s_localeVariables = ["LC_ALL", "LC_CTYPE", "LANG"];

    public static void WriteLine(Target target, LocalizedText text) => Write(target, text, Environment.NewLine);

    /// <summary>The same without a line end.</summary>
    public static void Write(Target target, LocalizedText text) => Write(target, text, "");

    /// <summary>Whether the first set one of LC_ALL, LC_CTYPE and LANG names a UTF-8 locale.</summary>
    public static bool UnixLocaleIsUtf8(Func<string, string?> env) => s_localeVariables.Select(env).FirstOrDefault(value => !string.IsNullOrEmpty(value)) is { } locale
        && (locale.Contains("UTF-8", StringComparison.OrdinalIgnoreCase) || locale.Contains("utf8", StringComparison.OrdinalIgnoreCase));

    /// <summary>The bytes of a text for a stream in this state.</summary>
    /// <param name="wide">They are UTF-16 for the console itself, whose code page plays no part then.</param>
    internal static byte[] Encode(LocalizedText text, in ConsoleState state, out bool wide)
    {
        wide = state is { Windows: true, IsConsole: true };
        string lineEnd = state.Windows ? "\r\n" : "\n";
        string english = Plain(text.ToEnglish(), lineEnd), shown = state.RightToLeft ? english : Plain(text.ToString(), lineEnd);
        if (wide) return Encoding.Unicode.GetBytes(shown);
        int codePage = state.Windows ? state.ConsoleOutputCodePage ?? Utf8 : state.UnixUtf8 ? Utf8 : Ascii;
        if (codePage == Utf8) return Encoding.UTF8.GetBytes(shown);
        // What reads a pipe decodes it with the console's code page. A Unix locale of another kind says nothing of the letters it has.
        var encoding = Strict(codePage);
        return state.Windows && BytesOf(shown, encoding) is { } bytes ? bytes : encoding.GetBytes(Substituted(english, encoding));
    }

    /// <summary>Writes after everything that <paramref name="earlier"/> still holds. A stream that is closed, or whose reader has gone, is ignored.</summary>
    internal static void Write(TextWriter earlier, Action write)
    {
        try
        {
            earlier.Flush();
            write();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // The runtime's own console writer keeps silent about it too.
        }
    }

    private static void Write(Target target, LocalizedText text, string end)
    {
        bool isError = target == Target.Error;
        byte[] bytes = Encode(text, StateOf(isError), out bool wide);
        Write(isError ? Console.Error : Console.Out, () =>
        {
            if (wide && OperatingSystem.IsWindows())
            {
                WriteToConsole(GetStdHandle(isError ? StandardError : StandardOutput), [.. MemoryMarshal.Cast<byte, char>(bytes), .. end]);
                return;
            }
            using var stream = isError ? Console.OpenStandardError() : Console.OpenStandardOutput();
            stream.Write([.. bytes, .. Encoding.ASCII.GetBytes(end)]);
        });
    }

    private static ConsoleState StateOf(bool isError)
    {
        bool rightToLeft = Loc.Language.IsRightToLeft;
        if (!OperatingSystem.IsWindows()) return new(Windows: false, IsConsole: false, null, UnixLocaleIsUtf8(Environment.GetEnvironmentVariable), rightToLeft);
        int codePage = (int)GetConsoleOutputCP();
        return new(Windows: true, IsConsole: !(isError ? Console.IsErrorRedirected : Console.IsOutputRedirected), codePage == 0 ? null : codePage, UnixUtf8: false, rightToLeft);
    }

    /// <summary>The text without what only a window needs: its isolates, and the spaces that keep a line together.</summary>
    private static string Plain(string text, string lineEnd) => TextDirection.StripIsolates(text).Replace((char)0x00A0, ' ').Replace((char)0x202F, ' ')
        .Replace("\n", lineEnd, StringComparison.Ordinal);

    /// <summary>The text with what a session in ASCII shows for the characters that the encoding lacks.</summary>
    private static string Substituted(string text, Encoding encoding)
    {
        var result = new StringBuilder(text.Length);
        foreach (var character in text.EnumerateRunes())
        {
            string own = character.ToString();
            result.Append(character.IsAscii || BytesOf(own, encoding) is not null ? own : character.Value switch
            {
                '…' => "...",
                '“' or '”' or '„' => "\"",
                '‘' or '’' or '‚' => "'",
                '–' or '—' => "-",
                _ => "?",
            });
        }
        return result.ToString();
    }

    /// <summary>The text in the encoding, or null where the encoding lacks a character of it.</summary>
    private static byte[]? BytesOf(string text, Encoding strict)
    {
        try { return strict.GetBytes(text); }
        catch (EncoderFallbackException) { return null; }
    }

    /// <summary>The code page, which refuses a character that it lacks; ASCII, which each of them holds, for one that .NET does not know.</summary>
    private static Encoding Strict(int codePage)
    {
        var (encoder, decoder) = (EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        try { return CodePagesEncodingProvider.Instance.GetEncoding(codePage, encoder, decoder) ?? Encoding.GetEncoding(codePage, encoder, decoder); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return Encoding.GetEncoding(Ascii, encoder, decoder); }
    }

    [SupportedOSPlatform("windows")]
    private static void WriteToConsole(nint console, ReadOnlySpan<char> text)
    {
        while (text.Length > 0)
        {
            int count = Math.Min(text.Length, ConsoleBlock);
            if (count < text.Length && char.IsHighSurrogate(text[count - 1])) count--;
            if (!WriteConsole(console, text[..count], (uint)count, out uint written, 0) || written == 0) return;
            text = text[(int)written..];
        }
    }

    [LibraryImport("kernel32.dll")]
    [SupportedOSPlatform("windows")]
    private static partial uint GetConsoleOutputCP();

    [LibraryImport("kernel32.dll")]
    [SupportedOSPlatform("windows")]
    private static partial nint GetStdHandle(int which);

    [LibraryImport("kernel32.dll", EntryPoint = "WriteConsoleW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    [SupportedOSPlatform("windows")]
    private static partial bool WriteConsole(nint console, ReadOnlySpan<char> text, uint count, out uint written, nint reserved);
}
