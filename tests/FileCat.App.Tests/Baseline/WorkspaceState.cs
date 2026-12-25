// Frozen copy of src/FileCat.Core/State/StateModels.cs at 52f172d05. Do not edit.
// l10n-file: technical (frozen baseline copy)
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileCat.Tests.Baseline;

/// <summary>
/// A workspace as FileCat 1.2.0 reads it: <c>WorkspaceState</c> with the types it holds, among them <c>PanelLayoutNode</c>
/// (src/FileCat.Core/State/PanelLayout.cs), <c>Location</c> with its converter (src/FileCat.Core/Resources/Location.cs) and
/// <c>SortField</c> (src/FileCat.Core/Listing/EntrySorting.cs), and the options of <c>StateJsonContext</c>.
/// </summary>
internal sealed class WorkspaceState
{
    private static readonly JsonSerializerOptions s_options = new()
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, Converters = { new JsonStringEnumConverter() },
    };

    public int SchemaVersion { get; set; } = 1;
    public string Name { get; set; } = "Default";
    public List<PanelState> Panels { get; set; } = [];
    public string? ActivePanelId { get; set; }
    /// <summary>"Columns" (side by side) or "Rows": how P2 laid out every panel, read when <see cref="Tree"/> is missing.</summary>
    public string Layout { get; set; } = "Columns";
    /// <summary>Where each panel is (ADR-18); a tree that does not show exactly the saved panels is ignored.</summary>
    public PanelLayoutNode? Tree { get; set; }
    public WindowPlacement? Window { get; set; }
    public bool OperationsPaneOpen { get; set; }

    internal static WorkspaceState? Load(Stream stream) => JsonSerializer.Deserialize<WorkspaceState>(stream, s_options);
}

internal sealed class PanelState
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public List<TabState> Tabs { get; set; } = [];
    public int ActiveTab { get; set; }
    /// <summary>Explicit target panel id; null means the implicit "other panel" with two panels.</summary>
    public string? TargetPanelId { get; set; }
    public double Size { get; set; } = 1;
}

internal sealed class TabState
{
    public Location? Location { get; set; }
    public string? CustomName { get; set; }
    public bool Locked { get; set; }
    /// <summary>Locked tabs that return to their root when revisited (project roots).</summary>
    public bool ReturnToRoot { get; set; }
    public Location? LockedRoot { get; set; }
    public SortField SortField { get; set; } = SortField.Name;
    public bool SortDescending { get; set; }
    public string? Filter { get; set; }
    public int ColumnProfile { get; set; }
    public bool PictureView { get; set; }
    public string? FocusName { get; set; }
    public List<Location> BackHistory { get; set; } = [];
    public List<Location> ForwardHistory { get; set; } = [];
}

internal sealed class WindowPlacement
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 1280;
    public double Height { get; set; } = 800;
    public bool Maximized { get; set; }
}

internal sealed class PanelLayoutNode
{
    /// <summary>The panel shown here; null for a split.</summary>
    public string? PanelId { get; set; }
    /// <summary>A split's children stack top to bottom; otherwise they sit side by side.</summary>
    public bool Stacked { get; set; }
    /// <summary>The node's share of its split, relative to its siblings' sizes.</summary>
    public double Size { get; set; } = 1;
    public List<PanelLayoutNode> Children { get; set; } = [];
    public bool IsPanel => PanelId is not null;
}

internal enum SortField { Name, Extension, Modified, Size, Created, Attributes, None, Metadata }

[JsonConverter(typeof(LocationJsonConverter))]
internal sealed record Location(string Scheme, string Path, Location? Container = null, string? Session = null);

/// <summary>Culture-invariant JSON form: {"s":scheme,"p":path,"c":container,"v":session}.</summary>
internal sealed class LocationJsonConverter : JsonConverter<Location>
{
    public override Location? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("Location object expected.");
        string? scheme = null, path = null, session = null;
        Location? container = null;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) break;
            if (reader.TokenType != JsonTokenType.PropertyName) throw new JsonException();
            var name = reader.GetString();
            reader.Read();
            switch (name)
            {
                case "s": scheme = reader.GetString(); break;
                case "p": path = reader.GetString(); break;
                case "v": session = reader.GetString(); break;
                case "c": container = Read(ref reader, typeToConvert, options); break;
                default: reader.Skip(); break;
            }
        }
        if (string.IsNullOrEmpty(scheme) || path is null) throw new JsonException("Incomplete location.");
        return new Location(scheme, path, container, session);
    }

    public override void Write(Utf8JsonWriter writer, Location value, JsonSerializerOptions options) => throw new NotSupportedException();
}
