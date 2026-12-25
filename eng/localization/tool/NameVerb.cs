namespace FileCat.Localization.Tool;

/// <summary><c>name</c>: prints the name that the rewriter would give a message with this English text, for one that a person writes.</summary>
internal static class NameVerb
{
    private const string AreaOption = "--area";

    public static Verb Verb { get; } = new("name", $"<text> [{AreaOption} <component>.<Area>]", [AreaOption], [], Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        if (options.Plain is not [var text]) throw new UsageException("name needs one English text");
        var taken = new HashSet<string>(StringComparer.Ordinal);
        if (options.One(AreaOption) is { } area)
        {
            var findings = new Findings();
            var catalogs = SourceSet.Read(repository, _ => false, findings).Catalogs;
            if (findings.Errors > 0) return ToolMain.Report(findings, output);
            // An area without a catalog has no names yet.
            var messages = catalogs.Where(c => $"{c.Component}.{c.Area}" == area || $"{c.ShortName}.{c.Area}" == area).SelectMany(c => c.Messages);
            taken = AccessorNames.TakenBy(messages.Select(m => m.Name));
        }
        output.WriteLine(MessageNames.Of(text, name => AccessorNames.Collides(name, taken)));
        return ToolMain.Success;
    }
}

/// <summary>
/// The members that the messages of an area may have in its accessor class: <c>X</c> and <c>XText</c> for the message X,
/// whichever of the two it has today.
/// </summary>
internal static class AccessorNames
{
    private const string Deferred = "Text";

    /// <summary>What every class has from <see cref="object"/>. An accessor with such a name would hide it.</summary>
    private static readonly HashSet<string> Inherited = new(StringComparer.Ordinal) { "Equals", "Finalize", "GetHashCode", "GetType", "MemberwiseClone", "ReferenceEquals", "ToString" };

    public static HashSet<string> TakenBy(IEnumerable<string> names) => [.. names.SelectMany(n => (string[])[n, n + Deferred])];

    public static bool Collides(string name, IReadOnlySet<string> taken) => Inherited.Contains(name) || taken.Contains(name) || taken.Contains(name + Deferred);
}
