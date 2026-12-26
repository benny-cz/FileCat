using System.Text;
using System.Text.Json.Nodes;
using FileCat.Core.Jobs;

namespace FileCat.Core.Tests;

/// <summary>A journal as its file holds it: lines that a test writes by hand, and the records of a journal that FileCat wrote.</summary>
internal static class JournalLines
{
    /// <summary>One line of a journal: the check value of its JSON, a space and the JSON.</summary>
    public static string Of(JsonObject record)
    {
        string json = record.ToJsonString();
        return $"{Crc32.HashToUInt32(Encoding.UTF8.GetBytes(json)):x8} {json}\n";
    }

    /// <summary>Changes the first record of a journal, as an older or a newer FileCat could have written it.</summary>
    public static void ChangeBegin(string journal, Action<JsonObject> change)
    {
        var records = JobJournal.ReadAll(journal);
        change(records[0].Node);
        File.WriteAllText(journal, string.Concat(records.Select(record => Of(record.Node))));
    }

    /// <summary>The first record of a journal.</summary>
    public static JournalRecord Begin(string journal) => JobJournal.ReadAll(journal)[0];
}
