using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>
/// The places where a string is no text for people (<c>CONVERSION_RULES.md</c> §9.3). The list is closed: a new kind of place
/// is added there and here together.
/// </summary>
internal sealed partial class TechnicalPositions(PositionsFile lists)
{
    private const string Marks = "FileCat.Core.Localization.";
    public const string Technical = Marks + "TechnicalAttribute";
    public const string Tokens = Marks + "TokensAttribute";
    public const string FormatIdentifiers = Marks + "FormatIdentifiersAttribute";

    private const string Syntax = "System.Diagnostics.CodeAnalysis.StringSyntaxAttribute";

    // The operations that rule A-02 forbids on a text for people.
    private static readonly HashSet<string> s_comparing = new(StringComparer.Ordinal)
    {
        "StartsWith", "EndsWith", "Contains", "ContainsAny", "Equals", "SequenceEqual", "Compare", "CompareTo", "CompareOrdinal", "CommonPrefixLength",
        "IndexOf", "IndexOfAny", "LastIndexOf", "LastIndexOfAny", "Replace", "Split", "SplitAny", "Trim", "TrimStart", "TrimEnd", "Remove", "Count",
    };

    private static readonly HashSet<string> s_comparers = new(StringComparer.Ordinal)
    {
        "System.String", "System.MemoryExtensions", "System.StringComparer", "System.ReadOnlySpan", "System.Span", "System.Linq.Enumerable", "System.Array", "System.Object",
    };

    private static readonly HashSet<string> s_keyParameters = new(StringComparer.Ordinal)
        { "key", "propertyName", "name", "variable", "utf8PropertyName", "op", "names", "fields", "selector", "localName" };

    private static readonly HashSet<string> s_formatting = new(StringComparer.Ordinal)
    {
        "System.DateTime", "System.DateTimeOffset", "System.DateOnly", "System.TimeOnly", "System.TimeSpan", "System.SByte", "System.Byte", "System.Int16",
        "System.UInt16", "System.Int32", "System.UInt32", "System.Int64", "System.UInt64", "System.Int128", "System.UInt128", "System.IntPtr", "System.UIntPtr",
        "System.Half", "System.Single", "System.Double", "System.Decimal", "System.Numerics.BigInteger",
    };

    private static readonly HashSet<string> s_avaloniaNames = new(StringComparer.Ordinal)
        { "SetAutomationId", "FindResource", "TryFindResource", "GetResourceObservable", "Register", "RegisterAttached", "RegisterDirect" };

    private static readonly HashSet<string> s_kindTags = new(StringComparer.Ordinal) { "<UP>", "<DIR>", "<LINK>", "<SHARE>", "<KEY>" };
    private static readonly HashSet<string> s_dateColumns = new(StringComparer.Ordinal) { "MMM dd HH:mm", "MMM dd  yyyy", "MMM dd", "HH:mm", "yyyy" };

    /// <summary>The ID of the technical position, or null for a text that people read.</summary>
    public string? Of(TextShape text, Place place, string file, SemanticModel model)
    {
        string? byContent = OfContent(text, file);
        return byContent ?? place.Kind switch
        {
            PlaceKind.AttributeArgument => "P-01",
            PlaceKind.Key or PlaceKind.Compared => "P-04",
            PlaceKind.Read => IsReading(place.Member) ? "P-04" : null,
            PlaceKind.Argument => OfArgument(place, file, model),
            PlaceKind.Assigned => OfAssigned(place.Member),
            PlaceKind.Initial => OfInitial(place.Member),
            PlaceKind.Returned => OfReturned(place.Member),
            _ => null,
        };
    }

    /// <summary>The member is one of <c>positions.json</c>'s log members, or one of an event source.</summary>
    public bool IsLog(IMethodSymbol method, IParameterSymbol? parameter) =>
        lists.Logging.Matches(SymbolNames.Full(method), parameter?.Name) || SymbolNames.IsA(method.ContainingType, "System.Diagnostics.Tracing.EventSource");

    /// <summary>The role that a member's text has; null when the member is no text sink of <c>positions.json</c>.</summary>
    public string? RoleOf(string member, string? parameter) => lists.Sinks.Find(member, parameter)?.Role;

    /// <summary>The role that a text has by its place; null when nothing says it.</summary>
    public string? RoleOf(Place place) => IsExceptionText(place) ? "error"
        : place.Kind is PlaceKind.Argument or PlaceKind.Assigned or PlaceKind.Initial or PlaceKind.Returned && place.Names is var (member, parameter) ? RoleOf(member, parameter) : null;

