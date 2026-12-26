using System.Globalization;

namespace FileCat.Localization.Tool;

/// <summary>A string of a JSON file with its place.</summary>
internal readonly record struct Located(string Text, int Offset);

/// <summary>
/// Reads the members of one JSON object by name. A missing required member, a member of another type and a member that
/// nobody read are errors of rule V-02: no file of the catalogs has a member its description does not list.
/// </summary>
internal sealed class Fields
{
    private const string Rule = "V-02";
    private readonly HashSet<string> _read = new(StringComparer.Ordinal);
    private readonly SourceText _source;
    private readonly Findings _findings;
    private readonly string _what;
    private readonly JsonValue? _object;

    /// <param name="what">The object as a finding names it: "the language de".</param>
    public Fields(JsonValue value, string what, SourceText source, Findings findings)
    {
        (_source, _findings, _what) = (source, findings, what);
        if (value.Kind == JsonKind.Object) _object = value;
        else findings.Error(source, value.Offset, Rule, $"{what} is not an object");
        Offset = value.Offset;
    }

    public int Offset { get; }

    /// <summary>The value was an object, so its members can be read.</summary>
    public bool IsObject => _object is not null;

    public JsonValue? Any(string name, bool required = false)
    {
        _read.Add(name);
        var value = _object?[name];
        if (value is null && required && _object is not null)
            _findings.Error(_source, Offset, Rule, $"{_what} has no {Findings.Quote(name)}");
        return value;
    }

    public string? Text(string name, bool required = false) => Of(name, required, JsonKind.String, "a string")?.Text;

    /// <summary>A string that is one of a closed list.</summary>
    public string? Choice(string name, IReadOnlyCollection<string> allowed, bool required = false)
    {
        var value = Of(name, required, JsonKind.String, "a string");
        if (value is null || allowed.Contains(value.Text)) return value?.Text;
        _findings.Error(_source, value.Offset, Rule, $"{Findings.Quote(value.Text)} is no value of {Findings.Quote(name)}: {string.Join(", ", allowed)}");
        return null;
    }

    public int? Integer(string name, int least, int most, bool required = false)
    {
        var value = Of(name, required, JsonKind.Number, "a number");
        if (value is null) return null;
        if (int.TryParse(value.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number >= least && number <= most) return number;
        _findings.Error(_source, value.Offset, Rule, string.Create(CultureInfo.InvariantCulture,
            $"{Findings.Quote(name)} is not a whole number from {least} to {most}: {value.Text}"));
        return null;
    }

    public bool? Boolean(string name, bool required = false) => Of(name, required, JsonKind.Boolean, "true or false")?.Text switch
    {
        "true" => true,
        "false" => false,
        _ => null,
    };

    /// <summary>A member that is either <c>true</c> or not there.</summary>
    public bool True(string name)
    {
        var value = Of(name, required: false, JsonKind.Boolean, "true");
        if (value is null) return false;
        if (value.Text == "true") return true;
        _findings.Error(_source, value.Offset, Rule, $"{Findings.Quote(name)} is written only when it is true");
        return false;
    }

    /// <summary>A list of strings. Null when the member is not there.</summary>
    public IReadOnlyList<Located>? Texts(string name, bool required = false)
    {
        var list = Of(name, required, JsonKind.Array, "a list");
        return list is null ? null : TextsOf(list, name);
    }

    /// <summary>A string, or a list of strings.</summary>
    public IReadOnlyList<Located>? TextOrTexts(string name)
    {
        var value = Any(name);
        if (value is null) return null;
        if (value.Kind == JsonKind.String) return [new Located(value.Text, value.Offset)];
        if (value.Kind == JsonKind.Array) return TextsOf(value, name);
        Mistyped(name, value, "a string or a list of strings");
        return null;
    }

    public JsonValue? Object(string name, bool required = false) => Of(name, required, JsonKind.Object, "an object");

    public JsonValue? List(string name, bool required = false) => Of(name, required, JsonKind.Array, "a list");

    /// <summary>Reports every member that was not asked for.</summary>
    public void Done()
    {
        if (_object is null) return;
        foreach (var member in _object.Members)
            if (!_read.Contains(member.Name))
                _findings.Error(_source, member.Offset, Rule, $"{_what} has the unknown member {Findings.Quote(member.Name)}");
    }

    private IReadOnlyList<Located> TextsOf(JsonValue list, string name)
    {
        var texts = new List<Located>();
        foreach (var item in list.Items)
        {
            if (item.Kind == JsonKind.String) texts.Add(new Located(item.Text, item.Offset));
            else Mistyped(name, item, "a list of strings");
        }
        return texts;
    }

    private JsonValue? Of(string name, bool required, JsonKind kind, string expected)
    {
        var value = Any(name, required);
        if (value is null || value.Kind == kind) return value;
        Mistyped(name, value, expected);
        return null;
    }

    private void Mistyped(string name, JsonValue value, string expected) =>
        _findings.Error(_source, value.Offset, Rule, $"{Findings.Quote(name)} of {_what} is not {expected}");
}
