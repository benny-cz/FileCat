using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Records;
using FileCat.Core.Resources;

namespace FileCat.Core.Archives.Cab;

internal static class CabTexts
{
    [Technical]
    internal const string RefusalIdKey = "FileCat.CabRefusalId";
    internal const int MaxNameChars = 80; // C-UI-NAME
    private const long SizeLimit = 2L << 30; // The format's sizes are signed 32-bit numbers.
    internal static LocalizedText SetMember => CabMsg.SetMemberText; // CAB-RO-01
    internal static LocalizedText ReservedFields => CabMsg.ReservedFieldsText; // CAB-RO-02
    internal static LocalizedText UnknownFlags => CabMsg.UnknownFlagsText; // CAB-RO-03
    internal static LocalizedText TrailingData => CabMsg.TrailingDataText; // CAB-RO-04
    internal static LocalizedText InvalidArchive => CabMsg.InvalidArchiveText; // CAB-RO-05
    internal static LocalizedText NonStandardLayout => CabMsg.NonStandardLayoutText; // CAB-RO-06
    internal static LocalizedText TooManyFolders => CabMsg.TooManyFoldersText(CabFormat.MaxWritableFolders); // CAB-RO-07
    internal static LocalizedText UnknownCompressionBits => CabMsg.UnknownCompressionBitsText; // CAB-RO-08
    internal static LocalizedText UnknownMethod => CabMsg.UnknownMethodText; // CAB-RO-09
    internal static LocalizedText UnknownAttributes => CabMsg.UnknownAttributesText; // CAB-RO-10
    internal static LocalizedText NameNotUtf8 => CabMsg.NameNotUtf8Text; // CAB-RO-11
    internal static LocalizedText UnsafeName => CabMsg.UnsafeNameText; // CAB-RO-12
    internal static LocalizedText OverlappingFiles => CabMsg.OverlappingFilesText; // CAB-RO-13
    internal static LocalizedText SignedWithExtraReserve => CabMsg.SignedWithExtraReserveText; // CAB-RO-14
    internal static LocalizedText OversizedBlock => CabMsg.OversizedBlockText; // CAB-RO-15
    internal static LocalizedText UnownedBytes => CabMsg.UnownedBytesText; // CAB-RO-16
    internal static LocalizedText UnusedBlockBytes => CabMsg.UnusedBlockBytesText; // CAB-RO-17
    internal static LocalizedText QuantumUnavailable => CabMsg.QuantumUnavailableText; // CAB-RO-18
    internal static LocalizedText VerificationRaw => CabMsg.VerificationRawText; // CAB-V-01
    internal static LocalizedText VerificationChecksum => CabMsg.VerificationChecksumText; // CAB-V-02
    internal static LocalizedText NameClash => CabMsg.NameClashText; // CAB-RO-19
    internal static LocalizedText BrokenSignatureReference => CabMsg.BrokenSignatureReferenceText; // CAB-RO-20
    internal static LocalizedText ReadOnlyNext => CabMsg.ReadOnlyNextText(); // CAB-RO-NEXT
    internal static LocalizedText NoEmptyFolder => CabMsg.NoEmptyFolderText; // CAB-OP-08

