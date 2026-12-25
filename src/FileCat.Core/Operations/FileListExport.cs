using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;

namespace FileCat.Core.Operations;

/// <summary>A named, metadata-only file-list format. Scope and destination are chosen for each export.</summary>
public sealed record FileListRule(string Name, [Technical] string Template, bool Recursive = false,
    bool IncludeFiles = true, bool IncludeFolders = true)
{
    /// <summary>A built-in rule's own token, whatever its name reads; null for a rule of the user. It is not stored.</summary>
    [Technical]
    [JsonIgnore] public string? Id { get; init; }

    // l10n: stored-form (the names by which settings of earlier versions hold these rules)
    public static readonly FileListRule[] BuiltIns =
    [
        new("Names and folders", "{RelativePath}") { Id = "names" },
        new("All info", "{Type}\t{Size}\t{Modified}\t{RelativePath}") { Id = "all" },
        new("Files only", "{RelativePath}", IncludeFolders: false) { Id = "files" },
        new("Full paths", "{Path}") { Id = "paths" },
    ];

    /// <summary>
    /// The token of the built-in rule that has this name, or null. A new rule may not take such a name, and a saved rule
    /// that has one (an earlier version let settings hold it) stays in the settings but is not listed.
    /// </summary>
    public static string? BuiltInId(string name) =>
        BuiltIns.FirstOrDefault(rule => rule.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Id;
}

/// <summary>
/// Lists provider metadata without opening file content. A provider issue or changed selection refuses the entire
/// result. Recursive export never follows directory links, and bounded output keeps a remote or hostile tree finite.
/// </summary>
public static class FileListExport
{
    public const int MaxEntries = 100_000;
    public const int MaxCharacters = 8 * 1024 * 1024;
    public const int MaxDepth = 64;
    [Technical]
    private static readonly HashSet<string> Tokens = new(StringComparer.OrdinalIgnoreCase)
        { "Name", "Filename", "Ext", "Size", "Modified", "Created", "Path", "RelativePath", "Type" };

    /// <summary>Why the rule makes no list, or null.</summary>
    public static LocalizedText? Validate(FileListRule rule)
    {
        if (!rule.IncludeFiles && !rule.IncludeFolders) return OperationsMsg.IncludeFilesFoldersBothText;
        if (string.IsNullOrWhiteSpace(rule.Template)) return OperationsMsg.EnterLineFormatText;
        if (rule.Template.Length > 4096) return OperationsMsg.LineFormatTooLongLimitCharactersText(4_096);
        try { Parse(rule.Template, _ => string.Empty); return null; }
        catch (FormatException ex) { return ErrorText.ForPeople(ex); }
    }

    public static async Task<string> GenerateAsync(ProviderRegistry providers, Location root,
        IReadOnlyCollection<ItemRef>? selected, FileListRule rule, CancellationToken cancellationToken)
    {
        if (Validate(rule) is { } problem) throw Fault.New<FormatException>(problem);
        if (root.Scheme is not (Schemes.FileSystem or Schemes.Zip or Schemes.Archive or Schemes.Ftp or Schemes.Sftp or Schemes.Mtp))
            throw Fault.New<NotSupportedException>(OperationsMsg.CreateFileListWorksFoldersArchivesText);
        var output = new StringBuilder();
        int count = 0;
        var pending = new Stack<(Location Folder, string Prefix, int Depth, HashSet<ItemRef>? Only)>();
        HashSet<ItemRef>? only = selected is null ? null : new(selected);
        if (only is { Count: 0 }) throw Fault.New<InvalidOperationException>(OperationsMsg.SelectFocusFileFolderFirstText);
        pending.Push((root, string.Empty, 0, only));
        // A Linux folder lists its items' birth times only when asked (one more call per item).
        bool created = false;
        Parse(rule.Template, token => { created |= token.Equals("created", StringComparison.OrdinalIgnoreCase); return string.Empty; });
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (folder, prefix, depth, requested) = pending.Pop();
            var provider = providers.For(folder);
            if ((provider.GetCapabilities(folder) & LocationCapabilities.Enumerate) == 0)
                throw Fault.New<NotSupportedException>(OperationsMsg.ThisFolderCannotListedCompletelyText);
            var sink = new Collector(cancellationToken) { IncludeBirthTimes = created };
            await provider.EnumerateAsync(folder, sink, cancellationToken).ConfigureAwait(false);
            if (sink.Issues.Count > 0)
                throw Fault.New<IOException>(OperationsMsg.ListNotExportedBecauseFolderCouldText(sink.Issues[0]));
            var children = new List<(Location Folder, string Prefix)>();
            foreach (var entry in sink.Entries.OrderBy(e => e.Kind == EntryKind.Directory ? 0 : 1)
                         .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(e => e.Name, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.Kind == EntryKind.Parent) continue;
                var item = provider.GetItemRef(folder, entry);
                if (requested is not null && !requested.Remove(item)) continue;
                if (entry.Kind is not (EntryKind.File or EntryKind.Directory)) continue;
                if (++count > MaxEntries) throw Fault.New<InvalidDataException>(OperationsMsg.ListExceedsCountEntriesNarrowSelectionText(MaxEntries));
                string relative = prefix + entry.Name;
                if (entry.Kind == EntryKind.File && rule.IncludeFiles || entry.Kind == EntryKind.Directory && rule.IncludeFolders)
                {
                    string path = item.FileSystemPath ?? provider.GetDisplayPath(folder).TrimEnd('/', '\\') + "/" + entry.Name;
                    string line = Format(rule.Template, entry, path, relative);
                    if (output.Length + line.Length + Environment.NewLine.Length > MaxCharacters)
                        throw Fault.New<InvalidDataException>(OperationsMsg.ListExceeds8MillionCharactersNarrowText);
                    output.Append(line).AppendLine();
                }
                if (rule.Recursive && entry.Kind == EntryKind.Directory && !entry.Has(EntryFlags.Link))
                {
                    if (depth >= MaxDepth) throw Fault.New<InvalidDataException>(OperationsMsg.ListExceeds64FolderLevelsNarrowText);
                    var child = provider.GetChildLocation(folder, entry);
                    if (child is null || child.Scheme != folder.Scheme)
                        throw Fault.New<IOException>(OperationsMsg.SelectedSubfolderCouldNotOpenedNameText(entry.Name));
                    children.Add((child, relative + "/"));
                }
            }
            if (requested is { Count: > 0 }) throw Fault.New<IOException>(OperationsMsg.SelectionChangedWhileListBeingCreatedText);
            for (int i = children.Count - 1; i >= 0; i--)
                pending.Push((children[i].Folder, children[i].Prefix, depth + 1, null));
        }
        string result = output.ToString();
        if (Encoding.UTF8.GetByteCount(result) > 8 * 1024 * 1024)
            throw Fault.New<InvalidDataException>(OperationsMsg.ListExceedsSizeUtf8TextText(8L << 20));
        return result;
    }

    public static string Format(string template, EntryData entry, string path, string relativePath)
    {
        string Value(string token) => token.ToLowerInvariant() switch
        {
            "name" => entry.Name,
            "filename" => entry.Kind == EntryKind.Directory ? entry.Name : NameParts.GetStem(entry.Name),
            "ext" => entry.Kind == EntryKind.Directory ? string.Empty : entry.Extension,
            "size" => entry.Size >= 0 && entry.Kind == EntryKind.File ? entry.Size.ToString(CultureInfo.InvariantCulture) : string.Empty,
            "modified" => entry.ModifiedUtc?.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture) ?? string.Empty,
            "created" => entry.CreatedUtc?.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture) ?? string.Empty,
            "path" => path,
            "relativepath" => relativePath,
            "type" => TypeWord(entry.Kind),
            _ => throw Fault.New<FormatException>(OperationsMsg.UnknownFieldTokenText(token)),
        };
        return Parse(template, token => Escape(Value(token)));
    }

    // l10n: stored-form (the words of a file list, which other programs read)
    private static string TypeWord(EntryKind kind) => kind == EntryKind.Directory ? "Folder" : "File";

    private static string Escape(string value) => value.Replace("\r", "\\r", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal).Replace("\t", "\\t", StringComparison.Ordinal);

    private static string Parse(string template, Func<string, string> value)
    {
        var output = new StringBuilder(template.Length);
        for (int i = 0; i < template.Length; i++)
        {
            if (template[i] == '{')
            {
                if (i + 1 < template.Length && template[i + 1] == '{') { output.Append('{'); i++; continue; }
                int end = template.IndexOf('}', i + 1);
                if (end < 0) throw Fault.New<FormatException>(OperationsMsg.CloseEachFieldWithText);
                string token = template[(i + 1)..end];
                if (!Tokens.Contains(token)) throw Fault.New<FormatException>(OperationsMsg.UnknownFieldTokenText(token));
                output.Append(value(token));
                i = end;
            }
            else if (template[i] == '}')
            {
                if (i + 1 < template.Length && template[i + 1] == '}') { output.Append('}'); i++; }
                else throw Fault.New<FormatException>(OperationsMsg.UseLiteralText);
            }
            else output.Append(template[i]);
        }
        return output.ToString();
    }

    private sealed class Collector(CancellationToken cancellationToken) : IEnumerationSink
    {
        public bool Whole => true;
        public bool IncludeBirthTimes { get; init; }
        public List<EntryData> Entries { get; } = [];
        public List<LocalizedText> Issues { get; } = [];
        public void AddBatch(ReadOnlySpan<EntryData> entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Entries.Count + entries.Length > MaxEntries) throw Fault.New<InvalidDataException>(OperationsMsg.FolderExceedsFileListEntryLimitText);
            foreach (var entry in entries) Entries.Add(entry);
        }
        public void ReportIssue(LocalizedText message) { if (Issues.Count == 0) Issues.Add(message); }
    }
}
