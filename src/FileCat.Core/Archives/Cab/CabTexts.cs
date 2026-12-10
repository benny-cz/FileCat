using System.Globalization;
using FileCat.Core.Resources;

namespace FileCat.Core.Archives.Cab;

internal static class CabTexts
{
    internal const string RefusalIdKey = "FileCat.CabRefusalId";
    internal const int MaxNameChars = 80; // C-UI-NAME
    internal const string SetMember = "This cabinet is one part of a set of cabinets. FileCat reads a whole set but does not change its parts."; // CAB-RO-01
    internal const string ReservedFields = "This cabinet uses header fields that the format reserves. FileCat does not know what they mean, so it does not change the cabinet."; // CAB-RO-02
    internal const string UnknownFlags = "This cabinet's header has flags FileCat does not know, so it does not change the cabinet."; // CAB-RO-03
    internal const string TrailingData = "This file has data after the end of the cabinet that is not a digital signature. FileCat does not carry such data over, so it does not change the cabinet."; // CAB-RO-04
    internal const string InvalidArchive = "This cabinet is damaged, or its structure is inconsistent. FileCat does not change a damaged cabinet. Test archive integrity shows what is wrong."; // CAB-RO-05
    internal const string NonStandardLayout = "This cabinet is not laid out the way Windows' tools write cabinets. FileCat reads it but does not change it."; // CAB-RO-06
    internal const string TooManyFolders = "This cabinet has more than 1,024 CAB folders (groups of files compressed together). FileCat reads it but does not change it."; // CAB-RO-07
    internal const string UnknownCompressionBits = "A CAB folder of this cabinet (a group of files compressed together) states compression settings outside the documented range. FileCat does not change the cabinet."; // CAB-RO-08
    internal const string UnknownMethod = "A CAB folder of this cabinet (a group of files compressed together) uses a compression method FileCat does not know. FileCat does not change the cabinet."; // CAB-RO-09
    internal const string UnknownAttributes = "A file in this cabinet has attribute bits that the format reserves. FileCat does not know what they mean, so it does not change the cabinet."; // CAB-RO-10
    internal const string NameNotUtf8 = "A file name in this cabinet is marked as UTF-8 but is not valid UTF-8. FileCat does not change the cabinet."; // CAB-RO-11
    internal const string UnsafeName = "A file name in this cabinet cannot be used safely: it is an absolute path, or contains \"..\", a drive, a colon, a control character or a reserved name. FileCat does not change the cabinet."; // CAB-RO-12
    internal const string OverlappingFiles = "Two files in this cabinet share the same stored data. FileCat does not change the cabinet."; // CAB-RO-13
    internal const string SignedWithExtraReserve = "This cabinet is signed and also reserves other space in its header, in its CAB folders (groups of files compressed together) or in its data blocks. FileCat does not rewrite that combination, so it does not change the cabinet."; // CAB-RO-14
    internal const string OversizedBlock = "A data block of this cabinet is larger than Windows accepts. FileCat reads the cabinet but does not change it."; // CAB-RO-15
    internal const string UnownedBytes = "This cabinet contains stored data that belongs to no file. FileCat does not carry such data over, so it does not change the cabinet."; // CAB-RO-16
    internal const string UnusedBlockBytes = "A data block of this cabinet contains bytes that its compression does not use. FileCat does not carry such data over, so it does not change the cabinet."; // CAB-RO-17
    internal const string QuantumUnavailable = "This cabinet uses Quantum compression, which this version of FileCat does not read. FileCat does not change the cabinet."; // CAB-RO-18
    internal const string VerificationRaw = "The check of the rebuilt cabinet found that a CAB folder (a group of files compressed together) which had to be copied unchanged differs from the original. Nothing was published; the original cabinet is unchanged."; // CAB-V-01
    internal const string VerificationChecksum = "A rebuilt data block has an incorrect checksum field. FileCat stopped before publishing the cabinet."; // CAB-V-02
    internal const string NameClash = "A file in this cabinet has the same name as a folder that other files of the cabinet lie in. FileCat does not change the cabinet."; // CAB-RO-19
    internal const string BrokenSignatureReference = "This cabinet's header refers to a digital signature that is not where the header says. FileCat does not change the cabinet."; // CAB-RO-20
    internal const string ReadOnlyNext = " Use F5 to copy any files FileCat can read."; // CAB-RO-NEXT
    internal const string NoEmptyFolder = "A cabinet cannot hold an empty folder: it stores files only, and a folder exists while a file is inside it. Copy or move files to the path you want instead."; // CAB-OP-08

