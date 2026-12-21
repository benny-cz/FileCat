using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileCat.Terminal;

/// <summary>Ordinary-session command preferences loaded from the terminal profile.</summary>
internal sealed class TerminalCommandSettings
{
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
    public OpenerRule[] Openers { get; init; } = [];

    public TerminalCommandSettings() { }

    internal sealed record OpenerRule(string Extension, string Program, string[] Arguments);

    internal static string? PathBeside(string? keyFile) => keyFile is null ? null :
        Path.Join(Path.GetDirectoryName(keyFile), FileName);

    internal static TerminalCommandSettings Read(string? path, out string? problem)
    {
        problem = null;
        if (path is null) return new();
        try
        {
            if (!TerminalLocalFacts.Exists(path)) return new();
            if (!TerminalLocalFacts.IsOrdinaryFile(path)) throw new IOException();
            var bytes = new byte[MaximumBytes + 1];
            using var stream = File.OpenRead(path);
            int count = stream.ReadAtLeast(bytes, bytes.Length, false);
            if (count > MaximumBytes) throw new IOException();
            ReadOnlySpan<byte> json = bytes.AsSpan(0, count);
            if (json.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) json = json[3..];
            var settings = JsonSerializer.Deserialize<TerminalCommandSettings>(json, JsonOptions);
            if (settings?.Openers is null || settings.Openers.Any(rule => !Valid(rule))) throw new JsonException();
            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            problem = $"{FileName} could not be read as a command profile. Check its path, size and settings.";
            return new();
        }
    }

    private static bool Valid(OpenerRule? rule) => rule is
        { Extension.Length: > 1, Program.Length: > 0, Arguments: not null } &&
        rule.Extension[0] == '.' && rule.Extension.Skip(1).All(char.IsLetterOrDigit) &&
        !rule.Program.Any(char.IsControl) && Path.IsPathFullyQualified(rule.Program) &&
        rule.Arguments.All(arg => arg is not null && !arg.Any(char.IsControl));

    internal OpenerRule? Match(string name, out string? problem)
    {
        problem = null;
        if (!EnterToOpen) return null;
        string extension = Path.GetExtension(name);
        var matches = Openers.Where(rule => string.Equals(rule.Extension, extension, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (matches.Length != 1)
        {
            problem = matches.Length == 0 ? "No opener is configured for this file type. F3 views the file." :
                "More than one opener is configured for this file type. Choose one rule in " + FileName + ".";
            return null;
        }
        return matches[0];
    }
}
