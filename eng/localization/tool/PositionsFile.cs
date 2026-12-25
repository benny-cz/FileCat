namespace FileCat.Localization.Tool;

/// <summary>
/// The full name of a member, or with <c>*</c> at its end every member of a type and every type of a namespace.
/// <c>#name</c> after it narrows it to one parameter, <c>#return</c> to the value that it returns. A constructor is the
/// member <c>.ctor</c>.
/// </summary>
/// <param name="role">For a member that puts a text before a person: the role that the text gets.</param>
internal sealed class MemberPattern
{
    public MemberPattern(string text, string? role = null)
    {
        (Text, Role) = (text, role);
        int parameter = text.IndexOf('#');
        Parameter = parameter < 0 ? null : text[(parameter + 1)..];
        Member = parameter < 0 ? text : text[..parameter];
        IsForAll = Member.EndsWith(".*", StringComparison.Ordinal);
        if (IsForAll) Member = Member[..^1];
    }

    public string Text { get; }
    public string? Role { get; }

    /// <summary>The full name of the member, or what the names of all its members begin with.</summary>
    public string Member { get; }
    public bool IsForAll { get; }
    public string? Parameter { get; }
}

/// <summary>Some member patterns. One that names a member itself goes before one with <c>*</c>.</summary>
internal sealed class MemberPatterns
{
    private readonly Dictionary<string, List<MemberPattern>> _named = new(StringComparer.Ordinal);
    private readonly List<MemberPattern> _others = [];

    public MemberPatterns(IEnumerable<MemberPattern> patterns)
    {
        foreach (var pattern in patterns)
            if (pattern.IsForAll) _others.Add(pattern);
            else if (_named.TryGetValue(pattern.Member, out var same)) same.Add(pattern);
            else _named.Add(pattern.Member, [pattern]);
    }

    public bool Any => _named.Count + _others.Count > 0;

    public bool Matches(string member, string? parameter) => Find(member, parameter) is not null;

    public MemberPattern? Find(string member, string? parameter)
    {
        if (_named.TryGetValue(member, out var named))
            foreach (var pattern in named)
                if (pattern.Parameter is null || pattern.Parameter == parameter) return pattern;
        foreach (var pattern in _others)
            if ((pattern.Parameter is null || pattern.Parameter == parameter) && member.StartsWith(pattern.Member, StringComparison.Ordinal)) return pattern;
        return null;
    }
}

/// <summary>
/// <c>eng/localization/positions.json</c>: the lists by which the analyzer tells a text from a technical string
/// (<c>CONVERSION_RULES.md</c> §9.5).
/// </summary>
internal sealed class PositionsFile
{
    public const int Version = 1;

    /// <summary>The members whose text is written for a log or a trace, in English.</summary>
    public MemberPatterns Logging { get; private init; } = new([]);

    /// <summary>The files of the worker processes, whose console output another process reads.</summary>
    public FileSet WorkerFiles { get; private init; } = new([]);

    /// <summary>The members that run a worker inside a front end's program.</summary>
    public MemberPatterns WorkerMembers { get; private init; } = new([]);

    /// <summary>The terminal's members that need the text itself and not its rendering.</summary>
    public MemberPatterns TerminalSinks { get; private init; } = new([]);

    /// <summary>The English files that others are made from; the scanners count nothing in them.</summary>
    public FileSet Templates { get; private init; } = new([]);

    public IReadOnlySet<string> FormatParameters { get; private init; } = new HashSet<string>();
    public IReadOnlySet<string> TechnicalParameters { get; private init; } = new HashSet<string>();
    public MemberPatterns TechnicalApis { get; private init; } = new([]);

    /// <summary>The names of methods that take a key, whatever type they belong to.</summary>
    public IReadOnlySet<string> KeyMethods { get; private init; } = new HashSet<string>();

    /// <summary>Properties of controls that hold no text: a bare name for every type, or a full name.</summary>
    public IReadOnlySet<string> UiKeyProperties { get; private init; } = new HashSet<string>();

    /// <summary>The members that put a text before a person, with the role that the text gets.</summary>
    public MemberPatterns Sinks { get; private init; } = new([]);

    /// <summary>The members that build a document in English on purpose.</summary>
    public MemberPatterns EnglishDocuments { get; private init; } = new([]);

    /// <summary>The members that may render texts in English, or in another language than that of the interface.</summary>
    public MemberPatterns EnglishScopeSites { get; private init; } = new([]);
    public MemberPatterns LanguageScopeSites { get; private init; } = new([]);

    /// <summary>A file with an error is read as far as it goes.</summary>
    public static PositionsFile Read(Repository repository, Findings findings)
    {
        var (source, root) = repository.ReadJson(Repository.Positions, findings);
        if (source is null || root is null) return new PositionsFile();
        var fields = new Fields(root, "the file", source, findings);
        fields.Integer("version", Version, Version, required: true);
        var positions = new PositionsFile
        {
            Logging = Members("logging"),
            WorkerFiles = new FileSet(Names("workerFiles")),
            WorkerMembers = Members("workerMembers"),
            TerminalSinks = Members("terminalSinks"),
            Templates = new FileSet(Names("templates")),
            FormatParameters = Names("formatParameters"),
            TechnicalParameters = Names("technicalParameters"),
            TechnicalApis = Members("technicalApis"),
            KeyMethods = Names("keyMethods"),
            UiKeyProperties = Names("uiKeyProperties"),
            Sinks = new MemberPatterns((fields.List("sinks", required: true)?.Items ?? []).Select(Sink).OfType<MemberPattern>()),
            EnglishDocuments = Members("englishDocuments"),
            EnglishScopeSites = Members("englishScopeSites"),
            LanguageScopeSites = Members("languageScopeSites"),
        };
        fields.Done();
        return positions;

        HashSet<string> Names(string name) => new((fields.Texts(name, required: true) ?? []).Select(t => t.Text), StringComparer.Ordinal);

        MemberPatterns Members(string name) => new((fields.Texts(name, required: true) ?? []).Select(t => new MemberPattern(t.Text)));

        MemberPattern? Sink(JsonValue value)
        {
            var sink = new Fields(value, "a sink", source, findings);
            string? member = sink.Text("member", required: true), role = sink.Choice("role", CatalogSchema.Roles, required: true);
            sink.Done();
            return member is null || role is null ? null : new MemberPattern(member, role);
        }
    }
}