    internal static LocalizedText OnlyFolders => CabMsg.OnlyFoldersText; // CAB-OP-09
    internal static LocalizedText TooManyFiles(long count) => CabMsg.TooManyFilesText(CabFormat.MaxFiles, count); // CAB-OP-01
    internal static LocalizedText NameTooLong(string name, int bytes) => CabMsg.NameTooLongText(name, bytes); // CAB-OP-02
    internal static LocalizedText FileTooLarge(string name) => CabMsg.FileTooLargeText(name, SizeLimit, SizeLimit - CabFormat.MaxFolderBytes); // CAB-OP-03
    internal static LocalizedText WorstCaseTooLarge(long bytes) => CabMsg.WorstCaseTooLargeText(SizeLimit, bytes); // CAB-OP-04
    internal static LocalizedText TooManyNewFolders => CabMsg.TooManyNewFoldersText(CabFormat.MaxWritableFolders); // CAB-OP-05
    internal static LocalizedText ForeignReserves => CabMsg.ForeignReservesText; // CAB-OP-06
    internal static LocalizedText PackingTooSlow(long bytes) => CabMsg.PackingTooSlowText(bytes); // CAB-OP-10a
    internal static LocalizedText ChangeTooSlow(long bytes) => CabMsg.ChangeTooSlowText(bytes); // CAB-OP-10b
    internal static LocalizedText FolderTooLarge(string name) => CabMsg.FolderTooLargeText(name, SizeLimit, SizeLimit - CabFormat.MaxFolderBytes); // CAB-OP-11
    internal static LocalizedText SignatureGuard => CabMsg.SignatureGuardText; // CAB-RV-G1
    internal static LocalizedText FoldersGuard => CabMsg.FoldersGuardText; // CAB-RV-G2
    internal static LocalizedText TimesGuard => CabMsg.TimesGuardText; // CAB-RV-G3
    internal static LocalizedText InstallShield => CabMsg.InstallShieldText; // CAB-E-ISCAB
    internal static LocalizedText NoQuantum => CabMsg.NoQuantumText; // CAB-E-QTM-NONE
    internal static LocalizedText MszipSignature => CabMsg.MszipSignatureText; // CAB-E-MSZIP-SIG
    internal static LocalizedText MszipData => CabMsg.MszipDataText; // CAB-E-MSZIP-DATA
    internal static LocalizedText LzxBlock => CabMsg.LzxBlockText; // CAB-E-LZX-BLOCK
    internal static LocalizedText LzxTree => CabMsg.LzxTreeText; // CAB-E-LZX-TREE
    internal static LocalizedText LzxMatch => CabMsg.LzxMatchText; // CAB-E-LZX-MATCH
    internal static LocalizedText LzxShort => CabMsg.LzxShortText; // CAB-E-LZX-SHORT

    internal static LocalizedText NoCabinetInside(string name) => CabMsg.NoCabinetInsideText(name); // CAB-H-01
    internal static LocalizedText NotCabinet(LocalizedText detail) => CabMsg.NotCabinetText(detail); // CAB-E-NOTCAB
    internal static LocalizedText BadVersion(int major, int minor) => CabMsg.BadVersionText(major, minor); // CAB-E-VERSION
    internal static LocalizedText DataError(int block, int folder) => CabMsg.DataErrorText(block, folder); // CAB-E-DATA
    internal static LocalizedText BlockError(int block, int folder) => CabMsg.BlockErrorText(block, folder); // CAB-E-BLOCK
    internal static LocalizedText UnsupportedMethod(LocalizedText method) => CabMsg.UnsupportedMethodText(method); // CAB-E-METHOD
    internal static LocalizedText RunError => CabMsg.RunErrorText; // CAB-E-RUN
    internal static LocalizedText RangeError => CabMsg.RangeErrorText; // CAB-E-RANGE
    internal static LocalizedText ReplayError => CabMsg.ReplayErrorText; // CAB-E-REPLAY
    internal static LocalizedText ReserveHint => CabMsg.ReserveHintText; // CAB-E-RESERVE
    internal static LocalizedText SetError => CabMsg.SetErrorText; // CAB-E-SET

    internal static LocalizedText LegacyNames => CabMsg.LegacyNamesText; // CAB-N-03
    internal static LocalizedText InvalidUtf8 => CabMsg.InvalidUtf8Text; // CAB-N-05
    internal static LocalizedText SignedNote => CabMsg.SignedNoteText(); // CAB-N-06
    internal static LocalizedText SignedWritableNote => CabMsg.SignedWritableNoteText(); // CAB-N-06w
    internal static LocalizedText CompleteSet(int count) => CabMsg.CompleteSetText(count); // CAB-N-01
    internal static LocalizedText IncompleteSet(LocalizedText reason, int count) => CabMsg.IncompleteSetText(reason, count); // CAB-N-02
    internal static LocalizedText LaterCabinet(string name) => CabMsg.LaterCabinetText(name); // CAB-N-08
    internal static LocalizedText SetFormat(int count) => CabMsg.SetFormatText(count); // CAB-D-21

