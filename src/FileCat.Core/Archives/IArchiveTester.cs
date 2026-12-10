using FileCat.Core.Archives.Cab;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;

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

public sealed record ArchiveTestLine(IssueSeverity Severity, string? Member, string Text);
public sealed record ArchiveTestVolume(string Path, string? Identity, string? ChangeToken);

internal static class ArchiveTestTexts
{
    internal static string SourceFailed(string name, string detail) => $"“{CabTexts.ShortName(name)}”: {detail}"; // CAB-T-03
    internal static string CoveredHere(string archive, string name) => $"“{CabTexts.ShortName(archive)}” is part of a set that this job tests through “{CabTexts.ShortName(name)}”."; // CAB-T-12
    internal static string CoveredElsewhere(string archive, string name) => $"FileCat could not confirm that “{CabTexts.ShortName(archive)}” was tested. Test the set through “{CabTexts.ShortName(name)}”."; // CAB-T-12w

    /// <summary>An operating-system or runtime message inside a Test text: escaped like a name and capped at 256
    /// displayed units (UI_TEXT §1), keeping whole escapes and surrogate pairs.</summary>
    internal static string Detail(string message)
    {
        const int MaxDetailChars = 256;
        string safe = DisplayNameEscaping.Escape(message);
        if (safe.Length <= MaxDetailChars) return safe;
        int end = 0;
        for (int offset = 0; offset < safe.Length;)
        {
            offset += DisplayNameEscaping.DisplayedUnit(safe.AsSpan(offset));
            if (offset > MaxDetailChars - 1) break;
            end = offset;
        }
        return string.Concat(safe.AsSpan(0, end), "…");
    }

    internal static string Summary(long passed, long decodedOnly, long damaged, long notChecked, long archiveErrors)
    {
        string errors = archiveErrors switch
        {
            0 => "",
            1 => "1 archive could not be fully tested", // CAB-T-22
            _ => FormattableString.Invariant($"{archiveErrors:N0} archives could not be fully tested"), // CAB-T-22
        };
        if (passed == 0 && decodedOnly == 0 && damaged == 0 && notChecked == 0)
            return archiveErrors > 0 ? errors : "Nothing was tested"; // CAB-T-21

        var portions = new List<string> { passed == 1 ? "1 file passed" : FormattableString.Invariant($"{passed:N0} files passed") }; // CAB-T-20
        if (decodedOnly > 0) portions.Add(FormattableString.Invariant($"{decodedOnly:N0} decoded but without a checksum"));
        if (damaged > 0) portions.Add(FormattableString.Invariant($"{damaged:N0} damaged"));
        if (notChecked > 0) portions.Add(FormattableString.Invariant($"{notChecked:N0} not checked"));
        string members = string.Join(", ", portions);
        return archiveErrors > 0 ? members + ". " + errors : members;
    }
}