    internal const string OnlyFolders = "Only folders without files were selected, and a cabinet stores files only. Nothing was packed."; // CAB-OP-09
    internal static string TooManyFiles(long count) => FormattableString.Invariant($"A cabinet can hold at most 65,535 files. This change would make {count:N0}."); // CAB-OP-01
    internal static string NameTooLong(string name, int bytes) => FormattableString.Invariant($"The name “{ShortName(name)}” is too long for a cabinet: a name with its folders can take at most 255 bytes, and this one takes {bytes:N0}."); // CAB-OP-02
    internal static string FileTooLarge(string name) => $"“{ShortName(name)}” is larger than a cabinet can store as one file (2 GiB minus 32 KiB)."; // CAB-OP-03
    internal static string WorstCaseTooLarge(long bytes) => $"FileCat cannot be sure that this cabinet stays within the format's limit of 2 GiB: {Size(bytes)} of data can need more in the worst case. Put fewer files into one cabinet."; // CAB-OP-04
    internal const string TooManyNewFolders = "This change would give the cabinet more than 1,024 CAB folders (groups of files compressed together). Pack the files into a new cabinet instead."; // CAB-OP-05
    internal const string ForeignReserves = "This cabinet reserves space for another program's data in its CAB folders (groups of files compressed together) or in its data blocks. FileCat can rename files in it, but it cannot add, replace or delete files that have content: it would have to write or drop such data, and it does neither."; // CAB-OP-06
    internal static string PackingTooSlow(long bytes) => $"Packing {Size(bytes)} with LZX at this level needs more processing time than FileCat allows for one archive job. Pack fewer files into one cabinet, or choose the Normal level or MSZIP."; // CAB-OP-10a
    internal static string ChangeTooSlow(long bytes) => $"This change would compress {Size(bytes)} with LZX, which needs more processing time than FileCat allows for one archive job. A change compresses again every CAB folder (a group of files compressed together) that it touches, and it compresses the files it adds. Add fewer files at once, or copy the files out with F5 and pack a new cabinet."; // CAB-OP-10b
    internal static string FolderTooLarge(string name) => $"The CAB folder (a group of files compressed together) that holds “{ShortName(name)}” would grow beyond what one CAB folder can store (2 GiB minus 32 KiB)."; // CAB-OP-11
    internal const string SignatureGuard = "This cabinet is digitally signed. Confirm the loss of its signature before it is changed."; // CAB-RV-G1
    internal const string FoldersGuard = "Review the folders a cabinet does not store before continuing."; // CAB-RV-G2
    internal const string TimesGuard = "Review the times a cabinet cannot store before continuing."; // CAB-RV-G3
    internal const string InstallShield = "This is an InstallShield cabinet, a different format from Microsoft's cabinet (CAB). FileCat does not read it."; // CAB-E-ISCAB
    internal const string NoQuantum = "This file is compressed with Quantum, which this version of FileCat does not read."; // CAB-E-QTM-NONE
    internal const string MszipSignature = "The cabinet's MSZIP data is damaged: a block does not start with its \"CK\" mark."; // CAB-E-MSZIP-SIG
    internal const string MszipData = "The cabinet's MSZIP data is damaged."; // CAB-E-MSZIP-DATA
    internal const string LzxBlock = "The cabinet's LZX data is damaged: a block header is not valid."; // CAB-E-LZX-BLOCK
    internal const string LzxTree = "The cabinet's LZX data is damaged: a code table is not valid."; // CAB-E-LZX-TREE
    internal const string LzxMatch = "The cabinet's LZX data is damaged: a reference points outside the data."; // CAB-E-LZX-MATCH
    internal const string LzxShort = "The cabinet's LZX data ends early."; // CAB-E-LZX-SHORT