    /// <summary>The argument is the message of an exception: of its constructor, of a method that returns one, or of <c>Fault</c>.</summary>
    public static bool IsExceptionText(Place place) =>
        place is { Kind: PlaceKind.Argument, Member: IMethodSymbol method } && IsExceptionMaker(method) && !IsParameterName(method, place.Parameter);

    public static bool IsExceptionMaker(IMethodSymbol method) => method.MethodKind == MethodKind.Constructor
        ? SymbolNames.IsException(method.ContainingType)
        : SymbolNames.IsException(method.ReturnType) || method.ContainingType?.Name == "Fault" && SymbolNames.Full(method.ContainingType) == Marks + "Fault";

    /// <summary>The argument names a parameter or an object, not a message.</summary>
    public static bool IsParameterName(IMethodSymbol method, IParameterSymbol? parameter) => parameter?.Name is "paramName" or "objectName" && SymbolNames.IsException(method.ContainingType)
        || method.IsStatic && method.Name.StartsWith("ThrowIf", StringComparison.Ordinal) && SymbolNames.IsException(method.ContainingType);

    /// <summary>What the text itself says: symbols, permission letters, a tag of the Size column, a date column's pattern.</summary>
    private static string? OfContent(TextShape text, string file)
    {
        if (!text.HasWords) return "P-10";
        if (text.Form != TextForm.Literal) return null;
        string value = text.Text;
        if (Letters().IsMatch(value)) return "P-15";
        if (s_kindTags.Contains(value)) return "P-18";
        return s_dateColumns.Contains(value) && (file.EndsWith("/LocalTerminalSession.Listing.cs", StringComparison.Ordinal)
            || file.EndsWith("/LocalTerminalSession.Facts.cs", StringComparison.Ordinal)) ? "P-19" : null;
    }

