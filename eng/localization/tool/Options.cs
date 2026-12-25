using System.Globalization;

namespace FileCat.Localization.Tool;

/// <summary>A command line that the tool does not accept: exit code 2.</summary>
internal sealed class UsageException(string message) : Exception(message);

/// <summary>The options of one verb: <c>--name value</c>, <c>--name</c> alone for a switch, and plain arguments.</summary>
internal sealed class Options
{
    private readonly List<(string Name, string Value)> _values = [];
    private readonly HashSet<string> _switches = new(StringComparer.Ordinal);

    /// <summary>What stands on the command line without an option name.</summary>
    public IReadOnlyList<string> Plain { get; private init; } = [];

    /// <exception cref="UsageException">An option the verb does not have, or one without its value.</exception>
    public static Options Parse(ReadOnlySpan<string> arguments, IReadOnlyCollection<string> values, IReadOnlyCollection<string> switches)
    {
        var plain = new List<string>();
        var options = new Options { Plain = plain };
        for (int i = 0; i < arguments.Length; i++)
        {
            string argument = arguments[i];
            if (!argument.StartsWith("--", StringComparison.Ordinal)) plain.Add(argument);
            else if (switches.Contains(argument)) options._switches.Add(argument);
            else if (!values.Contains(argument)) throw new UsageException($"unknown option {argument}");
            else if (i + 1 == arguments.Length) throw new UsageException($"{argument} needs a value");
            else options._values.Add((argument, arguments[++i]));
        }
        return options;
    }

    public bool Has(string name) => _switches.Contains(name);

    /// <summary>Every value of an option that may be repeated, in the order given.</summary>
    public IReadOnlyList<string> All(string name) => [.. _values.Where(v => v.Name == name).Select(v => v.Value)];

    /// <exception cref="UsageException">The option is not given, or its value is empty.</exception>
    public string Needed(string name) => One(name) is { Length: > 0 } value ? value : throw new UsageException($"{name} is missing");

    /// <summary>The number that is an option's value.</summary>
    /// <exception cref="UsageException">The value is no whole number of the range.</exception>
    public int Number(string name, int instead, int least, int most) => One(name) is not { } value ? instead
        : int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number >= least && number <= most ? number
        : throw new UsageException(string.Create(CultureInfo.InvariantCulture, $"{name} is not a whole number from {least} to {most}: {value}"));

    /// <exception cref="UsageException">The option is given more than once.</exception>
    public string? One(string name)
    {
        var all = All(name);
        return all.Count > 1 ? throw new UsageException($"{name} is given more than once") : all.Count == 1 ? all[0] : null;
    }
}