    internal static string NoCabinetInside(string name) => $"FileCat found no cabinet (CAB archive) inside “{ShortName(name)}”."; // CAB-H-01
    internal static string NotCabinet(string detail) => $"This file is not a readable cabinet: {detail}."; // CAB-E-NOTCAB
    internal static string BadVersion(int major, int minor) => FormattableString.Invariant($"This file has a cabinet signature but version {major}.{minor}. FileCat reads version 1.3."); // CAB-E-VERSION
    internal static string DataError(int block, int folder) => FormattableString.Invariant($"The cabinet's data is damaged: the checksum of data block {block:N0} in CAB folder {folder:N0} (a group of files compressed together) does not match."); // CAB-E-DATA
    internal static string BlockError(int block, int folder) => FormattableString.Invariant($"The cabinet's data is damaged: data block {block:N0} in CAB folder {folder:N0} (a group of files compressed together) states an impossible size."); // CAB-E-BLOCK
    internal static string UnsupportedMethod(string method) => $"This file is stored with a compression method FileCat does not read ({method})."; // CAB-E-METHOD
    internal const string RunError = "This file's data blocks do not fit in the cabinet: the cabinet is damaged or cut short."; // CAB-E-RUN
    internal const string RangeError = "This file's data lies outside the part of the cabinet it belongs to: the cabinet is damaged."; // CAB-E-RANGE
    internal const string ReplayError = "FileCat stopped because these files require too many repeated reads of cabinet data. Try reading a smaller selection."; // CAB-E-REPLAY
    internal const string ReserveHint = "This cabinet also has reserved areas, which some programs use to encrypt a cabinet. If it is encrypted, the data is not damaged, but FileCat cannot read it."; // CAB-E-RESERVE
    internal const string SetError = "This file's data begins or continues in a cabinet of the set that is missing or does not fit the set."; // CAB-E-SET

    internal const string LegacyNames = "Some file names in this cabinet contain characters outside ASCII without saying how they are encoded. FileCat reads them as Western European (Windows-1252). If the cabinet was made on a computer set to another language, those names show wrong characters here, and files copied out get the names shown. The names stored in the cabinet are not changed."; // CAB-N-03
    internal const string InvalidUtf8 = "A file name in this cabinet is marked as UTF-8 but is not valid UTF-8. It is shown as Western European text."; // CAB-N-05
    internal const string SignedNote = "This cabinet is digitally signed. F3 on the cabinet file shows the signature."; // CAB-N-06
    internal const string SignedWritableNote = "This cabinet is digitally signed. F3 on the cabinet file shows the signature. Changing the cabinet removes the signature; FileCat asks first."; // CAB-N-06w
    internal static string CompleteSet(int count) => FormattableString.Invariant($"This is the first cabinet of a set of {count:N0}. The files of the whole set are shown."); // CAB-N-01
    internal static string IncompleteSet(string reason, int count) => count == 1 // CAB-N-02
        ? $"This set of cabinets is not complete here ({reason}). The files of the 1 cabinet that was found are shown; files stored in the others are missing from this list or cannot be opened."
        : FormattableString.Invariant($"This set of cabinets is not complete here ({reason}). The files of the {count:N0} cabinets that were found are shown; files stored in the others are missing from this list or cannot be opened.");
    internal static string LaterCabinet(string name) => $"This cabinet is a later part of a set. The set's files are listed under “{ShortName(name)}”, the earliest cabinet of the set found here; open that one."; // CAB-N-08
    internal static string SetFormat(int count) => count == 1 ? "CAB (1 cabinet)" // CAB-D-21
        : FormattableString.Invariant($"CAB ({count:N0} cabinets)");

