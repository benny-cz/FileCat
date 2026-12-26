using FileCat.Core.Commands;

namespace FileCat.Core.Localization;

/// <summary>Says which key a command has now. Each front end has one over its key map, for texts that name a command's key.</summary>
public interface ICommandKeySource
{
    /// <summary>The first chord that is bound to the command, or null.</summary>
    KeyChord? FirstChord(string commandId);

    /// <summary>The command's title, or null for an unknown ID.</summary>
    LocalizedText? Title(string commandId);
}

/// <summary>The keys that commands have before anybody changes one, for a process without a key map.</summary>
internal sealed class DefaultCommandKeys : ICommandKeySource
{
    private readonly CommandRegistry _commands = CommandRegistry.CreateDefault();

    private DefaultCommandKeys()
    {
    }

    public static DefaultCommandKeys Instance { get; } = new();

    public KeyChord? FirstChord(string commandId) =>
        _commands.Get(commandId)?.DefaultGestures is [var first, ..] && KeyChord.TryParse(first, out var chord) ? chord : null;

    public LocalizedText? Title(string commandId) => _commands.Get(commandId)?.ShownTitle;
}

/// <summary>The keys that commands have now, for a front end.</summary>
/// <param name="keymap">Gives the key map in use, so that a shortcut that was changed shows at once.</param>
public sealed class LiveCommandKeys(Func<Keymap> keymap) : ICommandKeySource
{
    public KeyChord? FirstChord(string commandId) => keymap().GetChords(commandId) is [var first, ..] ? first : null;

    public LocalizedText? Title(string commandId) => keymap().Registry.Get(commandId)?.ShownTitle;
}