    private string? OfArgument(Place place, string file, SemanticModel model)
    {
        if (place.Member is not IMethodSymbol method) return null;
        var parameter = place.Parameter;
        string? name = parameter?.Name;
        if (IsParameterName(method, parameter)) return "P-03";
        if (IsMarked(parameter)) return "P-16";
        // The message of an exception is a text, whatever namespace the exception is from.
        if (IsExceptionMaker(method)) return name is not null && lists.TechnicalParameters.Contains(name) ? "P-06" : null;
        if (IsLog(method, parameter)) return "P-02";

        string member = SymbolNames.Full(method);
        if (IsWorkerOutput(member, place.Node, file, model)) return "P-02";
        // A sink that the data names is one, whatever its parameter is called.
        if (RoleOf(member, name) is not null) return null;

        string type = member[..member.LastIndexOf('.')].TrimEnd('.');
        if (s_comparing.Contains(method.Name) && (s_comparers.Contains(type) || type.StartsWith("System.Collections.", StringComparison.Ordinal))) return "P-04";
        if (name is not null && s_keyParameters.Contains(name) && lists.KeyMethods.Contains(method.Name)) return "P-04";
        if (parameter is not null && SymbolNames.IsMarked(parameter, Syntax)
            || name is not null && lists.FormatParameters.Contains(name)
                && (method.Name is "ToString" or "TryFormat" || type is "System.Text.CompositeFormat" or "System.Guid" || IsNumberOrTime(type))
            || method.Name is "ParseExact" or "TryParseExact") return type.StartsWith("System.Text.RegularExpressions.", StringComparison.Ordinal) ? "P-09" : "P-05";
        if (type == "System.Guid") return "P-12";
        if (s_avaloniaNames.Contains(method.Name) && IsAvalonia(method.ContainingType) || method is { IsStatic: true, Name: "Parse" } && IsAvalonia(method.ContainingType)
            || method.MethodKind == MethodKind.Constructor && type.StartsWith("Avalonia.Data.", StringComparison.Ordinal) && method.ContainingType.Name.EndsWith("Binding", StringComparison.Ordinal))
            return "P-08";
        if (lists.TechnicalApis.Matches(member, name)) return OfApi(member);
        // What is added to a collection that a technical member holds is technical too: the arguments of a process.
        if (method.Name is "Add" or "AddRange" or "Insert"
            && place.Node.Parent?.Parent is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: { } holder } }
            && model.GetSymbolInfo(holder).Symbol is IPropertySymbol held && lists.TechnicalApis.Matches(SymbolNames.Full(held), null)) return OfApi(SymbolNames.Full(held));
        return name is not null && lists.TechnicalParameters.Contains(name) ? "P-06" : null;
    }

    private string? OfAssigned(ISymbol? member)
    {
        if (member is null or ILocalSymbol or IParameterSymbol) return IsMarked(member) ? "P-16" : null;
        if (IsMarked(member)) return "P-16";
        if (SymbolNames.IsMarked(member, FormatIdentifiers)) return "P-14";
        string name = SymbolNames.Full(member);
        if (RoleOf(name, null) is not null) return null;
        if (lists.UiKeyProperties.Contains(member.Name) || lists.UiKeyProperties.Contains(name)) return "P-08";
        return lists.TechnicalApis.Matches(name, null) ? OfApi(name) : null;
    }

    private string? OfInitial(ISymbol? member)
    {
        if (member is IFieldSymbol field && (field.IsConst || field is { IsStatic: true, IsReadOnly: true }) && SymbolNames.IsMarked(field.ContainingType, Tokens)) return "P-11";
        return OfAssigned(member);
    }

    private static string? OfReturned(ISymbol? member) => member switch
    {
        null => null,
        _ when IsMarked(member) || member is IMethodSymbol method && SymbolNames.Has(method.GetReturnTypeAttributes(), Technical) => "P-16",
        _ when SymbolNames.IsMarked(member, FormatIdentifiers) => "P-14",
        _ => null,
    };

    private static bool IsMarked(ISymbol? symbol) => SymbolNames.IsDeclared(symbol, Technical);

    /// <summary>The type, by its full name, is one of the numbers or of the types for a time or a span of time.</summary>
    public static bool IsNumberOrTime(string type) => s_formatting.Contains(type);

    /// <summary>
    /// The console output of a worker process, which another process of FileCat's reads: in a file of worker code, or in a
    /// member that runs a worker inside a front end's program.
    /// </summary>
    private bool IsWorkerOutput(string member, SyntaxNode argument, string file, SemanticModel model) => IsConsoleWrite(member, argument.Parent?.Parent) && IsWorker(argument, file, model);

    /// <summary>The code runs in a worker process, whose output is for another process of FileCat's.</summary>
    public bool IsWorker(SyntaxNode code, string file, SemanticModel model) =>
        lists.WorkerFiles.Contains(file) || lists.WorkerMembers.Any && EnclosingMember(code, model) is { } inside && lists.WorkerMembers.Matches(inside, null);

    /// <summary>A call of a write member of the console, or of its two writers.</summary>
    /// <param name="member">The full name of the member that is called.</param>
    public static bool IsConsoleWrite(string member, SyntaxNode? call) => member.StartsWith("System.Console.Write", StringComparison.Ordinal)
        || member.StartsWith("System.IO.TextWriter.Write", StringComparison.Ordinal) && call is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: { } writer } }
            && writer.ToString() is "Console.Error" or "Console.Out";

    /// <summary>The full name of the type member that a node stands in.</summary>
    public static string? EnclosingMember(SyntaxNode node, SemanticModel model) =>
        node.FirstAncestorOrSelf<MemberDeclarationSyntax>(m => m is not (BaseTypeDeclarationSyntax or BaseNamespaceDeclarationSyntax)) is { } member
        && (member is FieldDeclarationSyntax field ? model.GetDeclaredSymbol(field.Declaration.Variables[0]) : model.GetDeclaredSymbol(member)) is { } symbol
            ? SymbolNames.Full(symbol) : null;

    private static bool IsReading(ISymbol? member) => member is not null && (member.Name is "Length" or "Count" or "AsSpan" or "AsMemory" or "ToCharArray" or "Any" or "All" or "GetHashCode"
        || s_comparing.Contains(member.Name));

    private static bool IsAvalonia(ITypeSymbol? type) => type is not null && SymbolNames.Full(type).StartsWith("Avalonia.", StringComparison.Ordinal);

    /// <summary>Which position the members of a technical interface are.</summary>
    private static string OfApi(string member)
    {
        return IsIn("System.Text.RegularExpressions.") ? "P-09"
            : IsIn("System.Runtime.InteropServices.") ? "P-12"
            : IsIn("System.Text.Encoding.") || IsIn("System.Globalization.") || IsIn("System.TimeZoneInfo.") || IsIn("System.Security.Cryptography.") ? "P-13"
            : IsIn("System.Text.Json.") || IsIn("System.Xml.") || IsIn("System.Net.") ? "P-07"
            : IsIn("Avalonia.") ? "P-08"
            : "P-06";

        bool IsIn(string start) => member.StartsWith(start, StringComparison.Ordinal);
    }

    /// <summary>The permission bits of Unix, or the attribute letters of Windows from the first one on.</summary>
    [GeneratedRegex(@"^(?:[-dlbcpsD]?(?:[r-][w-][xsStT-]){1,3}|RHS[ACELPOTIVNX]*)\z")]
    private static partial Regex Letters();
}
