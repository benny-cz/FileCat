using System.Text.Json.Nodes;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.State;

/// <summary>Field paths changed by one state session, including fields nested in an object.</summary>
internal static class StateJsonMerge
{
    internal static IReadOnlyList<string[]> Changes(JsonObject before, JsonObject after)
    {
        var changed = new List<string[]>();
        CollectChanges(before, after, [], changed);
        return changed;
    }

    private static void CollectChanges(JsonObject before, JsonObject after, List<string> prefix,
        List<string[]> changed)
    {
        foreach (string key in before.Select(field => field.Key).Concat(after.Select(field => field.Key)).Distinct(StringComparer.Ordinal))
        {
            before.TryGetPropertyValue(key, out var oldValue);
            after.TryGetPropertyValue(key, out var newValue);
            var path = new List<string>(prefix) { key };
            if (oldValue is JsonObject oldObject && newValue is JsonObject newObject)
                CollectChanges(oldObject, newObject, path, changed);
            else if (!JsonNode.DeepEquals(oldValue, newValue)) changed.Add([.. path]);
        }
    }

    internal static JsonNode? At(JsonObject root, IReadOnlyList<string> path)
    {
        JsonNode? node = root;
        foreach (string key in path)
            node = node is JsonObject obj && obj.TryGetPropertyValue(key, out var child) ? child : null;
        return node;
    }

    internal static void Set(JsonObject root, IReadOnlyList<string> path, JsonNode? value)
    {
        JsonObject parent = root;
        foreach (string key in path.Take(path.Count - 1))
        {
            if (!parent.TryGetPropertyValue(key, out var node) || node is null)
                parent[key] = node = new JsonObject();
            parent = node as JsonObject ?? throw Fault.New<IOException>(StateMsg.SavedStateHasIncompatibleJsonFieldText);
        }
        string leaf = path[^1];
        if (value is null) parent.Remove(leaf);
        else parent[leaf] = value.DeepClone();
    }

    /// <summary>
    /// Merge independently edited records in a top-level ID array. Each record's changed fields are checked
    /// separately, so a change to one set does not erase another set or its unknown compatible fields.
    /// A deletion conflicts with a peer's edit to that same record.
    /// </summary>
    internal static void MergeArrayById(JsonObject saved, JsonObject baseline, JsonObject theirsModel,
        JsonObject mine, string field, StateFileKind kind)
    {
        JsonArray beforeArray = RequireArray(baseline, field, kind);
        JsonArray theirsArray = RequireArray(theirsModel, field, kind);
        JsonArray mineArray = RequireArray(mine, field, kind);
        JsonArray rawArray = RequireArray(saved, field, kind);
        var before = Index(beforeArray, kind);
        var theirs = Index(theirsArray, kind);
        var ours = Index(mineArray, kind);
        var raw = Index(rawArray, kind);
        if (!raw.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(theirs.Keys))
            throw Fault.New<IOException>(StateMsg.SavedSettingsHaveIncompatibleRecordIdsText(kind));
        var result = raw.ToDictionary(entry => entry.Key, entry => (JsonObject)entry.Value.DeepClone(), StringComparer.Ordinal);
        foreach (string id in before.Keys.Concat(ours.Keys).Distinct(StringComparer.Ordinal))
        {
            before.TryGetValue(id, out var oldRecord);
            ours.TryGetValue(id, out var myRecord);
            theirs.TryGetValue(id, out var theirRecord);
            if (JsonNode.DeepEquals(oldRecord, myRecord)) continue;
            if (myRecord is null)
            {
                if (theirRecord is not null && !JsonNode.DeepEquals(theirRecord, oldRecord))
                    throw Conflict(kind, id);
                result.Remove(id);
                continue;
            }
            if (oldRecord is null)
            {
                if (theirRecord is not null && !JsonNode.DeepEquals(theirRecord, myRecord))
                    throw Conflict(kind, id);
                result[id] = theirRecord is null ? (JsonObject)myRecord.DeepClone() : result[id];
                continue;
            }
            if (theirRecord is null) throw Conflict(kind, id);
            foreach (string[] key in Changes(oldRecord, myRecord))
            {
                JsonNode? theirsField = At(theirRecord, key);
                JsonNode? oursField = At(myRecord, key);
                if (!JsonNode.DeepEquals(theirsField, At(oldRecord, key)) &&
                    !JsonNode.DeepEquals(theirsField, oursField))
                    throw Conflict(kind, id);
                Set(result[id], key, oursField);
            }
        }
        var merged = new JsonArray();
        foreach (string id in raw.Keys.Concat(ours.Keys).Distinct(StringComparer.Ordinal))
            if (result.TryGetValue(id, out var record)) merged.Add(record);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonObject record in merged.OfType<JsonObject>())
        {
            if (record["Name"] is not JsonValue nameValue || !nameValue.TryGetValue<string>(out var name) ||
                string.IsNullOrWhiteSpace(name) || !names.Add(name))
                throw Fault.New<IOException>(StateMsg.SavedSettingsContainInvalidNamesText(kind));
        }
        saved[field] = merged;
    }

    private static JsonArray RequireArray(JsonObject root, string field, StateFileKind kind) =>
        root[field] is null ? new JsonArray() : root[field] as JsonArray ??
            throw Fault.New<IOException>(StateMsg.SavedSettingsHaveIncompatibleFieldText(kind, field));

    private static Dictionary<string, JsonObject> Index(JsonArray array, StateFileKind kind)
    {
        var records = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (JsonNode? node in array)
        {
            if (node is not JsonObject record || record["Id"] is not JsonValue value ||
                !value.TryGetValue<string>(out var id) || string.IsNullOrWhiteSpace(id) ||
                !records.TryAdd(id, record))
                throw Fault.New<IOException>(StateMsg.SavedSettingsContainInvalidRecordIdsText(kind));
        }
        return records;
    }

    private static IOException Conflict(StateFileKind kind, string id) =>
        Fault.New<IOException>(StateMsg.SavedSettingsSetChangedText(kind, id));
}
