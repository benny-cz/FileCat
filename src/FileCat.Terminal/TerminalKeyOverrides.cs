using System.Text.Json;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

/// <summary>
/// Terminal key overrides, kept apart from the desktop's presentation settings: a JSON object that maps a shared
/// command id to its complete list of chords, for example <c>{ "file.copy": ["F5", "Alt+C"] }</c>. A missing file
/// means the defaults; an unreadable, oversized or malformed file is ignored as a whole and reported.
/// <para>
/// Beside the command ids the file holds two terminal-only kinds of entry (M-47): <c>"navigation": "vi"</c>, which turns
/// on vi's keys, and the movement ids of <see cref="TerminalMoves"/> (<c>"move.down": ["J", "Ctrl+N"]</c>), whose chords
/// may be two keys pressed in turn (<c>"g g"</c>). Neither is a command of the registry the desktop shares.
/// </para>
/// </summary>
internal static class TerminalKeyOverrides
{
    [Technical]
    internal const string FileName = "terminal-keys.json";

    /// <summary>The reserved entry beside the command ids that chooses the navigation keys.</summary>
    [Technical]
    internal const string NavigationEntry = "navigation";

    /// <summary>What the messages show as an array of chords.</summary>
    [Technical]
    private const string ChordsExample = "[\"F5\", \"Alt+C\"]";

    private const int MaxBytes = 64 * 1024;

    /// <summary>The navigation the file chose: vi's keys or not, and the movement entries it gave.</summary>
    internal sealed record Navigation(bool Vi, IReadOnlyDictionary<string, string[]> Moves)
    {
        internal static readonly Navigation Default = new(false, new Dictionary<string, string[]>(StringComparer.Ordinal));
    }

    internal static IReadOnlyDictionary<string, string[]>? Load(string? path, CommandRegistry registry, out LocalizedText? problem) =>
        Load(path, registry, out problem, out _);

    internal static IReadOnlyDictionary<string, string[]>? Load(string? path, CommandRegistry registry, out LocalizedText? problem,
        out Navigation navigation)
    {
        problem = null;
        navigation = Navigation.Default;
        if (path is null || !File.Exists(path)) return null;
        try
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is not null || info.Length > MaxBytes)
            {
                problem = TerminalMsg.KeyFileLinkOrTooLargeText(FileName, MaxBytes);
                return null;
            }
            using var document = JsonDocument.Parse(File.ReadAllBytes(path),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 4 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                problem = TerminalMsg.KeyFileMustJsonObjectText(FileName);
                return null;
            }
            var overrides = new Dictionary<string, string[]>(StringComparer.Ordinal);
            var moves = new Dictionary<string, string[]>(StringComparer.Ordinal);
            bool vi = false;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Name == NavigationEntry)
                {
                    // "vi" turns vi's keys on; "default" names the keys FileCat has without it.
                    string? value = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
                    if (value is not ("vi" or "default"))
                    {
                        problem = TerminalMsg.KeyFileNavigationUnknownText(FileName,
                            TerminalEvidence.OutsideText(property.Value.GetRawText()));
                        return null;
                    }
                    vi = value == "vi";
                    continue;
                }
                bool move = TerminalMoves.IsId(property.Name);
                if (!move && registry.Get(property.Name) is null)
                {
                    problem = TerminalMsg.KeyFileUnknownCommandText(FileName, TerminalEvidence.OutsideText(property.Name));
                    return null;
                }
                if (property.Value.ValueKind != JsonValueKind.Array ||
                    property.Value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
                {
                    problem = TerminalMsg.KeyFileNeedsChordsText(FileName, TerminalEvidence.OutsideText(property.Name), ChordsExample);
                    return null;
                }
                var chords = property.Value.EnumerateArray().Select(item => item.GetString()!).ToArray();
                // A movement's chord may be two keys in turn ("g g"); a command's is one chord.
                if (chords.FirstOrDefault(chord => move ? !TerminalMoves.TryParse(chord, out _, out _) : !KeyChord.TryParse(chord, out _))
                    is { } invalid)
                {
                    problem = TerminalMsg.KeyFileNotKeyChordText(FileName, TerminalEvidence.OutsideText(invalid));
                    return null;
                }
                (move ? moves : overrides)[property.Name] = chords;
            }
            navigation = new Navigation(vi, moves);
            return overrides;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            problem = TerminalMsg.KeyFileCouldNotReadText(FileName, ErrorText.ForPeople(ex));
            return null;
        }
    }
}
