using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using FileCat.Core.FileSystem;

namespace FileCat.Core.State;

/// <summary>
/// Short local writer claim and JSON-field revision merge for a shared profile state file. A session
/// publishes only fields changed since its last save. Two different edits of one field are refused;
/// unknown fields from a newer compatible writer are retained.
/// </summary>
public sealed class SharedStateFile<T>(string path, JsonTypeInfo<T> typeInfo, int currentSchema, Func<T> defaults,
    string label, string? arrayByIdField = null) where T : class, IVersionedState
{
    private JsonObject? _lastLocal;
    private string? _revision;
    private StateLoadStatus _status;
    private readonly object _gate = new();

    public T Load(out StateLoadStatus status)
    {
        lock (_gate)
        {
            var value = JsonFileStore.Load(path, typeInfo, currentSchema, defaults, out status, out var primary);
            _status = status;
            _lastLocal = Model(value);
            _revision = status is StateLoadStatus.NewerSchemaReadOnly or StateLoadStatus.OversizedReadOnly or
                StateLoadStatus.UnavailableReadOnly ? null : Revision(primary);
            return value;
        }
    }

    public void Save(T live)
    {
        lock (_gate)
        {
            if (_lastLocal is null) throw new InvalidOperationException("Load shared state before saving it.");
            if (_status is StateLoadStatus.NewerSchemaReadOnly or StateLoadStatus.OversizedReadOnly or StateLoadStatus.UnavailableReadOnly)
                throw new IOException("The saved " + label + " is read-only.");
            JsonObject mine = Model(live);
            var changed = StateJsonMerge.Changes(_lastLocal, mine);
            // The desktop's first autosave has always materialized missing settings and history.
            if (changed.Count == 0 && _status != StateLoadStatus.Missing) return;
            WorkspaceAutosaveSlot.WithShortWriterLock(path, verify => SaveClaimed(mine, changed, verify));
        }
    }

    private void SaveClaimed(JsonObject mine, IReadOnlyList<string[]> changed, Action verifyClaim)
    {
        byte[]? current = ReadPrimary();
        string? revision = Revision(current);
        // Another session may have created the file after our first load. An unchanged local
        // snapshot has nothing to publish and must leave that newer file untouched.
        if (changed.Count == 0 && current is not null) return;
        if (current is null && _revision is not null)
            throw new IOException("The saved " + label + " was removed by another session. Reopen this profile to review it.");
        bool useLoadedBackup = (_status is StateLoadStatus.CorruptUsingDefaults or StateLoadStatus.RecoveredFromBackup) &&
            revision == _revision;
        JsonObject saved = current is null
            ? _status == StateLoadStatus.RecoveredFromBackup ? (JsonObject)_lastLocal!.DeepClone() : Model(defaults())
            : useLoadedBackup ? (JsonObject)_lastLocal!.DeepClone() : Parse(current);
        JsonObject theirsModel = current is null || useLoadedBackup ? (JsonObject)saved.DeepClone() : Model(
            saved.Deserialize(typeInfo) ?? throw new IOException("The saved " + label + " is empty."));

        foreach (string[] key in changed)
        {
            if (arrayByIdField is not null && key is [var arrayField] && arrayField == arrayByIdField)
            {
                StateJsonMerge.MergeArrayById(saved, _lastLocal!, theirsModel, mine, arrayField, label);
                continue;
            }
            JsonNode? before = StateJsonMerge.At(_lastLocal!, key);
            JsonNode? theirs = StateJsonMerge.At(theirsModel, key);
            JsonNode? ours = StateJsonMerge.At(mine, key);
            if (!JsonNode.DeepEquals(theirs, before) && !JsonNode.DeepEquals(theirs, ours))
                throw new IOException($"Saved {label} changed in another session at {string.Join('.', key)}. Reopen this profile to review the current value.");
            StateJsonMerge.Set(saved, key, ours);
        }
        byte[] next = Encoding.UTF8.GetBytes(saved.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        if (next.Length > JsonFileStore.MaxStateBytes) throw new IOException("The saved " + label + " exceeds the safe size limit.");
        if (current is not null && next.AsSpan().SequenceEqual(current))
        {
            _revision = revision;
            _lastLocal = mine;
            _status = StateLoadStatus.Loaded;
            return;
        }
        JsonFileStore.SaveSettingsBytes(path, next, () =>
        {
            verifyClaim();
            return Revision(ReadPrimary()) == revision;
        },
            preserveExistingBackup: _status == StateLoadStatus.RecoveredFromBackup && useLoadedBackup);
        _revision = Revision(next);
        _lastLocal = mine;
        _status = StateLoadStatus.Loaded;
    }

    private JsonObject Parse(byte[] bytes)
    {
        try
        {
            var json = JsonNode.Parse(bytes, documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            }) as JsonObject
                ?? throw new IOException("The saved " + label + " is not a JSON object.");
            var value = json.Deserialize(typeInfo)
                ?? throw new IOException("The saved " + label + " is empty.");
            if (value.SchemaVersion > currentSchema)
                throw new IOException("The saved " + label + " was written by a newer FileCat.");
            return json;
        }
        catch (JsonException ex) { throw new IOException("The saved " + label + " cannot be merged safely.", ex); }
    }

    private JsonObject Model(T value) =>
        JsonSerializer.SerializeToNode(value, typeInfo) as JsonObject
        ?? throw new IOException("The shared state cannot be serialized as an object.");

    private byte[]? ReadPrimary()
    {
        if (OperatingSystem.IsWindows())
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("The saved state is not an ordinary file.");
        }
        else
        {
            var facts = UnixFiles.Stat(path);
            if (facts is null) return null;
            if (facts is not { IsRegular: true, IsLink: false })
                throw new IOException("The saved state is not an ordinary file.");
        }
        using var stream = OperatingSystem.IsWindows()
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
            : new FileStream(UnixFiles.OpenRegularFileForRead(path), FileAccess.Read);
        if (stream.Length > JsonFileStore.MaxStateBytes)
            throw new IOException("The saved state exceeds the safe size limit.");
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new IOException("The saved state changed during its read.");
        return bytes;
    }

    private static string? Revision(byte[]? bytes) => bytes is null ? null : Convert.ToHexString(SHA256.HashData(bytes));
}
