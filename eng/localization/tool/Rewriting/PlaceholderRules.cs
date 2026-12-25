using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>Chooses the placeholder for a value that stands in a text (<c>CONVERSION_RULES.md</c> §2.4 and §4).</summary>
/// <param name="isText">The value is a text for people already.</param>
internal sealed partial class PlaceholderRules(Func<CodeValue, bool> isText)
{
    private const string Invariant = "CultureInfo.InvariantCulture", Globalization = "System.Globalization";
    private const string Localization = DisplayText.Runtime;
    private const string ListRule = "C-07: a list in a sentence is one value of Fmt.List";

    /// <summary>The namespace of <see cref="ForPeople"/>'s class.</summary>
    public const string Jobs = "FileCat.Core.Jobs";

    // Helpers that escape, shorten or quote a value. The placeholder does that now.
    private static readonly HashSet<string> s_wrappers = new(StringComparer.Ordinal)
        { "Formatters.SafeName", "Formatters.ShortName", "CabTexts.ShortName", "AnalysisNames.Display", "DisplayNameEscaping.Escape" };

    // The style that the formatting engine has for a helper which writes a size, and whether the two write the same.
    private static readonly Dictionary<string, (string? Style, bool IsSame)> s_sizes = new(StringComparer.Ordinal)
    {
        ["Formatters.SizeWithUnit"] = (null, true), ["CabTexts.Size"] = (null, true),
        ["Formatters.Size"] = ("compact", true), ["SizeText.Compact"] = ("compact", true), ["EntryData.Size"] = ("compact", true),
        ["Formatters.ExactSize"] = ("exact", true), ["HexCompareView.Size"] = ("exact", true),
        ["TerminalText.Bytes"] = ("binary", true), ["CabTexts.WindowSize"] = ("binaryWhole", true),
        ["DiskSpaceViewModel.Bytes"] = ("binary", false), ["HiddenDataDecoder.Bytes"] = ("binary", false), ["RecoveryItem.Bytes"] = ("binary", false),
        ["CompareWindow.Bytes"] = ("binary", false), ["RecordText.Bytes"] = ("binary", false), ["RecordText.Short"] = ("binary", false),
        ["ContentSource.Size"] = ("binary", false), ["VerificationService.Size"] = ("binary", false), ["ChecksumManifest.Size"] = ("binary", false),
    };

    // The factory that keeps what a helper of the terminal says about an outside value.
    private static readonly Dictionary<string, (string Factory, string Name, string About)> s_evidence = new(StringComparer.Ordinal)
    {
        ["TerminalText.NameEvidence"] = ("Name", "name", "the name of a file or folder"),
        ["TerminalText.PathEvidence"] = ("Path", "path", "the path of a file or folder"),
        ["TerminalText.MemberPathEvidence"] = ("MemberPath", "path", "a path inside an archive"),
        ["TerminalText.Evidence"] = ("OutsideText", "text", "a text from outside FileCat"),
    };

    private static readonly HashSet<string> s_nameWords = Words("name leaf archive member device server host volume account user owner group signer issuer publisher author program application principal");
    private static readonly HashSet<string> s_pathWords = Words("path folder directory destination root");
    private static readonly HashSet<string> s_codeWords = Words("id sha digest hash fingerprint extension ext encoding scheme sid uid gid guid octal hex token serial");
    private static readonly HashSet<string> s_sentenceWords = Words("message reason problem error detail why refusal failure explanation advice warning notice summary description");

    // An integer after one of these is the number of a thing. The second group holds what people copy: it is not grouped.
    private static readonly HashSet<string> s_positions = Words("block line step row page record entry sequence revision panel tab column group rule level object request navigation bookmark location section "
        + "character disk partition certificate association lsn offset byte item");
    private static readonly HashSet<string> s_identifiers = Words("errno error status code id uid gid pid port process version build inode type method abi stock");

    // What follows such a number without being counted by it.
    private static readonly HashSet<string> s_joiningWords = Words("of to in at is was and or on from for with by than as has had are were the a an not no if when while until before after per out into only so but that which");

