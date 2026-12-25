// l10n-file: technical (the localization runtime itself: these texts go to the log and stay English)
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FileCat.Core.State;

namespace FileCat.Core.Localization;

/// <summary>The program that a person looks at. The desktop application and filecat-tui share the choice of a language, and each asks and tells for itself.</summary>
public enum FrontEnd { Desktop, Terminal }

/// <summary>The language that a person has chosen, and what FileCat has asked and told about languages so far.</summary>
/// <param name="Language">"System" or a language's ID as it is stored, also one that this build does not know.</param>
/// <param name="OfferedDesktop">The languages whose offer was answered or closed in the desktop application.</param>
/// <param name="OfferedTerminal">The same for filecat-tui.</param>
/// <param name="DisabledNoticeShown">The chosen languages that the person knows this version does not include.</param>
/// <param name="FontNoticeShown">The languages that the person knows no installed font can show.</param>
/// <param name="ReadOnly">A newer FileCat has written the file, so this one does not change it.</param>
public sealed record LanguageChoice(string Language, IReadOnlyList<string> OfferedDesktop, IReadOnlyList<string> OfferedTerminal,
    IReadOnlyList<string> DisabledNoticeShown, IReadOnlyList<string> FontNoticeShown, bool ReadOnly)
{
    /// <summary>The value of <see cref="Language"/> that leaves the choice to the operating system's list.</summary>
    public const string FollowsSystem = "System";

    public static LanguageChoice Default { get; } = new(FollowsSystem, [], [], [], [], ReadOnly: false);

    internal IReadOnlyList<string> Offered(FrontEnd frontEnd) => frontEnd == FrontEnd.Desktop ? OfferedDesktop : OfferedTerminal;
}

/// <summary>What is to change in the stored choice. Everything else in the file stays as it is then.</summary>
public sealed class LanguageChoiceEdit
{
    private readonly List<Addition> _additions = [];

    /// <summary>"System" or a language's ID; null leaves the choice as it is.</summary>
    public string? Language { get; set; }

    public void AddOffered(FrontEnd frontEnd, string id) =>
        _additions.Add(new Addition(LanguageChoiceFile.Offered, frontEnd == FrontEnd.Desktop ? LanguageChoiceFile.Desktop : LanguageChoiceFile.Terminal, id));

    public void AddDisabledNotice(string id) => _additions.Add(new Addition(null, LanguageChoiceFile.DisabledNotices, id));

    public void AddFontNotice(string id) => _additions.Add(new Addition(null, LanguageChoiceFile.FontNotices, id));

    internal IReadOnlyList<Addition> Additions => _additions;

    /// <param name="Group">The member that holds the list, or null for a list of the file itself.</param>
    internal sealed record Addition(string? Group, string List, string Id);
}

/// <summary>
/// The person's choice of a language in <c>language.json</c>, which the desktop application and filecat-tui share. An elevated
/// process neither reads nor writes it.
/// </summary>
public static class LanguageChoiceFile
{
    public const string FileName = "language.json";

    internal const string Offered = "previewOffered", Desktop = "desktop", Terminal = "terminal",
        DisabledNotices = "disabledNoticeShown", FontNotices = "fontNoticeShown";

    private const string Version = "schemaVersion", Language = "language";
    private const int CurrentVersion = 1, MostBytes = 4 * 1024;

    // As every settings file: a person may have written it. A name that stands there twice has no one value.
    private static readonly JsonDocumentOptions Leniently = new()
    {
        CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, AllowDuplicateProperties = false,
    };

    /// <summary>The stored choice; the default for a file that is missing or that cannot be read. It never throws.</summary>
    public static LanguageChoice Read(string settingsDirectory)
    {
        if (ProcessAuthority.IsElevatedOrRoot) return LanguageChoice.Default;
        try
        {
            string path = PathIn(settingsDirectory);
            // Most profiles have no such file. Asked this way its absence is no exception, which would cost every start two milliseconds.
            if ((int)new FileInfo(path).Attributes == -1) return LanguageChoice.Default;
            return ReadPrimary(path) is { } bytes ? Of(Parse(bytes)) : LanguageChoice.Default;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Loc.Report($"{FileName} was not read: {ex.Message}");
            return LanguageChoice.Default;
        }
    }