    internal static LocalizedText SelectToTest => CabMsg.SelectToTestText; // CAB-T-10
    internal static LocalizedText TestNested => CabMsg.TestNestedText(); // CAB-T-14
    internal static LocalizedText TestEmpty(string archive) => CabMsg.TestEmptyText(archive); // CAB-T-08
    internal static LocalizedText TestPassed(string archive, int checkedFiles, int total) => // CAB-T-01
        Fmt.Sentences(CabMsg.TestPassedText(archive, checkedFiles, total), CabMsg.TestPassed2Text(Count.OneOrMany(checkedFiles)), CabMsg.TestPassed3Text);
    internal static LocalizedText TestWithoutChecksum(string archive, int count) => CabMsg.TestWithoutChecksumText(archive, count); // CAB-T-02
    internal static LocalizedText TestFolderDamage(string archive, int folder, LocalizedText detail) => CabMsg.TestFolderDamageText(archive, folder, detail); // CAB-T-15
    internal static LocalizedText TestTableDamage(string archive, LocalizedText detail) => CabMsg.TestTableDamageText(archive, detail); // CAB-T-04
    internal static LocalizedText TestUnsupported(string member, LocalizedText method) => CabMsg.TestUnsupportedText(member, method); // CAB-T-05
    internal static LocalizedText TestOversize(string archive, long count) => CabMsg.TestOversizeText(count, archive); // CAB-T-06
    internal static LocalizedText TestIncomplete(string archive, LocalizedText reason, int count) => CabMsg.TestIncompleteText(archive, reason, count); // CAB-T-07
    internal static LocalizedText TestSigned(string archive) => CabMsg.TestSignedText(archive); // CAB-T-13
    internal static LocalizedText TestRefusal(LocalizedText text) => CabMsg.TestRefusalText(text); // CAB-T-11
    internal static LocalizedText TestOmitted(int count) => CabMsg.TestOmittedText(count); // CAB-T-09
    internal static LocalizedText FileTableWarning(LocalizedText detail) => CabMsg.FileTableWarningText(detail); // CAB-N-07
    internal static LocalizedText MoreNotes(int count) => CabMsg.MoreNotesText(count); // CAB-N-10

    internal static LocalizedText MemberDetails(LocalizedText method, int folder, int count, LocalizedText attributes) => // CAB-D-10
        Fmt.Parts(method, CabMsg.MemberDetailsText(folder, count), attributes);
    internal static LocalizedText InvalidFolderDetails(LocalizedText attributes) => Fmt.Parts(CabMsg.InvalidFolderDetailsText, attributes); // CAB-D-10x

    internal static LocalizedText Attributes(ushort attributes)
    {
        if (attributes == 0) return LocalizedText.Empty;
        var names = new List<LocalizedText>(5);
        if ((attributes & CabFormat.ReadOnly) != 0) names.Add(RecordsMsg.WindowsAttributeNameText(WindowsAttribute.ReadOnly));
        if ((attributes & CabFormat.Hidden) != 0) names.Add(RecordsMsg.WindowsAttributeNameText(WindowsAttribute.Hidden));
        if ((attributes & CabFormat.System) != 0) names.Add(RecordsMsg.WindowsAttributeNameText(WindowsAttribute.System));
        if ((attributes & CabFormat.Archive) != 0) names.Add(RecordsMsg.WindowsAttributeNameText(WindowsAttribute.Archive));
        if ((attributes & CabFormat.Execute) != 0) names.Add(CabMsg.RunAfterExtractionText);
        return Fmt.List(names, ListKind.Plain);
    }

    internal static string ShortName(string name)
    {
        string safe = DisplayNameEscaping.Escape(name);
        if (safe.Length <= MaxNameChars) return safe;
        int left = 0, right = safe.Length;
        for (int offset = 0; offset < safe.Length;)
        {
            if (right == safe.Length && safe.Length - offset <= 40) right = offset;
            offset += DisplayNameEscaping.DisplayedUnit(safe.AsSpan(offset));
            if (offset <= 39) left = offset;
        }
        return string.Concat(safe.AsSpan(0, left), "…", safe.AsSpan(right));
    }

    internal static LocalizedText Method(ushort typeCompress, bool includeReservedBits = true)
    {
        int method = CabFormat.Method(typeCompress), window = CabFormat.Window(typeCompress), level = CabFormat.QuantumLevel(typeCompress);
        // l10n: technical (MSZIP is a method's own name)
        var name = method switch
        {
            0 => CabMsg.StoredMethodText,
            1 => LocalizedText.Of(MessageArg.Code("MSZIP")),
            2 when window is >= 10 and <= 21 => CabMsg.QuantumMethodText(level, 1L << window),
            2 => CabMsg.QuantumMethodWithExponentText(level, window),
            3 when window is >= 15 and <= 21 => CabMsg.LzxMethodText(1L << window),
            3 => CabMsg.LzxMethodWithExponentText(window),
            _ => CabMsg.OtherMethodText(method),
        };
        int reserved = CabFormat.ReservedCompressionBits(typeCompress);
        return reserved == 0 || !includeReservedBits ? name : CabMsg.MethodWithReservedBitsText(name, $"0x{reserved:X4}");
    }
}
