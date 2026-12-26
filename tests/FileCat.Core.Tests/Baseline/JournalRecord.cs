// Frozen copy of src/FileCat.Core/Jobs/JobJournal.cs at 52f172d05. Do not edit.
// l10n-file: technical (frozen baseline copy)
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FileCat.Core.Jobs;

namespace FileCat.Tests.Baseline;

/// <summary>
/// One line of a job's journal as FileCat 1.2.0 reads it: <c>JournalRecord</c> and the part of
/// <c>JobJournal.ReadRecords</c> that turns a line into it. The recovery scan around it is not copied.
/// </summary>
internal sealed class JournalRecord(JsonObject node)
{
    public JsonObject Node { get; } = node;
    public string Type => Get("t") ?? string.Empty;
    public string? Get(string key) => Node[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    public int Step => Node["n"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;

    internal static IEnumerable<JournalRecord> ReadRecords(IEnumerable<string> lines, Action? damagedRecord)
    {
        foreach (var line in lines)
        {
            // A torn line (crash mid-write) fails its checksum and is skipped; records appended later by
            // recovery still count.
            int sp = line.IndexOf(' ');
            if (sp != 8) { if (line.Length != 0) damagedRecord?.Invoke(); continue; }
            var json = line[(sp + 1)..];
            if (!uint.TryParse(line.AsSpan(0, 8), System.Globalization.NumberStyles.HexNumber, null, out var crc)) { damagedRecord?.Invoke(); continue; }
            if (Crc32.HashToUInt32(Encoding.UTF8.GetBytes(json)) != crc) { damagedRecord?.Invoke(); continue; }
            JsonObject? node;
            try { node = JsonNode.Parse(json) as JsonObject; _ = node?.Count; }
            catch (Exception ex) when (ex is JsonException or ArgumentException) { damagedRecord?.Invoke(); continue; }
            if (node is not null && node["t"] is JsonValue tag && tag.TryGetValue<string>(out var type) && !string.IsNullOrEmpty(type))
                yield return new JournalRecord(node);
            else damagedRecord?.Invoke();
        }
    }
}
