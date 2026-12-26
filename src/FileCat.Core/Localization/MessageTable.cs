// l10n-file: technical (the localization runtime itself: these texts go to the log and stay English)
using System.Reflection;

namespace FileCat.Core.Localization;

/// <summary>Hands out bytes of an assembly's own data. Who needs them asks for them; nothing copies them.</summary>
public delegate ReadOnlySpan<byte> StaticBytes();

/// <summary>
/// The texts of one component in every language of the build. The generated <c>MessageIndex</c> of each assembly has one. A
/// catalog is opened at the first text that needs it.
/// </summary>
public sealed class MessageTable
{
    private readonly Assembly? _assembly;
    private readonly IReadOnlyDictionary<string, byte[]>? _catalogsForTest;
    private readonly byte[] _shapeHash;
    private readonly byte[] _layouts;
    private readonly StaticBytes _descriptors;

    private readonly Lock _opening = KeptSystemError.NewLock();
    private Served? _opened, _last;
    private MessageTemplate? _noText;
    private IReadOnlyDictionary<string, MessageDescriptor>? _described;

    // What a diagnostic line was written for already.
    private HashSet<int>? _withoutVariant, _fellBack;
    private bool _isReported;

    /// <param name="assembly">The assembly that the catalogs are resources of.</param>
    /// <param name="shapeHash">The hash of the messages that the index was generated from; a catalog has to have the same.</param>
    /// <param name="slotLayout">Four bytes per message (<see cref="MessageLayout"/>).</param>
    /// <param name="descriptors">What a stored reference to a message needs (<c>CATALOG_FORMAT.md</c> §10.2). These bytes are the
    /// largest part of the index, and most starts never read them.</param>
    public MessageTable(Assembly assembly, string component, ReadOnlySpan<byte> shapeHash, ReadOnlySpan<byte> slotLayout, StaticBytes descriptors)
        : this(assembly, null, component, shapeHash, slotLayout, descriptors)
    {
    }

    private MessageTable(Assembly? assembly, IReadOnlyDictionary<string, byte[]>? catalogsForTest, string component,
        ReadOnlySpan<byte> shapeHash, ReadOnlySpan<byte> slotLayout, StaticBytes descriptors)
    {
        (_assembly, _catalogsForTest, Component) = (assembly, catalogsForTest, component);
        (_shapeHash, _layouts, _descriptors) = (shapeHash.ToArray(), slotLayout.ToArray(), descriptors);
    }

    /// <summary>The component's name, for example "FileCat.Core".</summary>
    public string Component { get; }

    /// <summary>A table whose catalogs are in memory, by the ID of their language.</summary>
    internal static MessageTable ForTest(string component, IReadOnlyDictionary<string, byte[]> catalogsByLanguage,
        ReadOnlySpan<byte> shapeHash, ReadOnlySpan<byte> slotLayout, ReadOnlySpan<byte> descriptors)
    {
        byte[] bytes = descriptors.ToArray();
        return new(null, catalogsByLanguage, component, shapeHash, slotLayout, () => bytes);
    }

    /// <summary>A message with its values.</summary>
    internal string Format(Rendering rendering, int message, int variant, long count, bool plural, int step, ReadOnlySpan<MessageArg> args)
    {
        string text = MessageFormatter.Format(rendering, Template(rendering.Language, message, variant, count, plural, step), args, out bool fellBack);
        if (fellBack) ReportFallback(message);
        return text;
    }

    /// <summary>
    /// A message's text in a language, in English when the language has none, and the notice of a damaged installation when
    /// there is no English either.
    /// </summary>
    internal MessageTemplate Template(UiLanguage language, int message, int variant, long count, bool plural, int step)
    {
        var last = _last;
        if (last is null || !ReferenceEquals(last.For, language)) _last = last = Open(language);
        if (last.Catalog is not { } catalog)
            return _noText ??= new MessageTemplate($"FileCat cannot read its own text ({Component}). Reinstall FileCat.", isLeftToRight: true); // l10n: technical (shown when no catalog can be read)
        var layout = MessageLayout.At(_layouts, message);
        int slot = catalog.Slot(message, layout, variant, count, plural, step);

        // One category of a language can hold numbers that English writes in two ways (1 and 21 in Russian), so an English
        // text that depends on a number is chosen by the English rule.
        if (layout.IsPlural && !ReferenceEquals(catalog.Language, LanguageRegistry.English)
            && (layout.Flags.HasFlag(MessageFlags.English) || catalog.Reader.State(slot) == SlotState.Missing)
            && Open(LanguageRegistry.English).Catalog is { } english)
        {
            catalog = english;
            slot = catalog.Slot(message, layout, variant, count, plural, step);
        }
        return catalog.Templates[slot] ??= new MessageTemplate(catalog.Reader.Text(slot),
            isLeftToRight: ReferenceEquals(catalog.Language, LanguageRegistry.English) || catalog.Reader.State(slot) == SlotState.Missing
                || (layout.Flags & (MessageFlags.English | MessageFlags.Sides)) != 0,
            isSpoken: layout.Flags.HasFlag(MessageFlags.Spoken), isKeyRow: layout.Flags.HasFlag(MessageFlags.Keys),
            isUnmarked: layout.Flags.HasFlag(MessageFlags.Unmarked), hasAccessKey: layout.Flags.HasFlag(MessageFlags.Mnemonics));
    }

