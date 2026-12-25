using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows;

/// <summary>
/// An encrypted item's EFS keys in its file-system record (D-56): the users who can decrypt it and the recovery agents,
/// each with the certificate that unlocks its copy of the file's key, as the EFS API reads them from the item's $EFS
/// data. Needs no administrator rights, and decrypts nothing.
/// </summary>
public sealed unsafe partial class WindowsFileRecords
{
    /// <summary>The most entries of a list read (a file has a handful), and the longest hash and text taken from one.</summary>
    internal const int MaxEfsEntries = 256;
    private const int MaxEfsHash = 64, MaxEfsText = 1024;

    /// <summary>One entry of an EFS certificate hash list: a user who can decrypt the item, or a recovery agent.</summary>
    /// <param name="Sid">The account's SID, or null when the entry names none (recovery agents often do not) or an invalid one.</param>
    /// <param name="Thumbprint">The certificate's hash (its thumbprint) in hex, or empty when the entry has none.</param>
    /// <param name="Display">What the certificate says of whom it is for, or null.</param>
    internal sealed record EfsEntry(string? Sid, string Thumbprint, string? Display);

    /// <summary>ENCRYPTION_CERTIFICATE_HASH_LIST: a count, and an array of pointers to entries.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct EfsHashList
    {
        public uint Count;
        public nint Entries;
    }

    /// <summary>ENCRYPTION_CERTIFICATE_HASH: the user's SID, the certificate's hash (an EFS_HASH_BLOB), and its display text.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct EfsHashEntry
    {
        public uint TotalLength;
        public nint Sid;
        public nint Hash;
        public nint Display;
    }

    /// <summary>EFS_HASH_BLOB: a length and the bytes.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct EfsHashBlob
    {
        public uint Length;
        public nint Data;
    }

    /// <summary>
    /// The entries of an ENCRYPTION_CERTIFICATE_HASH_LIST as the EFS API returns it (from the item's $EFS data, which
    /// anyone who made the file shaped). Each count and length is checked before it is used: at most
    /// <see cref="MaxEfsEntries"/> entries, a hash of at most 64 bytes, a SID Windows calls valid, and text of at most
    /// 1,024 characters with control characters shown as '?'. What does not fit is said in <paramref name="problems"/>.
    /// </summary>
    internal static List<EfsEntry> ReadEfsList(nint list, List<LocalizedText> problems)
    {
        var entries = new List<EfsEntry>();
        if (list == 0) return entries;
        var header = (EfsHashList*)list;
        uint count = header->Count;
        if (count == 0) return entries;
        if (header->Entries == 0)
        {
            problems.Add(WindowsMsg.EfsListHoldsNoneText(count));
            return entries;
        }
        if (count > MaxEfsEntries)
        {
            problems.Add(WindowsMsg.EfsListCutText(count, MaxEfsEntries));
            count = MaxEfsEntries;
        }
        var array = (EfsHashEntry**)header->Entries;
        int empty = 0, shortEntry = 0, badSid = 0, badHash = 0, cutText = 0;
        for (int i = 0; i < count; i++)
        {
            var entry = array[i];
            if (entry == null)
            {
                empty++;
                continue;
            }
            if (entry->TotalLength < sizeof(EfsHashEntry))
            {
                shortEntry++;
                continue;
            }
            string? sid = null;
            if (entry->Sid != 0)
            {
                if (IsValidSid(entry->Sid)) sid = new SecurityIdentifier(entry->Sid).Value;
                else badSid++;
            }
            string thumbprint = "";
            if (entry->Hash != 0)
            {
                var blob = (EfsHashBlob*)entry->Hash;
                if (blob->Length is > 0 and <= MaxEfsHash && blob->Data != 0) thumbprint = Convert.ToHexString(new ReadOnlySpan<byte>((void*)blob->Data, (int)blob->Length));
                else badHash++;
            }
            else badHash++;
            string? display = EfsText(entry->Display, out bool truncated);
            if (truncated) cutText++;
            entries.Add(new EfsEntry(sid, thumbprint, display));
        }
        if (empty > 0) problems.Add(WindowsMsg.EfsEntriesEmptyText(empty));
        if (shortEntry > 0) problems.Add(WindowsMsg.EfsEntriesShortText(shortEntry));
        if (badSid > 0) problems.Add(WindowsMsg.EfsEntriesBadSidText(badSid));
        if (badHash > 0) problems.Add(WindowsMsg.EfsEntriesBadHashText(badHash, MaxEfsHash));
        if (cutText > 0) problems.Add(WindowsMsg.EfsDescriptionsCutText(cutText, MaxEfsText));
        return entries;
    }

    /// <summary>A NUL-terminated string the API returned, at most <see cref="MaxEfsText"/> characters, control characters shown as '?'.</summary>
    private static string? EfsText(nint text, out bool truncated)
    {
        truncated = false;
        if (text == 0) return null;
        var chars = (char*)text;
        int length = 0;
        while (length < MaxEfsText && chars[length] != '\0') length++;
        var span = new Span<char>(chars, length).ToArray();
        for (int i = 0; i < span.Length; i++)
            if (char.IsControl(span[i])) span[i] = '?';
        truncated = length == MaxEfsText;
        return new string(span) + (truncated ? "…" : "");
    }