    /// <summary>
    /// Changes the file and nothing in it but what the edit names, whatever another FileCat has written since. It fails for a
    /// file that this FileCat cannot read whole or that a newer one has written, and leaves it as it is.
    /// </summary>
    /// <returns>False when the change was not saved. The reason is a diagnostic line.</returns>
    public static bool Update(string settingsDirectory, Action<LanguageChoiceEdit> edit)
    {
        var changes = new LanguageChoiceEdit();
        edit(changes);
        bool isPublished = false;
        try
        {
            if (ProcessAuthority.IsElevatedOrRoot) throw new IOException($"FileCat is running as {(OperatingSystem.IsWindows() ? "administrator" : "root")}");
            string path = PathIn(settingsDirectory);
            WorkspaceAutosaveSlot.WithShortWriterLock(path, verify => isPublished = Publish(path, changes, verify));
            return true;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Loc.Report(isPublished ? $"{FileName} was changed, but perhaps not by this FileCat alone: {ex.Message}" : $"{FileName} was not changed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Reads the file, changes it and puts it in its place, all while this process alone may write it.</summary>
    private static bool Publish(string path, LanguageChoiceEdit changes, Action verifyClaim)
    {
        byte[]? before = ReadPrimary(path);
        var file = before is null ? NewFile() : Parse(before);
        if (VersionOf(file) > CurrentVersion) throw new IOException("a newer FileCat has written it");
        if (!Apply(changes, file) && before is not null) return false;
        byte[] after = Encoding.UTF8.GetBytes(file.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        if (after.Length > MostBytes) throw new IOException($"it would have more than {MostBytes} bytes");
        JsonFileStore.SaveSettingsBytes(path, after, () =>
        {
            verifyClaim();
            return ReadPrimary(path) is { } now ? before is not null && now.AsSpan().SequenceEqual(before) : before is null;
        });
        return true;
    }

    /// <returns>Whether anything has changed.</returns>
    private static bool Apply(LanguageChoiceEdit changes, JsonObject file)
    {
        bool isChanged = false;
        if (changes.Language is { } language && TextOf(file[Language]) != language)
        {
            file[Language] = language;
            isChanged = true;
        }
        foreach (var addition in changes.Additions)
        {
            var group = addition.Group is null ? file : Member(file, addition.Group, new JsonObject());
            var list = Member(group, addition.List, new JsonArray());
            if (TextsOf(list).Contains(addition.Id)) continue;
            list.Add(addition.Id);
            isChanged = true;
        }
        return isChanged;
    }

    /// <summary>A member of the file, which is made when it is missing or is something else.</summary>
    private static T Member<T>(JsonObject owner, string name, T made) where T : JsonNode
    {
        if (owner[name] is T member) return member;
        owner[name] = made;
        return made;
    }

    private static LanguageChoice Of(JsonObject file)
    {
        var offered = file[Offered] as JsonObject;
        return new LanguageChoice(TextOf(file[Language]) ?? LanguageChoice.FollowsSystem, TextsOf(offered?[Desktop]), TextsOf(offered?[Terminal]),
            TextsOf(file[DisabledNotices]), TextsOf(file[FontNotices]), ReadOnly: VersionOf(file) > CurrentVersion);
    }

    private static JsonObject NewFile() => new()
    {
        [Version] = CurrentVersion,
        [Language] = LanguageChoice.FollowsSystem,
        [Offered] = new JsonObject { [Desktop] = new JsonArray(), [Terminal] = new JsonArray() },
        [DisabledNotices] = new JsonArray(),
        [FontNotices] = new JsonArray(),
    };

    private static JsonObject Parse(byte[] bytes) =>
        JsonNode.Parse(bytes, documentOptions: Leniently) as JsonObject ?? throw new IOException("it is not a JSON object");

    private static double VersionOf(JsonObject file) =>
        file[Version] is JsonValue value && value.TryGetValue(out double version) ? version : CurrentVersion;

    // A member of another type counts as missing.
    private static string? TextOf(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static string[] TextsOf(JsonNode? node)
    {
        if (node is not JsonArray items) return [];
        var texts = new List<string>(items.Count);
        foreach (var item in items)
            if (TextOf(item) is { } text) texts.Add(text);
        return [.. texts];
    }

    private static string PathIn(string settingsDirectory) => Path.Combine(settingsDirectory, FileName);

    private static byte[]? ReadPrimary(string path) => JsonFileStore.ReadPrimary(path, MostBytes);

    private static bool IsExpected(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException;
}
