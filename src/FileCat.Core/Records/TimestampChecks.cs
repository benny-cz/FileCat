using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Records;

/// <summary>Something a record shows that deserves attention: <see cref="Strong"/> ones are said at the top of the report.</summary>
public sealed record RecordFinding(bool Strong, LocalizedText Text);

/// <summary>The times that a file system keeps for an item.</summary>
internal enum ItemTime { Birth, Creation, Modification, StatusChange, MftChange, Access }

/// <summary>
/// Signs that a file's times were set by a program (D-56), from what NTFS keeps: programs can set every time in
/// $STANDARD_INFORMATION but none in $FILE_NAME, Windows moves the MFT change time forward whenever it sets the others,
/// and the change journal writes down when times were set. Archivers, copy tools, and installers set times too, so
/// each finding says what it shows, not who did it.
/// </summary>
public static class TimestampChecks
{
    /// <summary>
    /// Linux and macOS: programs can set the access and modification times (on macOS the birth time too) but never the
    /// status change time, which moves to the present whenever anything about the item changes. So a modification time
    /// after it was set into that future, and a birth after the last change means the clock went back or the disk was
    /// edited. Times that came with a copy (cp -p, rsync, tar) are earlier than the birth, which is normal and said so.
    /// </summary>
    public static List<RecordFinding> CheckUnix(DateTime? birth, DateTime? modified, DateTime? changed, DateTime? accessed,
        bool modifiedWhole, bool changedWhole, DateTime nowUtc)
    {
        var findings = new List<RecordFinding>();
        var second = TimeSpan.FromSeconds(1);
        if (modified is { } m && changed is { } c && m > c + second)
            findings.Add(new(true, RecordsMsg.ModificationTimeLaterThanStatusChangeText(RecordText.Time(m), RecordText.Time(c))));
        if (birth is { } b && changed is { } c2 && b > c2 + second)
            findings.Add(new(true, RecordsMsg.BornAfterLastStatusChangeText(RecordText.Time(b), RecordText.Time(c2))));
        if (birth is { } born && modified is { } m2 && m2 < born - second)
            findings.Add(new(false, RecordsMsg.ModificationTimeEarlierThanBirthText));
        // FAT keeps no status change time (it reads as the whole-second modification time), so FAT files stay quiet here.
        if (modifiedWhole && !changedWhole)
            findings.Add(new(false, RecordsMsg.OnlyModificationTimeWholeSecondText));
        foreach (var (kind, time) in new[] { (ItemTime.Birth, birth), (ItemTime.Modification, modified), (ItemTime.StatusChange, changed), (ItemTime.Access, accessed) })
            if (time is { } t && t > nowUtc.AddDays(1))
                findings.Add(new(false, RecordsMsg.TimeInFutureText(kind, RecordText.Time(t))));
        return findings;
    }

    public static List<RecordFinding> Check(long created, long modified, long changed, long accessed, IReadOnlyList<NtfsFileName> names,
        IReadOnlyList<UsnRecord> history, DateTime? volumeCreatedUtc, DateTime nowUtc)
    {
        var findings = new List<RecordFinding>();
        var real = names.Where(n => !n.IsDosAlias).ToList();

        foreach (var name in real)
        {
            if (created > 0 && name.Created > 0 && created < name.Created)
                findings.Add(new(true, RecordsMsg.CreationTimeEarlierThanNameText(RecordText.Time(created), name.Name, RecordText.Time(name.Created))));
        }
        if (changed > 0 && created > 0 && changed < created)
            findings.Add(new(true, RecordsMsg.MftChangeEarlierThanCreationText(RecordText.Time(changed), RecordText.Time(created))));
        else if (changed > 0 && modified > changed)
            findings.Add(new(false, RecordsMsg.ModificationTimeLaterThanMftChangeText(RecordText.Time(modified), RecordText.Time(changed))));

        bool createdWhole = RecordText.IsWholeSecond(created), modifiedWhole = RecordText.IsWholeSecond(modified);
        bool namesPrecise = real.Count > 0 && real.All(n => !RecordText.IsWholeSecond(n.Created));
        if (createdWhole && modifiedWhole)
            findings.Add(new(false, namesPrecise ? RecordsMsg.CreationAndModificationWholeSecondsNameNotText : RecordsMsg.CreationAndModificationWholeSecondsText));
        else if (createdWhole && namesPrecise)
            findings.Add(new(false, RecordsMsg.OnlyCreationTimeWholeSecondText));

        foreach (var (kind, time) in new[] { (ItemTime.Creation, created), (ItemTime.Modification, modified), (ItemTime.MftChange, changed), (ItemTime.Access, accessed) })
            if (RecordText.ToUtc(time) is { } t && t > nowUtc.AddDays(1))
                findings.Add(new(false, RecordsMsg.TimeInFutureText(kind, RecordText.Time(time))));

        if (volumeCreatedUtc is { } formatted && RecordText.ToUtc(created) is { } c && c < formatted.AddDays(-1))
            findings.Add(new(false, RecordsMsg.CreatedBeforeVolumeFormattedText(RecordText.Time(created), RecordText.Time(formatted))));

        // The journal's record of the creation says the same as $FILE_NAME does, unless a rename refreshed the name's times.
        var creation = history.FirstOrDefault(r => (r.Reasons & UsnRecord.FileCreate) != 0);
        bool saidByNames = findings.Count > 0 && real.Any(n => created < n.Created);
        if (creation is not null && !saidByNames && created > 0 && creation.Time - created > 60 * 10_000_000L)
            findings.Add(new(true, RecordsMsg.JournalRecordsOtherCreationText(RecordText.Time(creation.Time), RecordText.Time(created))));
        var settings = history.Where(r => (r.Reasons & UsnRecord.BasicInfoChange) != 0).Select(r => r.Time).Distinct().ToList();
        if (settings.Count > 0)
        {
            const int shown = 5;
            var times = Fmt.List(settings.TakeLast(shown).Select(time => RecordText.Time(time)), ListKind.Plain);
            findings.Add(new(false, settings.Count > shown ? RecordsMsg.JournalRecordsTimesSetAndEarlierText(times, settings.Count - shown)
                : RecordsMsg.JournalRecordsTimesSetText(times)));
        }
        return findings;
    }
}