    /// <summary>Whether a person has to read the whole text of a message before acting.</summary>
    internal bool IsReadBeforeActing(int message) => MessageLayout.At(_layouts, message).Flags.HasFlag(MessageFlags.ReadBeforeActing);

    /// <summary>What a stored text needs to know about one of the deferred messages; null for an ID that is none of them.</summary>
    /// <param name="id">The message's ID without a member, for example "Core.JobTitles.CopyName".</param>
    internal MessageDescriptor? Describe(string id) => Descriptors().GetValueOrDefault(id);

    internal MessageDescriptor? Describe(int message) => Descriptors().Values.FirstOrDefault(d => d.Message == message);

    private IReadOnlyDictionary<string, MessageDescriptor> Descriptors()
    {
        using var kept = new KeptSystemError();
        lock (_opening) return _described ??= ReadDescriptors();
    }

    private IReadOnlyDictionary<string, MessageDescriptor> ReadDescriptors()
    {
        if (MessageDescriptor.Read(_descriptors(), _layouts.Length / MessageLayout.Length) is { } all) return all;
        Loc.Report($"the message descriptors of {Component} were not used: they are damaged");
        return new Dictionary<string, MessageDescriptor>();
    }

    /// <summary>Gives a language of a test its texts, before the first use of one.</summary>
    internal void OpenForTest(UiLanguage language, byte[] catalog)
    {
        if (!CatalogReader.TryOpen(catalog, _shapeHash, _layouts, language.Categories.Length, out var reader, out string? problem))
            throw new ArgumentException($"The catalog cannot be used: {problem}.", nameof(catalog));
        lock (_opening) _opened = new Served(language, new Catalog(language, reader!), _opened);
    }

    private Served Open(UiLanguage language)
    {
        using var kept = new KeptSystemError();
        lock (_opening)
        {
            for (var known = _opened; known is not null; known = known.Next)
                if (ReferenceEquals(known.For, language)) return known;
            CatalogReader? reader = null;
            if (!TryOpen(language, out reader, out string? problem) && !_isReported)
            {
                _isReported = true;
                Loc.Report($"catalog {Component}/{language.Id} was not used: {problem}");
            }
            var catalog = reader is not null ? new Catalog(language, reader)
                : ReferenceEquals(language, LanguageRegistry.English) ? null : Open(LanguageRegistry.English).Catalog;
            return _opened = new Served(language, catalog, _opened);
        }
    }

    private bool TryOpen(UiLanguage language, out CatalogReader? reader, out string? problem)
    {
        (reader, problem) = (null, "it is missing");
        if (_catalogsForTest is not null)
            return _catalogsForTest.TryGetValue(language.Id, out var bytes)
                && CatalogReader.TryOpen(bytes, _shapeHash, _layouts, language.Categories.Length, out reader, out problem);
        var resource = _assembly!.GetManifestResourceStream(CatalogFormat.ResourcePrefix + language.Id);
        return resource is not null && CatalogReader.TryOpen(resource, _shapeHash, _layouts, language.Categories.Length, out reader, out problem);
    }

    private void ReportFallback(int message)
    {
        if (IsFirst(ref _fellBack, message)) Loc.Report($"l10n-fallback {DescribeMessage(message)}");
    }

    /// <summary>True at the first call for a message, so that a missing variant is reported once.</summary>
    internal bool IsFirstWithoutVariant(int message) => IsFirst(ref _withoutVariant, message);

    private bool IsFirst(ref HashSet<int>? reported, int message)
    {
        lock (_opening) return (reported ??= []).Add(message);
    }

    /// <summary>
    /// A message's ID, for a diagnostic line. The assembly holds it only as the name of the message's constant.
    /// </summary>
    internal string DescribeMessage(int message)
    {
        const string prefix = "FileCat.";
        string component = Component.StartsWith(prefix, StringComparison.Ordinal) ? Component[prefix.Length..] : Component;
        var constant = _assembly?.GetType(Component + ".Messages.MessageIndex")?.GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .FirstOrDefault(f => f.IsLiteral && f.GetRawConstantValue() is int value && value == message);
        return constant is null ? $"{component}, message {message}" : $"{component}.{constant.Name.Replace('_', '.')}";
    }

    /// <summary>What answers for a language: its own catalog, the English one or none.</summary>
    /// <param name="Next">The language that was opened before.</param>
    private sealed record Served(UiLanguage For, Catalog? Catalog, Served? Next);

    private sealed class Catalog(UiLanguage language, CatalogReader reader)
    {
        public UiLanguage Language { get; } = language;
        public CatalogReader Reader { get; } = reader;

        /// <summary>The templates of the slots that were used so far. Two threads can make one twice, which does no harm.</summary>
        public MessageTemplate?[] Templates { get; } = new MessageTemplate?[reader.Slots];

        /// <summary>The slot of a text; the message's first one for a variant or a step that it does not have.</summary>
        public int Slot(int message, in MessageLayout layout, int variant, long count, bool plural, int step)
        {
            int first = Reader.FirstSlot(message);
            if ((uint)variant >= (uint)layout.Members || (uint)step >= (uint)layout.Steps) return first;
            int category = plural && layout.IsPlural ? Language.CategoryIndex(PluralOperands.From(count)) : 0;
            return first + layout.Slot(variant, category, step, Language.Categories.Length);
        }
    }
}
