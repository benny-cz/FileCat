using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Archives;

public interface IArchiveTester
{
    bool CanTest(string path);
    ArchiveTestReport Test(string path, IProgress<long>? progress, CancellationToken ct);
}

public sealed record ArchiveTestReport(int Files, int Checked, int DecodedOnly, int Damaged, int NotChecked,
    string? CoveredBy, IReadOnlyList<ArchiveTestLine> Lines, bool ArchiveError = false)
{
    public IReadOnlyList<ArchiveTestVolume> Volumes { get; init; } = [];
}

public sealed record ArchiveTestLine(IssueSeverity Severity, string? Member, LocalizedText Text);
public sealed record ArchiveTestVolume(string Path, string? Identity, string? ChangeToken);

internal static class ArchiveTestTexts
{
    internal static LocalizedText SourceFailed(string name, LocalizedText detail) => CabMsg.SourceFailedText(name, detail); // CAB-T-03
    internal static LocalizedText CoveredHere(string archive, string name) => CabMsg.CoveredHereText(archive, name); // CAB-T-12
    internal static LocalizedText CoveredElsewhere(string archive, string name) => CabMsg.CoveredElsewhereText(archive, name); // CAB-T-12w

    internal static LocalizedText Summary(long passed, long decodedOnly, long damaged, long notChecked, long archiveErrors)
    {
        var errors = archiveErrors == 0 ? null : CabMsg.ArchivesNotFullyTestedText(archiveErrors); // CAB-T-22
        if (passed == 0 && decodedOnly == 0 && damaged == 0 && notChecked == 0)
            return errors ?? CabMsg.NothingTestedText; // CAB-T-21

        var portions = new List<LocalizedText> { CabMsg.FilesPassedText(passed) }; // CAB-T-20
        if (decodedOnly > 0) portions.Add(CabMsg.FilesWithoutChecksumText(decodedOnly));
        if (damaged > 0) portions.Add(CabMsg.FilesDamagedText(damaged));
        if (notChecked > 0) portions.Add(CabMsg.FilesNotCheckedText(notChecked));
        var members = Fmt.List(portions, ListKind.Plain);
        return errors is null ? members : CabMsg.FilesAndArchivesText(members, errors);
    }
}
