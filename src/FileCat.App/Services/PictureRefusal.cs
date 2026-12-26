using System.Globalization;
using System.Text;
using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

/// <summary>What the person asked to see.</summary>
internal enum PictureKind { Picture, Pdf }

/// <summary>What a decode was waiting for when its time ran out.</summary>
internal enum PictureDecodingStage { Starting, Reading, Answering }

/// <summary>
/// Why the picture worker shows nothing, as its reply names it: a code, or a code and its argument ("too-large:64"), on one
/// line. The worker knows no language; the window that asked words the code in its own. Only the text after "decoder:" is
/// not FileCat's: it is what the decoder or the system said.
/// </summary>
[Tokens]
internal static class PictureRefusal
{
    /// <summary>The longest line, in bytes of UTF-8.</summary>
    internal const int MaxBytes = 512;

    /// <summary>The file has more bytes than are read; the argument is the limit in whole MiB.</summary>
    internal const string TooLarge = "too-large";
    internal const string NoPdfHeader = "no-pdf-header";
    internal const string PageUnavailable = "page-unavailable";
    internal const string PageSize = "page-size";

    /// <summary>The worker still has rights of root, or cannot tell.</summary>
    internal const string Rights = "rights";
    internal const string UnsupportedKind = "unsupported-kind";
    internal const string Damaged = "damaged";
    internal const string NoSize = "no-size";

    /// <summary>The argument is the picture's width and height: "20000x20000".</summary>
    internal const string TooManyPixels = "too-many-pixels";

    /// <summary>The argument is the decoder's own name for what happened.</summary>
    internal const string Undecodable = "undecodable";

    /// <summary>The argument is the message of the decoder or of the system.</summary>
    internal const string Decoder = "decoder";
    internal const string Failed = "failed";

    private const long Mebibyte = 1024 * 1024;

    /// <summary>The reply line of a code. An argument that is too long is cut between two characters; a line break in it is a space.</summary>
    [return: Technical]
    internal static string Line([Technical] string code, [Technical] string? argument = null)
    {
        if (argument is null) return code;
        var line = new StringBuilder(code).Append(':');
        int bytes = line.Length;
        foreach (var rune in argument.EnumerateRunes())
        {
            var shown = Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                ? new Rune(' ') : rune;
            if ((bytes += shown.Utf8SequenceLength) > MaxBytes) break;
            line.Append(shown);
        }
        return line.ToString();
    }

    /// <summary>The line of a failure inside the worker: its code, or "decoder:" and the message of any other failure.</summary>
    [return: Technical]
    internal static string Line(Exception failure) => failure is PictureRefusedException refused ? refused.Message : Line(Decoder, failure.Message);

    /// <summary>What the worker throws when it does not decode a picture.</summary>
    // l10n: technical (the reply line is the exception's message)
    internal static PictureRefusedException Refused([Technical] string code, [Technical] string? argument = null) => new(Line(code, argument));

    /// <summary>The failure that the window sees.</summary>
    internal static InvalidDataException ToException([Technical] string line)
    {
        int colon = line.IndexOf(':');
        string code = colon < 0 ? line : line[..colon], argument = colon < 0 ? string.Empty : line[(colon + 1)..];
        // l10n: technical (the decoder's own message)
        if (code == Decoder && !string.IsNullOrWhiteSpace(argument)) return new InvalidDataException(argument);
        return Fault.New<InvalidDataException>(Message(code, argument));
    }

    internal static LocalizedText Message([Technical] string code, [Technical] string argument) => code switch
    {
        TooLarge when Whole(argument) is { } mebibytes => ServicesMsg.PictureFileTooLargeText(mebibytes * Mebibyte),
        NoPdfHeader => ServicesMsg.PdfHasNoHeaderText,
        PageUnavailable => ServicesMsg.PdfPageUnavailableText,
        PageSize => ServicesMsg.PdfPageSizeInvalidText,
        Rights => ServicesMsg.PictureWorkerKeptRightsText,
        UnsupportedKind => ServicesMsg.PictureKindNotShownText,
        Damaged => ServicesMsg.PictureDamagedText,
        NoSize => ServicesMsg.PictureDeclaresNoSizeText,
        TooManyPixels when argument.Split('x') is [var wide, var high] && Whole(wide) is { } width && Whole(high) is { } height =>
            ServicesMsg.PictureHasTooManyPixelsText(width, height, PictureWorker.MaxSourcePixels / 1_000_000),
        Undecodable when argument.Length > 0 => ServicesMsg.PictureNotDecodedResultText(argument),
        _ => ServicesMsg.PictureNotDecodedText,
    };

    private static int? Whole([Technical] string digits) => int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : null;
}

/// <summary>A picture that the worker does not decode; the message is the reply line that says why.</summary>
internal sealed class PictureRefusedException([Technical] string line) : Exception(line);