    private static readonly HashSet<string> s_units = new(StringComparer.Ordinal) { "KB", "MB", "GB", "TB", "KiB", "MiB", "GiB", "TiB", "B", "s", "ms", "min", "h", "d", "px", "dpi", "Hz" };

    /// <param name="before">The words directly before the value; empty when the text begins with it.</param>
    /// <param name="after">The words directly after it.</param>
    public PlaceholderDraft Of(CodeValue value, string? format, string before, string after)
    {
        var type = value.Type;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var inner] })
            return Of(value.Present(inner), format, before, after) is { Problem: null } draft ? draft with { Doubt = $"C-02: “{Short(value)}” can be missing" } : OfType(inner);
        return OfType(type);

        PlaceholderDraft OfType(ITypeSymbol? type)
        {
            if (type is null || type.TypeKind == TypeKind.Error) return Failed(value, "C-02: the type of the value is not known");
            if (DisplayText.IsLocalized(type)) return new PlaceholderDraft("msg", "detail", value.Code, "a text of its own") { OwnName = NameOf(value) };
            if (type.SpecialType == SpecialType.System_String) return OfString(value);
            if (PluralWording.IsInteger(type)) return OfInteger(value, type, format, before, after);
            if (type.SpecialType is SpecialType.System_Double or SpecialType.System_Single or SpecialType.System_Decimal) return OfNumber(value, type, format, after);
            if (type.TypeKind == TypeKind.Enum) return Failed(value, $"C-16: “{type.Name}” is written as a word; make the message a selector over it");
            return SymbolNames.Full(type) switch
            {
                "System.DateTime" or "System.DateTimeOffset" => OfTime(value, format),
                "System.TimeSpan" => new PlaceholderDraft("duration", "elapsed", value.Code, "a length of time") { OwnName = NameOf(value), Doubt = "C-12: a length of time gets the form of its type" },
                "System.Guid" or "System.Version" or "System.Net.IPAddress" => new PlaceholderDraft("code", type.Name == "Version" ? "version" : "id", value.ToStringCode(format is null ? "" : $"\"{format}\""),
                    type.Name == "Version" ? "a version number" : "a technical identifier") { OwnName = NameOf(value) },
                "FileCat.Core.Commands.KeyChord" => new PlaceholderDraft("key", "key", value.Code, "a key") { OwnName = NameOf(value) },
                "System.Boolean" => Failed(value, "C-16: a truth value is written as a word; write a text for each"),
                _ when type is IArrayTypeSymbol || type.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable) => Failed(value, ListRule),
                "System.Char" => new PlaceholderDraft("code", "character", value.Receiver + ".ToString()", "one character") { Doubt = $"C-02: “{Short(value)}” is one character" },
                _ => new PlaceholderDraft("text", "text", value.ToStringCode(), "a text from outside FileCat") { OwnName = NameOf(value), Doubt = $"C-02: what “{Short(value)}” writes is not known" },
            };
        }
    }

    /// <summary>The code for what an exception says, framed when the exception is not FileCat's own.</summary>
    public static string ForPeople(string exception) => $"ErrorText.ForPeople({exception})";

    /// <summary>The number as the accessor's parameter takes it.</summary>
    public static string NumberCode(CodeValue number) => AsLong(number);

    public static bool IsJoiningWord(string word) => s_joiningWords.Contains(word);

    /// <summary>The name of a value in the code as a placeholder's name; null when it has none that fits.</summary>
    public static string? NameOf(CodeValue value)
    {
        string? name = value.Node switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Count" or "Length" or "Value" or "LongLength", Expression: var owner } => NameOf(value.Inner(owner)),
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            ElementAccessExpressionSyntax element => NameOf(value.Inner(element.Expression)),
            BinaryExpressionSyntax sum => NameOf(value.Inner(sum.Left)),
            InvocationExpressionSyntax { ArgumentList.Arguments: [{ Expression: var argument }, ..] } => NameOf(value.Inner(argument)),
            _ => null,
        };
        name = name?.TrimStart('_');
        if (string.IsNullOrEmpty(name)) return null;
        // "URLText" begins with an abbreviation: "urlText".
        int capitals = name.TakeWhile(char.IsAsciiLetterUpper).Count();
        name = capitals <= 1 ? char.ToLowerInvariant(name[0]) + name[1..] : capitals == name.Length ? name.ToLowerInvariant() : name[..(capitals - 1)].ToLowerInvariant() + name[(capitals - 1)..];
        return CatalogSchema.IsPlaceholderName(name) ? name : null;
    }

    private PlaceholderDraft OfString(CodeValue value)
    {
        string? own = NameOf(value);
        switch (value.Node, value.Symbol)
        {
            case (InvocationExpressionSyntax call, IMethodSymbol method):
                string helper = $"{method.ContainingType?.Name}.{method.Name}";
                CodeValue[] given = [.. call.ArgumentList.Arguments.Select(a => value.Inner(a.Expression))];
                if (s_wrappers.Contains(helper) && given.Length > 0) return OfWrapped(given[0]);
                if (s_sizes.TryGetValue(helper, out var size) && given.Length > 0)
                    return Sized(given[0], size.Style) with { Doubt = size.IsSame ? null : $"E-13: {helper} writes a form of its own" };
                if (s_evidence.TryGetValue(helper, out var evidence))
                    return new PlaceholderDraft("msg", evidence.Name, $"TerminalEvidence.{evidence.Factory}{call.ArgumentList}", evidence.About) { OwnName = own };
                if (OfHelper(helper, value, call, given) is { } known) return known with { OwnName = own };
                break;
            case (MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Message", Expression: var exception }, IPropertySymbol { ContainingType: var declaring }) when SymbolNames.IsException(declaring):
                return Foreign(value.Inner(exception));
        }
        if (isText(value))
            return new PlaceholderDraft("msg", "detail", $"LocalizedText.Rendered({value.TextCode})", "a text of its own")
                { OwnName = own, Namespace = Localization, Doubt = $"C-04: “{Short(value)}” is a text; if it is a word of the sentence, make the message a selector" };
        return ByName(value, own);
    }

    /// <summary>The value that a helper wrapped, with its own rule.</summary>
    private PlaceholderDraft OfWrapped(CodeValue value) => value.Type?.SpecialType == SpecialType.System_String
        ? OfString(value) is { Type: "text", Doubt: not null } unknown ? unknown with { Type = "name", Name = "name", About = "the name of an item", Doubt = null } : OfString(value)
        : new PlaceholderDraft("name", "name", value.ToStringCode(), "the name of an item") { OwnName = NameOf(value), Doubt = $"C-02: “{Short(value)}” is no string" };

    private PlaceholderDraft? OfHelper(string helper, CodeValue value, InvocationExpressionSyntax call, CodeValue[] given) => helper switch
    {
        "LocalTerminalSession.UiCount" or "OperationReport.Count" when given is [var number, ..] => new PlaceholderDraft("count", "count", AsLong(number), "a number"),
        "Path.GetFileName" or "Path.GetFileNameWithoutExtension" => new PlaceholderDraft("name", "name", value.TextCode, "the name of a file or folder"),
        "Path.GetExtension" => new PlaceholderDraft("code", "extension", value.TextCode, "the ending of a file's name"),
        "Convert.ToHexString" or "Convert.ToHexStringLower" => new PlaceholderDraft("code", "hash", value.Code, "a hash or other bytes in hexadecimal digits"),
        "Formatters.Date" when given is [var time] => new PlaceholderDraft("dateTime", "time", time.Code, "a date and time") { Style = "column", Doubt = "C-12: the date follows the setting of the date column" },
        "Formatters.DateWithSeconds" when given is [var time] => new PlaceholderDraft("dateTime", "time", time.Code, "a date and time") { Style = "columnSeconds", Doubt = "C-12: the date follows the setting of the date column" },
        "Formatters.Rate" when given is [var rate, ..] => new PlaceholderDraft("rate", "rate", rate.Code, "a speed"),
        "Formatters.Duration" when given is [var time, ..] => new PlaceholderDraft("duration", "elapsed", AsTime(time), "a length of time"),
        "LocalTerminalSession.Duration" when given is [var time, ..] => new PlaceholderDraft("duration", "elapsed", AsTime(time), "a length of time") { Style = "padded" },
        "KeyNames.Display" when given is [var chord] => new PlaceholderDraft("key", "key", chord.Code, "a key"),
        "ErrorText.Describe" when given is [var exception] => new PlaceholderDraft("msg", "detail", DisplayText.IsLocalized(value.Type) ? value.Code : $"LocalizedText.Rendered({value.TextCode})", "what went wrong, in a sentence")
            { Namespace = Localization },
        "RemoteErrorText.Reason" or "TerminalText.Reason" when given is [var exception, ..] => Foreign(exception),
        "ErrorText.WithoutFinalPeriod" when given is [{ Node: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Message", Expression: var exception } } message] => Foreign(message.Inner(exception)),
        "Object.ToString" or "KeyChord.ToString" when TextUses.ReceiverOf(call) is { } receiver && value.Inner(receiver).Type?.TypeKind == TypeKind.Enum => Failed(value, "C-16: an enum is written as a word; make the message a selector over it"),
        "TerminalText.TailCell" or "TerminalText.Cell" or "LocalTerminalSession.NameCell" => Failed(value, "C-14: the value is cut to a width; put the label and the value at columns of their own"),
        "String.ToLowerInvariant" or "String.ToUpperInvariant" or "String.ToLower" or "String.ToUpper" when TextUses.ReceiverOf(call) is { } receiver && isText(value.Inner(receiver)) =>
            Failed(value, "C-14: the case of a text is changed; write the message in the case that it shows"),
        "Guid.ToString" or "IPAddress.ToString" => new PlaceholderDraft("code", "id", value.Code, "a technical identifier"),
        "Version.ToString" => new PlaceholderDraft("code", "version", value.Code, "a version number"),
        "String.Join" => OfList(value, given),
        "String.Concat" => Failed(value, ListRule),
        _ => null,
    };

    /// <summary>A list of names becomes one value; what else is joined has to be looked at.</summary>
    private static PlaceholderDraft OfList(CodeValue value, CodeValue[] given)
    {
        if (given is not [{ Node: LiteralExpressionSyntax { Token.ValueText: ", " } }, var items]) return Failed(value, ListRule);
        string? own = NameOf(items);
        return own is null || LastWord(own) is not ("names" or "files" or "members") ? Failed(value, ListRule)
            : new PlaceholderDraft("msg", own, $"Fmt.ListOfNames({items.Code}, ListKind.Plain)", "a list of names") { Namespace = Localization, Doubt = ListRule };
    }

    private static PlaceholderDraft Foreign(CodeValue exception) =>
        new("msg", "detail", ForPeople(exception.Code), "what went wrong, in a sentence") { OwnName = NameOf(exception), Namespace = Jobs, Doubt = "C-10: the exception's message, framed when it is not FileCat's own" };

    private static PlaceholderDraft ByName(CodeValue value, string? own)
    {
        string word = own is null ? "" : LastWord(own);
        if (s_nameWords.Contains(word)) return new PlaceholderDraft("name", word is "name" or "leaf" ? "name" : word, value.TextCode, word is "name" or "leaf" ? "the name of an item" : $"the name of the {word}") { OwnName = own };
        if (s_pathWords.Contains(word)) return new PlaceholderDraft("path", word, $"PathValue.Local({value.Code})", "the path of a file or folder") { OwnName = own, Namespace = Localization };
        if (s_codeWords.Contains(word)) return new PlaceholderDraft("code", word == "ext" ? "extension" : word, value.TextCode, "a technical identifier") { OwnName = own };
        if (s_sentenceWords.Contains(word))
            return new PlaceholderDraft("msg", word, $"LocalizedText.Rendered({value.TextCode})", "a text of its own") { OwnName = own, Namespace = Localization, Doubt = $"C-04: “{Short(value)}” may be a text of FileCat's" };
        return new PlaceholderDraft("text", own ?? "text", value.TextCode, "a text from outside FileCat") { OwnName = own, Doubt = $"C-02: what “{Short(value)}” holds is not known" };
    }

    private static PlaceholderDraft OfInteger(CodeValue value, ITypeSymbol type, string? format, string before, string after)
    {
        string number = AsLong(value), last = LastWord(before), next = FirstWord(after);
        string? own = NameOf(value);
        if (HexFormat().Match(format ?? "") is { Success: true, Groups: [_, var digits] })
        {
            bool hasPrefix = before.EndsWith("0x", StringComparison.Ordinal);
            if (hasPrefix && format == "X") return new PlaceholderDraft("number", own ?? "number", number, "a number") { OwnName = own, Style = "hex", Before = 2 };
            return new PlaceholderDraft("code", own ?? "number", $"{(hasPrefix ? "\"0x\" + " : "")}{value.Receiver}.ToString(\"{format}\", {Invariant})", "a number in hexadecimal digits")
                { OwnName = own, Namespace = Globalization, Before = hasPrefix ? 2 : 0 };
        }
        if (format is "D2" or "00") return new PlaceholderDraft("number", own ?? "number", number, "a number") { OwnName = own, Style = "twoDigits" };
        if (format is not (null or "N0" or "0" or "D" or "G" or "F0"))
            return new PlaceholderDraft("code", own ?? "number", $"{value.Receiver}.ToString(\"{format}\", {Invariant})", "a number") { OwnName = own, Namespace = Globalization };

        if (after.StartsWith('%')) return new PlaceholderDraft("percent", "percent", $"{value.Receiver} / 100.0", "a percentage") { OwnName = own, After = 1, Doubt = $"C-12: “{Short(value)}” is taken as a number from 0 to 100" };
        if (next is "bytes" or "byte" && after[0] == ' ') return Sized(value, "exact") with { After = 1 + next.Length };
        if (s_units.Contains(NextToken(after)))
            return new PlaceholderDraft("number", own ?? "number", number, "a number") { OwnName = own, Doubt = $"C-12: a value with the unit “{NextToken(after)}”: pass bytes to a size, or a length of time to a duration" };
        if (before.EndsWith("× ", StringComparison.Ordinal) || after.StartsWith(" ×", StringComparison.Ordinal)) return new PlaceholderDraft("number", own ?? "number", number, "a number") { OwnName = own };
        if (next.Length == 0 || s_joiningWords.Contains(next))
        {
            if (s_identifiers.Contains(last)) return new PlaceholderDraft("number", last is "errno" ? "error" : last, number, "a number") { OwnName = own, Style = "plain" };
            if (s_positions.Contains(last)) return new PlaceholderDraft("ordinal", last, number, "the number of a thing, not how many there are") { OwnName = own };
        }
        return new PlaceholderDraft("count", "count", number, "how many there are") { OwnName = own };
    }

    private static PlaceholderDraft OfNumber(CodeValue value, ITypeSymbol type, string? format, string after)
    {
        string number = type.SpecialType == SpecialType.System_Decimal ? $"(double){value.Receiver}" : value.Code;
        string? own = NameOf(value);
        if (format?.StartsWith('P') == true) return new PlaceholderDraft("percent", "percent", number, "a percentage") { OwnName = own, Style = format == "P1" ? "decimal1" : null };
        string? style = format switch
        {
            "0.#" => "decimal1",
            "0.##" => "decimal2",
            "0.0" or "F1" or "N1" => "fixed1",
            "0.00" or "F2" or "N2" => "fixed2",
            _ => null,
        };
        var draft = new PlaceholderDraft("number", own ?? "number", style is null ? $"(long)Math.Round({value.Code})" : number, "a number with decimals; no plural form is chosen for it") { OwnName = own, Style = style };
        if (after.StartsWith('%')) return new PlaceholderDraft("percent", "percent", $"{value.Receiver} / 100", "a percentage") { OwnName = own, After = 1, Doubt = $"C-12: “{Short(value)}” is taken as a number from 0 to 100" };
        string unit = NextToken(after);
        return s_units.Contains(unit) ? draft with { Doubt = $"C-12: a value with the unit “{unit}”: pass bytes to a size, or a length of time to a duration" }
            : style is null ? draft with { Doubt = $"C-12: “{Short(value)}” is rounded to a whole number" } : draft;
    }

    private static PlaceholderDraft OfTime(CodeValue value, string? format)
    {
        bool hasOffset = value.Type?.Name == "DateTimeOffset";
        var (type, style) = format switch
        {
            null or "G" => ("dateTime", null),
            "g" => ("dateTime", "regionalMinutes"),
            "d" => ("date", null),
            "T" => ("time", null),
            "t" => ("time", "regionalMinutes"),
            _ => ("code", (string?)null),
        };
        // A time in UTC keeps the form of ISO 8601 in every language.
        if (type == "code") return new PlaceholderDraft("code", "time", $"{value.Receiver}.ToString(\"{format}\", {Invariant})", "a date and time in a fixed form") { OwnName = NameOf(value), Namespace = Globalization };
        string local = !hasOffset ? value.Code
            : value.Node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ToLocalTime", Expression: var time } } ? value.Inner(time).Code + ".LocalDateTime"
            : value.Receiver + ".LocalDateTime";
        return new PlaceholderDraft(type, type == "date" ? "date" : "time", local, type == "date" ? "a date" : "a time") { Style = style };
    }

    private static PlaceholderDraft Sized(CodeValue bytes, string? style) => new("size", "size", AsLong(bytes), "a size") { OwnName = NameOf(bytes), Style = style };

    private static PlaceholderDraft Failed(CodeValue value, string problem) => new("text", "text", value.Code, "") { Problem = problem };

    /// <summary>The number as the <c>long</c> that the accessor takes.</summary>
    private static string AsLong(CodeValue number) => number.Type switch
    {
        { SpecialType: SpecialType.System_UInt64 or SpecialType.System_UIntPtr or SpecialType.System_Double } or { Name: "UInt128" or "Int128" or "BigInteger" } => $"(long){number.Receiver}",
        INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } => $"{number.Receiver}.GetValueOrDefault()",
        _ => number.Code,
    };

    /// <summary>A length of time that a helper takes in seconds.</summary>
    private static string AsTime(CodeValue time) => time.Type?.SpecialType == SpecialType.System_Double ? $"TimeSpan.FromSeconds({time.Code})" : time.Code;

    /// <summary>The code of a value in a line of the report.</summary>
    private static string Short(CodeValue value)
    {
        const int longest = 60;
        string code = string.Join(' ', value.Code.Split((char[])[' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries));
        return code.Length <= longest ? code : code[..longest] + "…";
    }

    /// <summary>The last word of an identifier (<c>archivePath</c>: "path") or of a text ("at block ": "block"), in lower case.</summary>
    private static string LastWord(string text) => LastWordPattern().Match(text) is { Success: true, Groups: [_, var word] } ? word.Value.ToLowerInvariant() : "";

    private static string FirstWord(string after) => FirstWordPattern().Match(after) is { Success: true, Groups: [_, var word] } ? word.Value : "";

    private static string NextToken(string after) => after.StartsWith(' ') ? new string([.. after.Skip(1).TakeWhile(char.IsAsciiLetter)]) : "";

    private static HashSet<string> Words(string words) => new(words.Split(' '), StringComparer.Ordinal);

    [GeneratedRegex(@"\A[Xx](\d*)\z")]
    private static partial Regex HexFormat();

    [GeneratedRegex(@"([A-Z]?[a-z]+|[A-Z]+)[^\p{L}\p{N}]*\z")]
    private static partial Regex LastWordPattern();

    [GeneratedRegex(@"\A ([a-z]+)")]
    private static partial Regex FirstWordPattern();
}
