using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

/// <summary>Ordinary-session command preferences loaded from the terminal profile.</summary>
internal sealed class TerminalCommandSettings
{
    [Technical]
    internal const string FileName = "terminal-commands.json";
    private const int MaximumBytes = 64 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public bool EnterToOpen { get; init; }
    public bool WaitAfterCommand { get; init; } = true;

    /// <summary>The panels keep a command line open, and what is typed goes into it; off, ; opens one for one command.</summary>
    public bool CommandLineAlwaysOpen { get; init; }
    public OpenerRule[] Openers { get; init; } = [];

    public TerminalCommandSettings() { }

    internal sealed record OpenerRule(string Extension, string Program, string[] Arguments);

    internal static string? PathBeside(string? keyFile) => keyFile is null ? null :
        Path.Join(Path.GetDirectoryName(keyFile), FileName);

    internal static TerminalCommandSettings Read(string? path, out LocalizedText? problem)
    {
        problem = null;
        if (path is null) return new();
        try { return ReadBytes(path) is { } bytes ? Parse(bytes) : new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            problem = TerminalMsg.CommandProfileCouldNotReadText(FileName);
            return new();
        }
    }

    /// <summary>The file's bytes, or null when there is no file; an unusual or oversized one is refused.</summary>
    private static byte[]? ReadBytes(string path)
    {
        if (!TerminalLocalFacts.Exists(path)) return null;
        if (!TerminalLocalFacts.IsOrdinaryFile(path)) throw new IOException();
        var bytes = new byte[MaximumBytes + 1];
        using var stream = File.OpenRead(path);
        int count = stream.ReadAtLeast(bytes, bytes.Length, false);
        return count <= MaximumBytes ? bytes[..count] : throw new IOException();
    }

    private static ReadOnlySpan<byte> Mark => [0xef, 0xbb, 0xbf];

    private static TerminalCommandSettings Parse(ReadOnlySpan<byte> json)
    {
        if (json.StartsWith(Mark)) json = json[Mark.Length..];
        var settings = JsonSerializer.Deserialize<TerminalCommandSettings>(json, JsonOptions);
        return settings?.Openers is not null && settings.Openers.All(Valid) ? settings : throw new JsonException();
    }

    /// <summary>
    /// Saves whether the command line stays open: that one value in the file changes, and openers, comments and spacing stay
    /// as they were written. False, with why, when it cannot be saved; a file FileCat cannot read is left as it is.
    /// </summary>
    internal static bool SaveCommandLineAlwaysOpen(string? path, bool open, out LocalizedText? problem)
    {
        problem = null;
        if (path is null)
        {
            problem = TerminalMsg.NoSettingsFolderSoThisLastsText;
            return false;
        }
        if (ProcessAuthority.IsElevatedOrRoot)
        {
            problem = TerminalMsg.ElevatedSessionSavesNothingSoThisLastsText;
            return false;
        }
        try
        {
            WorkspaceAutosaveSlot.WithShortWriterLock(path, verify =>
            {
                byte[]? before;
                byte[] after;
                try { after = WithCommandLineAlwaysOpen(before = ReadBytes(path), open); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
                { throw Fault.New<IOException>(TerminalMsg.CommandFileCouldNotReadSoLeftText(FileName), ex); }
                if (after.Length > MaximumBytes) throw Fault.New<IOException>(TerminalMsg.CommandFileTooLargeToReadAgainText(FileName));
                verify();
                JsonFileStore.SaveSettingsBytes(path, after, () => before is null ? !TerminalLocalFacts.Exists(path)
                    : ReadBytes(path) is { } now && now.AsSpan().SequenceEqual(before));
            });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            problem = ErrorText.ForPeople(ex);
            return false;
        }
    }

    /// <summary>The settings text with this one value changed, or added at its start.</summary>
    internal static byte[] WithCommandLineAlwaysOpen(byte[]? text, bool open)
    {
        // l10n: technical (a setting as the file holds it)
        string value = open ? "true" : "false", setting = "\"commandLineAlwaysOpen\": " + value;
        if (text is null) return Encoding.UTF8.GetBytes("{\n  " + setting + "\n}\n");
        var before = Parse(text);
        int mark = text.AsSpan().StartsWith(Mark) ? Mark.Length : 0;
        var reader = new Utf8JsonReader(text.AsSpan(mark), new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        reader.Read();
        int brace = mark + (int)reader.BytesConsumed, first = -1;
        (int Start, int End)? found = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (first < 0) first = mark + (int)reader.TokenStartIndex;
            bool mine = reader.ValueTextEquals("commandLineAlwaysOpen"u8);
            reader.Read();
            int start = mark + (int)reader.TokenStartIndex;
            reader.Skip();
            // A name written twice counts as its last value does.
            if (mine) found = (start, mark + (int)reader.BytesConsumed);
        }
        string change = value;
        if (found is null)
        {
            string line = text.AsSpan().IndexOf("\r\n"u8) >= 0 ? "\r\n" : "\n";
            string ahead = Encoding.UTF8.GetString(text.AsSpan(brace, Math.Max(0, first - brace)));
            int row = ahead.LastIndexOf('\n') + 1;
            string indent = ahead[row..][..^ahead[row..].TrimStart(' ', '\t').Length];
            // On a line of its own, indented as the first setting is; on the same line where the file is one line.
            change = first < 0 ? line + "  " + setting + line : (row == 0 ? " " : line + indent) + setting + ",";
        }
        var (from, to) = found ?? (brace, brace);
        byte[] after = [.. text.AsSpan(0, from), .. Encoding.UTF8.GetBytes(change), .. text.AsSpan(to)];
        var read = Parse(after);
        if (read.CommandLineAlwaysOpen != open || read.EnterToOpen != before.EnterToOpen ||
            read.WaitAfterCommand != before.WaitAfterCommand || read.Openers.Length != before.Openers.Length)
            throw new JsonException();
        return after;
    }

    private static bool Valid(OpenerRule? rule) => rule is
        { Extension.Length: > 1, Program.Length: > 0, Arguments: not null } &&
        rule.Extension[0] == '.' && rule.Extension.Skip(1).All(char.IsLetterOrDigit) &&
        !rule.Program.Any(char.IsControl) && Path.IsPathFullyQualified(rule.Program) &&
        rule.Arguments.All(arg => arg is not null && !arg.Any(char.IsControl));

    internal OpenerRule? Match(string name, out LocalizedText? problem)
    {
        problem = null;
        if (!EnterToOpen) return null;
        string extension = Path.GetExtension(name);
        var matches = Openers.Where(rule => string.Equals(rule.Extension, extension, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (matches.Length != 1)
        {
            problem = matches.Length == 0 ? TerminalMsg.NoOpenerConfiguredText() : TerminalMsg.MoreThanOneOpenerConfiguredText(FileName);
            return null;
        }
        return matches[0];
    }
}
