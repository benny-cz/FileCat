using System.Text.Json.Nodes;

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
            parent = node as JsonObject ?? throw new IOException("The saved state has an incompatible JSON field.");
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
        JsonObject mine, string field, string label)
    {
        JsonArray beforeArray = RequireArray(baseline, field, label);
        JsonArray theirsArray = RequireArray(theirsModel, field, label);
        JsonArray mineArray = RequireArray(mine, field, label);
        JsonArray rawArray = RequireArray(saved, field, label);
        var before = Index(beforeArray, label);
        var theirs = Index(theirsArray, label);
        var ours = Index(mineArray, label);
        var raw = Index(rawArray, label);
        if (!raw.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(theirs.Keys))
            throw new IOException($"Saved {label} has incompatible record IDs.");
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
                    throw Conflict(label, id);
                result.Remove(id);
                continue;
            }
            if (oldRecord is null)
            {
                if (theirRecord is not null && !JsonNode.DeepEquals(theirRecord, myRecord))
                    throw Conflict(label, id);
                result[id] = theirRecord is null ? (JsonObject)myRecord.DeepClone() : result[id];
                continue;
            }
            if (theirRecord is null) throw Conflict(label, id);
            foreach (string[] key in Changes(oldRecord, myRecord))
            {
                JsonNode? theirsField = At(theirRecord, key);
                JsonNode? oursField = At(myRecord, key);
                if (!JsonNode.DeepEquals(theirsField, At(oldRecord, key)) &&
                    !JsonNode.DeepEquals(theirsField, oursField))
                    throw Conflict(label, id);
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
                throw new IOException($"Saved {label} contains duplicate or invalid names. Reopen this profile to reconcile them.");
        }
        saved[field] = merged;
    }

    private static JsonArray RequireArray(JsonObject root, string field, string label) =>
        root[field] is null ? new JsonArray() : root[field] as JsonArray ??
            throw new IOException($"Saved {label} has an incompatible {field} field.");

    private static Dictionary<string, JsonObject> Index(JsonArray array, string label)
    {
        var records = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (JsonNode? node in array)
        {
            if (node is not JsonObject record || record["Id"] is not JsonValue value ||
                !value.TryGetValue<string>(out var id) || string.IsNullOrWhiteSpace(id) ||
                !records.TryAdd(id, record))
                throw new IOException($"Saved {label} contains duplicate or invalid record IDs.");
        }
        return records;
    }

    private static IOException Conflict(string label, string id) =>
        new($"Saved {label} set {id} changed in another session. Reopen this profile to review the current value.");
}