    internal const string SelectToTest = "Select ZIP or CAB archives (or open one) to test them."; // CAB-T-10
    internal const string TestNested = "A cabinet inside another archive or file cannot be tested in place. Copy it to a folder with F5 and test the copy."; // CAB-T-14
    internal static string TestEmpty(string archive) => $"“{archive}” contains no files."; // CAB-T-08
    internal static string TestPassed(string archive, int checkedFiles, int total)
    {
        string subject = checkedFiles == 1 ? "Its" : "Their";
        string files = total == 1 ? "file" : "files";
        return FormattableString.Invariant($"“{archive}” had {checkedFiles:N0} of {total:N0} {files} pass. {subject} data decoded successfully and every required block had a matching checksum. Cabinet checksums detect accidental damage."); // CAB-T-01
    }
    internal static string TestWithoutChecksum(string archive, int count) => count == 1 // CAB-T-02
        ? $"“{archive}” had 1 file decode successfully using a data block without a checksum. Its integrity could not be verified."
        : FormattableString.Invariant($"“{archive}” had {count:N0} files decode successfully using data blocks without checksums. Their integrity could not be verified.");
    internal static string TestFolderDamage(string archive, int folder, string detail) => FormattableString.Invariant($"“{archive}”, CAB folder {folder:N0}, data that belongs to no file: {detail}"); // CAB-T-15
    internal static string TestTableDamage(string archive, string detail) => $"The file list of “{archive}” is damaged ({detail}). Only the files listed were tested."; // CAB-T-04
    internal static string TestUnsupported(string member, string method) => $"“{member}” was not checked: unsupported compression ({method})."; // CAB-T-05
    internal static string TestOversize(string archive, long count) => count == 1 // CAB-T-06
        ? $"1 data block of “{archive}” is larger than Windows accepts. Windows' own tools may refuse this cabinet."
        : FormattableString.Invariant($"{count:N0} data blocks of “{archive}” are larger than Windows accepts. Windows' own tools may refuse this cabinet.");
    internal static string TestIncomplete(string archive, string reason, int count) => FormattableString.Invariant($"The set of “{archive}” is incomplete ({reason}). Files in missing cabinets are unknown. Listed files unavailable: {count:N0}."); // CAB-T-07
    internal static string TestSigned(string archive) => $"“{archive}” is digitally signed. Test does not check the signature; F3 on the cabinet file shows it."; // CAB-T-13
    internal static string TestRefusal(string text) => "Note for changes: " + text; // CAB-T-11
    internal static string TestOmitted(int count) => count == 1 ? "1 more line is not shown." : FormattableString.Invariant($"{count:N0} more lines are not shown."); // CAB-T-09
    internal static string FileTableWarning(string detail) => $"The cabinet's file list is damaged after the files shown: {detail}."; // CAB-N-07
    internal static string MoreNotes(int count) => count == 1 ? "There is 1 more listing note." : FormattableString.Invariant($"There are {count:N0} more listing notes."); // CAB-N-10

    internal static string MemberDetails(string method, int folder, int count, string attributes) => // CAB-D-10
        FormattableString.Invariant($"{method} · CAB folder {folder:N0} of {count:N0}") + AttributeSuffix(attributes);
    internal static string InvalidFolderDetails(string attributes) => "no valid CAB folder" + AttributeSuffix(attributes); // CAB-D-10x
    private static string AttributeSuffix(string attributes) => attributes.Length == 0 ? "" : " · " + attributes;

    internal static string Attributes(ushort attributes)
    {
        if (attributes == 0) return "";
        var names = new List<string>(6);
        if ((attributes & CabFormat.ReadOnly) != 0) names.Add("read-only");
        if ((attributes & CabFormat.Hidden) != 0) names.Add("hidden");
        if ((attributes & CabFormat.System) != 0) names.Add("system");
        if ((attributes & CabFormat.Archive) != 0) names.Add("archive");
        if ((attributes & CabFormat.Execute) != 0) names.Add("run after extraction");
        return string.Join(", ", names);
    }

    /// <summary>An operating-system or runtime message inside a CAB text: the format-neutral
    /// <see cref="ArchiveTestTexts.Detail"/>.</summary>
    internal static string Detail(string message) => ArchiveTestTexts.Detail(message);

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

    internal static string Size(long bytes)
    {
        var invariant = CultureInfo.InvariantCulture;
        if (bytes < 0) return "unknown size";
        if (bytes == 1) return "1 byte";
        if (bytes < 1024) return bytes.ToString("N0", invariant) + " bytes";
        if (bytes < 1_000_000) return (bytes / 1024.0).ToString("0.#", invariant) + " KB";
        return SizeText.Compact(bytes, invariant);
    }

    internal static string Method(ushort typeCompress, bool includeReservedBits = true)
    {
        int method = CabFormat.Method(typeCompress), window = CabFormat.Window(typeCompress), level = CabFormat.QuantumLevel(typeCompress);
        string name = method switch
        {
            0 => "stored",
            1 => "MSZIP",
            2 when window is >= 10 and <= 21 => FormattableString.Invariant($"Quantum, level {level}, memory {WindowSize(window)}"),
            2 => FormattableString.Invariant($"Quantum, level {level}, memory exponent {window}"),
            3 when window is >= 15 and <= 21 => "LZX " + WindowSize(window),
            3 => FormattableString.Invariant($"LZX, window exponent {window}"),
            _ => FormattableString.Invariant($"unknown method {method}"),
        };
        int reserved = CabFormat.ReservedCompressionBits(typeCompress);
        return reserved == 0 || !includeReservedBits ? name : FormattableString.Invariant($"{name}, reserved bits 0x{reserved:X4}");
    }

    private static string WindowSize(int window) => window < 20
        ? FormattableString.Invariant($"{1 << (window - 10)} KiB")
        : FormattableString.Invariant($"{1 << (window - 20)} MiB");
}