    /// <summary>Keep a started query alive until return; skip presentation and the next query after cancellation.</summary>
    internal static void ForEachEfsQuery<T>(CancellationToken ct, Func<bool, T> query, Action<bool, T> append)
    {
        foreach (bool users in (bool[])[true, false])
        {
            ct.ThrowIfCancellationRequested();
            T result = query(users);
            ct.ThrowIfCancellationRequested();
            append(users, result);
            ct.ThrowIfCancellationRequested();
        }
    }

    private sealed partial class Reader
    {
        private InspectionSection? EfsSection()
        {
            ct.ThrowIfCancellationRequested();
            if ((_attributes & 0x4000) == 0) return null;
            var fields = new List<InspectionField>
            {
                (WindowsMsg.FieldEncryptedText, _isFolder ? WindowsMsg.EncryptedFolderText : WindowsMsg.EncryptedFileText),
            };
            // A server would be asked over the network (its EFS service), which reading a record never does.
            if (_remote) return new InspectionSection(WindowsMsg.SectionEncryptionText, fields) { Lines = Wrap(WindowsMsg.EfsNotAskedOnNetworkText) };
            var lines = new List<LocalizedText>();
            var rows = new List<LocalizedText[]>();
            ForEachEfsQuery(ct, users =>
            {
                var problems = new List<LocalizedText>();
                var (entries, failed) = QueryEfs(users, problems);
                return (Entries: entries, Failed: failed, Problems: problems);
            }, (users, result) =>
            {
                var role = users ? WindowsMsg.EfsUserText : WindowsMsg.EfsRecoveryAgentText;
                var (entries, failed, problems) = result;
                // A folder's $EFS names whom it was encrypted for; files made in it get keys of their own.
                fields.Add((users ? _isFolder ? WindowsMsg.FieldEncryptedForText : WindowsMsg.FieldCanDecryptText : WindowsMsg.FieldRecoveryAgentsText,
                    failed is not null ? WindowsMsg.EfsNotReadText(failed)
                    : problems.Count > 0 && entries.Count == 0 ? WindowsMsg.EfsNotCompletelyReadText
                    : entries.Count == 0 ? WindowsMsg.ValueNoneText
                    : problems.Count > 0 ? users ? WindowsMsg.EfsUserCountPartialText(entries.Count) : WindowsMsg.EfsAgentCountPartialText(entries.Count)
                    : users ? WindowsMsg.EfsUserCountText(entries.Count) : WindowsMsg.EfsAgentCountText(entries.Count)));
                foreach (var e in entries)
                    rows.Add([role, e.Thumbprint.Length > 0 ? ReportValues.Code(e.Thumbprint) : NotThere, e.Display is { } display ? ReportValues.Outside(display) : NotThere,
                        e.Sid is { } sid ? Account(sid) : NotThere]);
                foreach (var problem in problems) lines.AddRange(Wrap(users ? WindowsMsg.EfsProblemOfUsersText(problem) : WindowsMsg.EfsProblemOfAgentsText(problem), "• "));
            });
            lines.InsertRange(0, Wrap(WindowsMsg.EfsNoteText));
            return new InspectionSection(WindowsMsg.SectionEncryptionText, fields)
            {
                Table = rows.Count > 0 ? new InspectionTable([WindowsMsg.ColumnRoleText, WindowsMsg.ColumnThumbprintText, WindowsMsg.ColumnCertificateForText, WindowsMsg.ColumnAccountText], [.. rows]) : null,
                Lines = lines,
            };
        }

        /// <summary>The item's users (or recovery agents) as the EFS API reports them, or why it did not.</summary>
        private (List<EfsEntry> Entries, LocalizedText? Failed) QueryEfs(bool users, List<LocalizedText> problems)
        {
            nint list = 0;
            ct.ThrowIfCancellationRequested();
            try
            {
                string name = WindowsFileOperations.Long(path);
                uint error;
                try { error = users ? QueryUsersOnEncryptedFile(name, out list) : QueryRecoveryAgentsOnEncryptedFile(name, out list); }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return ([], WindowsMsg.EfsApiMissingText); }
                ct.ThrowIfCancellationRequested();
                var result = error != 0 ? (new List<EfsEntry>(), SystemText((int)error)) : (ReadEfsList(list, problems), (LocalizedText?)null);
                ct.ThrowIfCancellationRequested();
                return result;
            }
            finally
            {
                if (list != 0) FreeEncryptionCertificateHashList(list);
            }
        }
    }

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint QueryUsersOnEncryptedFile(string fileName, out nint users);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint QueryRecoveryAgentsOnEncryptedFile(string fileName, out nint agents);

    [LibraryImport("advapi32.dll")]
    private static partial void FreeEncryptionCertificateHashList(nint list);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsValidSid(nint sid);
}
