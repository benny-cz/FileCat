using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Security.AccessControl;
using System.Security.Principal;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Records;
using FileCat.Platform.Windows.Messages;
using FileCat.Tests;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows.Tests;

/// <summary>D-56 on Windows: what NTFS records about a file, read without changing it.</summary>
public sealed partial class WindowsFileRecordsTests
{
    private static string NewFolder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "filecat-record-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static bool OnNtfs(string path) => new DriveInfo(Path.GetPathRoot(path)!).DriveFormat == "NTFS";

    private static InspectionReport Read(string path, bool privileged = true) =>
        new WindowsFileRecords { AssumeNotPrivileged = !privileged }.Read(path, TestContext.Current.CancellationToken);

    private static InspectionSection Section(InspectionReport report, string title) =>
        report.Sections.Single(s => s.Title.ToString().StartsWith(title, StringComparison.Ordinal));

    private static string Field(InspectionSection section, string name) => section.Fields.Single(f => f.Name == name).Value;

    private const string BackdatedCreationPattern = @"⚠ \$LogFile \(LSN [\d\s\u00A0\u202F,.']+\) shows its created time set back from \d{4}-\d\d-\d\d \d\d:\d\d:\d\d to 2019-05-01 12:00:00";

    private static string TimestampChecksText(InspectionReport report) =>
        System.Text.RegularExpressions.Regex.Replace(string.Join(" ", Section(report, "Timestamp checks").Lines), @"\s+", " ");

    private static bool LogShowsBackdatedCreation(InspectionReport report) =>
        System.Text.RegularExpressions.Regex.IsMatch(TimestampChecksText(report), BackdatedCreationPattern);

    [Fact]
    public void A_precanceled_record_read_never_opens_the_item()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        string missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Assert.ThrowsAny<OperationCanceledException>(() => new WindowsFileRecords().Read(missing, canceled.Token));
    }

    [Fact]
    public void Summary_preserves_the_native_missing_target_status()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows native metadata.");
        string dir = NewFolder();
        try
        {
            var reader = new WindowsFileRecords();
            var ct = TestContext.Current.CancellationToken;
            foreach (string path in new[] { Path.Combine(dir, "missing.txt"), Path.Combine(dir, "missing-folder", "child.txt") })
            {
                var missing = Assert.Throws<FileNotFoundException>(() => reader.ReadSummary(path, ct));
                Assert.Equal(path, missing.FileName);
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Live_log_gate_requires_its_own_time_change_not_other_timestamp_signs()
    {
        var unrelated = new InspectionReport(LocalizedText.Rendered("test"),
            [new InspectionSection(LocalizedText.Rendered("Timestamp checks"), []) { Lines = [LocalizedText.Rendered("⚠ Its creation time was changed.")] }],
            [LocalizedText.Rendered("Timestamp checks: 2 signs that its times were set rather than kept (see below).")]);
        Assert.False(LogShowsBackdatedCreation(unrelated));
        var logged = unrelated with
        {
            Sections = [new InspectionSection(LocalizedText.Rendered("Timestamp checks"), [])
            {
                Lines = [LocalizedText.Rendered("⚠ $LogFile (LSN 123) shows its created time set back from 2026-10-24 09:00:00 to 2019-05-01 12:00:00: a program set it.")]
            }]
        };
        Assert.True(LogShowsBackdatedCreation(logged));
    }

    /// <summary>The report's warnings and the named sections as it prints them: what a failure needs to be understood.</summary>
    private static string Excerpt(InspectionReport report, params string[] titles) =>
        string.Join("\n", report.Warnings) + "\n" +
        new InspectionReport(report.Format, report.Sections.Where(s => titles.Any(t => s.Title.ToString().StartsWith(t, StringComparison.Ordinal))).ToList(), []).ToText();

    [Fact]
    public unsafe void A_file_reads_with_its_exact_times_IDs_links_layout_and_permissions()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows file records and security descriptors require Windows.");
        string dir = NewFolder();
        try
        {
            string file = Path.Combine(dir, "data.bin");
            File.WriteAllBytes(file, new byte[300_000]);
            CreateHardLink(Path.Combine(dir, "link.bin"), file, 0);
            var report = Read(file, privileged: false);
            var item = Section(report, "Item");
            Assert.Equal("file", Field(item, "Kind"));
            if (OnNtfs(file)) Assert.Contains("sequence", Field(item, "MFT record"), StringComparison.Ordinal);
            Assert.StartsWith("2 names", Field(item, "Hard links"), StringComparison.Ordinal);
            Assert.Contains(item.Lines, l => l.ToString().EndsWith(@"\link.bin", StringComparison.OrdinalIgnoreCase));
            // Every time as NTFS keeps it, to 100 ns.
            Assert.Equal(RecordText.Time(File.GetCreationTimeUtc(file).ToFileTimeUtc()), Field(Section(report, "Times ("), "Created"));
            Assert.Equal(RecordText.Time(File.GetLastWriteTimeUtc(file).ToFileTimeUtc()), Field(Section(report, "Times ("), "Modified"));
            // Its clusters, and who may do what with it.
            var layout = Section(report, "Layout on disk");
            // Some filesystem drivers decline the cluster query even on NTFS. Check Windows independently;
            // unavailable layout must be explained, while every other part of this integration case still runs.
            using (var native = CreateFile(file, 0x00120080 /* attributes, security, synchronize */, 7, 0, 3, 0x02200000, 0))
            {
                Assert.False(native.IsInvalid, $"Native file open: {Marshal.GetLastPInvokeError()}");
                byte[] input = new byte[8], output = new byte[64 * 1024];
                fixed (byte* i = input)
                fixed (byte* o = output)
                {
                    bool supported = DeviceIoControl(native, 0x00090073 /* FSCTL_GET_RETRIEVAL_POINTERS */, (nint)i, 8,
                        (nint)o, (uint)output.Length, out _, 0);
                    int error = supported ? 0 : Marshal.GetLastPInvokeError();
                    if (error is 1 or 50)
                    {
                        Assert.Null(layout.Table);
                        Assert.DoesNotContain(layout.Fields, f => f.Name == "Fragments");
                        Assert.Contains(layout.Lines, l => l.ToString().Contains($"Windows error {error}", StringComparison.Ordinal));
                    }
                    else
                    {
                        Assert.True(supported, $"Native cluster query: {error} ({new Win32Exception(error).Message})");
                        Assert.Contains(layout.Fields, f => f.Name == "Fragments");
                        Assert.Equal(["VCN", "LCN", "Clusters", "Where"], layout.Table!.Columns.Shown());
                        Assert.NotEmpty(layout.Table.Rows);
                    }
                }
            }
            var access = Section(report, "Security").Children.Single(c => c.Title == "Access");
            Assert.Equal(["Type", "Rights", "Inherited", "Who"], access.Table!.Columns.Shown());
            Assert.NotEmpty(access.Table.Rows);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void The_record_lists_the_files_streams_with_what_they_say()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows file records and security descriptors require Windows.");
        string dir = NewFolder();
        try
        {
            string file = Path.Combine(dir, "download.txt");
            File.WriteAllText(file, "x");
            if (!OnNtfs(file)) Assert.Skip("Streams need NTFS or ReFS.");
            File.WriteAllText(file + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://example.org/download.txt\r\n");
            // Without administrator rights too: where the file came from is one look away.
            var section = Section(Read(file, privileged: false), "Streams and attributes (1)");
            var row = Assert.Single(section.Table!.Rows);
            Assert.Equal(("Zone.Identifier", "Stream"), (row[0], row[1]));
            Assert.Contains("https://example.org/download.txt", row[3], StringComparison.Ordinal);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Without_administrator_rights_the_report_says_first_what_it_leaves_out()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows file records and security descriptors require Windows.");
        string dir = NewFolder();
        try
        {
            string file = Path.Combine(dir, "plain.txt");
            File.WriteAllText(file, "x");
            if (!OnNtfs(file)) Assert.Skip("The test folder is not on NTFS.");
            var report = Read(file, privileged: false);
            Assert.Equal("Needs administrator rights", report.Sections[1].Title);
            // Everything the administrator's report adds, said up front (the lines as one text: they wrap at spaces).
            string notice = string.Join(" ", report.Sections[1].Lines);
            foreach (string part in (string[])["the MFT record", "the $FILE_NAME times", "every attribute and its runs", "the record's slack", "$LogFile",
                         "$Secure ($SII and $SDS)", "its hash and mirror copy", "the $ObjId and $Reparse indexes", "the change journal's size", "history in it"])
                Assert.Contains(part, notice, StringComparison.Ordinal);
            // Only a folder has an index of names whose slack it adds.
            Assert.DoesNotContain("$I30", notice, StringComparison.Ordinal);
            Assert.Contains("the names left behind in its index ($I30 slack)", string.Join(" ", Read(dir, privileged: false).Sections[1].Lines), StringComparison.Ordinal);
            Assert.DoesNotContain(report.Sections, s => s.Title.ToString().StartsWith("Object ID index", StringComparison.Ordinal) || s.Title.ToString().StartsWith("Reparse index", StringComparison.Ordinal));
            Assert.DoesNotContain(report.Sections, s => s.Title == "MFT record" || s.Title.ToString().StartsWith("Names", StringComparison.Ordinal));
            Assert.Contains(Section(report, "Timestamp checks").Lines, l => l.ToString().Contains("strongest checks did not run", StringComparison.Ordinal));
            // A file can legitimately have USN zero when no change is journaled.
            // This case checks which sections remain available without privileged MFT access.
            Assert.Contains(report.Sections, s => s.Title.ToString().StartsWith("Change journal", StringComparison.Ordinal));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void As_administrator_the_MFT_record_shows_a_creation_time_set_afterwards()
    {
        if (!OperatingSystem.IsWindows() || !Environment.IsPrivilegedProcess) Assert.Skip("Needs Windows and administrator rights.");
        // These records come from the volume's own structures, so the fixtures need a volume FileCat may read raw.
        string dir = RawReadableVolume.NewFolder("filecat-record-tests");
        try
        {
            string file = StompedFile(dir);
            var report = Read(file);
            // The lines as one text (wrapped lines continue indented).
            var checks = System.Text.RegularExpressions.Regex.Replace(string.Join(" ", Section(report, "Timestamp checks").Lines), @"\s+", " ");
            Assert.Contains("⚠ Its creation time (2019-05-01 12:00:00.0000000 UTC)", checks, StringComparison.Ordinal);
            var secure = Section(report, "Security descriptor in $Secure");
            Assert.EndsWith("matches the descriptor", Field(secure, "Hash"), StringComparison.Ordinal);
            string compared = Field(secure, "As Windows reports");
            // (With "; Windows reports N of its entries as inherited" where the folder's DACL is not auto-inherited.)
            Assert.True(compared.StartsWith("the same owner, group, and DACL", StringComparison.Ordinal), compared + "\n" + string.Join("\n", secure.Lines));
            var names = Section(report, "Names ($FILE_NAME)");
            Assert.Contains(names.Children, c => c.Title.ToString().StartsWith("“stomped.bin”", StringComparison.Ordinal));
            var record = Section(report, "MFT record");
            Assert.Contains(record.Table!.Rows, r => r[1] == "$STANDARD_INFORMATION");
            Assert.Contains(record.Children, c => c.Title.ToString().StartsWith("Resident content", StringComparison.Ordinal));
            Assert.StartsWith("yes", Field(Section(report, "Layout on disk"), "Resident"), StringComparison.Ordinal);
            Assert.DoesNotContain(report.Warnings, w => w.ToString().StartsWith("MFT record:", StringComparison.Ordinal));
            // The journal, when it is on for this volume, saw it made and its times set.
            var journal = Section(report, "Change journal");
            if (journal.Children.FirstOrDefault(c => c.Title.ToString().StartsWith("History", StringComparison.Ordinal)) is { } history)
            {
                Assert.Contains(history.Table!.Rows, r => r[2].ToString().StartsWith("created", StringComparison.Ordinal));
                Assert.Contains(history.Table.Rows, r => r[2].ToString().Contains("times or attributes set", StringComparison.Ordinal));
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void As_administrator_the_live_log_shows_creation_and_a_time_change_while_history_is_retained()
    {
        if (!OperatingSystem.IsWindows() || !Environment.IsPrivilegedProcess) Assert.Skip("Needs Windows and administrator rights.");
        // These records come from the volume's own structures, so the fixtures need a volume FileCat may read raw.
        string dir = RawReadableVolume.NewFolder("filecat-record-tests");
        try
        {
            string file = StompedFile(dir);
            // The MFT record comes from NTFS's cache; its before/after log images can reach disk later. Retain
            // the bounded retry, but a circular log can also move past the fixture (CI run 37181433089).
            var report = Read(file);
            for (var until = DateTime.UtcNow.AddSeconds(15); !LogShowsBackdatedCreation(report) && DateTime.UtcNow < until; report = Read(file)) Thread.Sleep(1000);
            var log = Section(report, "NTFS log ($LogFile)");
            string excerpt = Excerpt(report, "Timestamp checks", "NTFS log ($LogFile)");
            if (log.Table is null && !LogShowsBackdatedCreation(report) && log.Fields.Any(f => f.Name == "This item"
                && f.Value.ToString().StartsWith("none of them: its last change (LSN ", StringComparison.Ordinal)
                && f.Value.ToString().EndsWith("is older than anything the log still holds", StringComparison.Ordinal)))
                Assert.Skip("The live circular NTFS log no longer holds this fixture; its history was not validated:\n" + excerpt);
            // Other missing-table reasons still fail with the actual report, rather than a null dereference.
            Assert.True(log.Table is not null, excerpt);
            Assert.Contains(log.Table!.Rows, r => r[1] == "InitializeFileRecordSegment" && r[2].ToString().Contains("as “stomped.bin”", StringComparison.Ordinal));
            Assert.Contains(log.Table.Rows, r => r[2].ToString().StartsWith("its name “stomped.bin” added to the index of", StringComparison.Ordinal));
            if (!LogShowsBackdatedCreation(report))
            {
                Assert.DoesNotContain(log.Table.Rows, r => r[2].ToString().Contains("Created 2019-05-01 12:00:00 (was", StringComparison.Ordinal));
                Assert.Skip("The live log contains this fixture's creation/name, but its before/after time change did not arrive within the retry; that change was not validated:\n" + excerpt);
            }
            var checks = TimestampChecksText(report);
            Assert.Matches(BackdatedCreationPattern, checks);
            Assert.Contains(log.Table.Rows, r => r[2].ToString().Contains("Created 2019-05-01 12:00:00 (was", StringComparison.Ordinal));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static string StompedFile(string dir)
    {
        string file = Path.Combine(dir, "stomped.bin");
        File.WriteAllText(file, "small enough to stay in its record");
        if (!OnNtfs(file)) Assert.Skip("The test folder is not on NTFS.");
        File.SetCreationTimeUtc(file, new DateTime(2019, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        using (var flush = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) flush.Flush(flushToDisk: true);
        return file;
    }

    [Fact]
    public void As_administrator_a_folder_shows_the_names_its_index_kept_after_deletes()
    {
        if (!OperatingSystem.IsWindows() || !Environment.IsPrivilegedProcess) Assert.Skip("Needs Windows and administrator rights.");
        // These records come from the volume's own structures, so the fixtures need a volume FileCat may read raw.
        string dir = RawReadableVolume.NewFolder("filecat-record-tests");
        try
        {
            if (!OnNtfs(dir)) Assert.Skip("The test folder is not on NTFS.");
            string folder = Directory.CreateDirectory(Path.Combine(dir, "many")).FullName;
            for (int i = 0; i < 300; i++) File.WriteAllText(Path.Combine(folder, $"entry-{i:000}-with-a-longer-name.txt"), "x");
            for (int i = 250; i < 300; i++) File.Delete(Path.Combine(folder, $"entry-{i:000}-with-a-longer-name.txt"));
            var index = Section(Read(folder), "Folder index ($I30)");
            Assert.StartsWith("250 names in use", Field(index, "Entries"), StringComparison.Ordinal);
            var left = index.Children.Single(c => c.Title.ToString().StartsWith("Left behind in its index (", StringComparison.Ordinal));
            Assert.Contains(left.Table!.Rows, r => r[0].ToString().StartsWith("entry-2", StringComparison.Ordinal) && int.Parse(r[0].ToString()[6..9]) >= 250 && r[5] == "gone");
            Assert.DoesNotContain(left.Table.Rows, r => r[0] == "entry-100-with-a-longer-name.txt" && r[5] == "gone");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void A_junction_names_its_target_and_a_sparse_file_its_stored_ranges()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows file records and security descriptors require Windows.");
        string dir = NewFolder();
        try
        {
            string target = Directory.CreateDirectory(Path.Combine(dir, "target")).FullName;
            string junction = Path.Combine(dir, "junction");
            Junction.Create(junction, target);
            var report = Read(junction, privileged: false);
            Assert.Equal("junction (mount point)", Field(Section(report, "Item"), "Kind"));
            var reparse = Section(report, "Reparse point");
            Assert.StartsWith("0xA0000003 junction or volume mount", Field(reparse, "Tag"), StringComparison.Ordinal);
            Assert.Equal(target, Field(reparse, "Says"));

            string sparse = Path.Combine(dir, "sparse.bin");
            using (var stream = new FileStream(sparse, FileMode.Create, FileAccess.ReadWrite))
            {
                Assert.True(DeviceIoControl(stream.SafeFileHandle, 0x000900C4 /* FSCTL_SET_SPARSE */, 0, 0, 0, 0, out _, 0));
                stream.SetLength(10 << 20);
                stream.Position = 5 << 20;
                stream.Write(new byte[4096].Select(_ => (byte)1).ToArray());
            }
            string ranges = Field(Section(Read(sparse, privileged: false), "Layout on disk"), "Sparse");
            if (ranges.Contains("range query omitted:", StringComparison.Ordinal))
            {
                Assert.StartsWith("yes (range query omitted: Cloud sync-root membership could not be ruled out;", ranges, StringComparison.Ordinal);
                Assert.DoesNotContain("bytes in returned allocated ranges", ranges, StringComparison.Ordinal);
            }
            else Assert.Contains("bytes in returned allocated ranges, in 1 range", ranges, StringComparison.Ordinal);

            string unallocated = Path.Combine(dir, "unallocated.bin");
            using (var stream = new FileStream(unallocated, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                Assert.True(DeviceIoControl(stream.SafeFileHandle, 0x000900C4 /* FSCTL_SET_SPARSE */, 0, 0, 0, 0, out _, 0));
                stream.SetLength(10 << 20);
            }
            var unallocatedLayout = Section(Read(unallocated, privileged: false), "Layout on disk");
            Assert.DoesNotContain(unallocatedLayout.Fields, field => field.Name == "Resident" && field.Value.ToString().StartsWith("probably", StringComparison.Ordinal));
        }
        finally
        {
            // The junction itself first: a recursive delete stumbles on it (it tries to unmount it as a volume).
            if (Directory.Exists(Path.Combine(dir, "junction"))) Directory.Delete(Path.Combine(dir, "junction"));
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void An_object_ID_says_when_its_birth_ID_was_made()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows file records and security descriptors require Windows.");
        string dir = NewFolder();
        try
        {
            string file = Path.Combine(dir, "tracked.txt");
            File.WriteAllText(file, "x");
            if (!OnNtfs(file)) Assert.Skip("The test folder is not on NTFS.");
            CreateObjectId(file);
            var section = Section(Read(file, privileged: false), "Object ID ($OBJECT_ID)");
            Assert.Matches(@"^\{[0-9a-f-]{36}\}", Field(section, "Object ID"));
            // Birth IDs are said when the volume gave them (a volume without an object ID of its own leaves them empty).
            Assert.All(section.Fields.Where(f => f.Name.ToString().StartsWith("Birth", StringComparison.Ordinal)), f => Assert.Matches(@"^\{[0-9a-f-]{36}\}", f.Value));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void A_folder_says_where_each_permission_applies()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows file records and security descriptors require Windows.");
        string dir = NewFolder();
        try
        {
            // Supply the combined scope this case exercises instead of assuming the
            // host TEMP folder grants one inherited ACE with both inheritance flags.
            using var identity = WindowsIdentity.GetCurrent();
            var folder = new DirectoryInfo(dir);
            var security = folder.GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            folder.SetAccessControl(security);
            var report = Read(dir, privileged: false);
            Assert.Equal("folder", Field(Section(report, "Item"), "Kind"));
            var access = Section(report, "Security").Children.Single(c => c.Title == "Access");
            Assert.Equal(["Type", "Rights", "Applies to", "Inherited", "Who"], access.Table!.Columns.Shown());
            Assert.Contains(access.Table.Rows, r => r[2] == "This folder, subfolders and files");
            Assert.Contains(Section(report, "Security").Children, c => c.Title == "SDDL");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Security_descriptors_are_compared_part_by_part_not_as_text()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows file records and security descriptors require Windows.");
        static byte[] Binary(string sddl)
        {
            var descriptor = new System.Security.AccessControl.RawSecurityDescriptor(sddl);
            var bytes = new byte[descriptor.BinaryLength];
            descriptor.GetBinaryForm(bytes, 0);
            return bytes;
        }
        static WindowsFileRecords.SecurityComparison Compare(string stored, string live) => WindowsFileRecords.CompareSecurity(Binary(stored), Binary(live));
        static IEnumerable<string> Names(WindowsFileRecords.SecurityComparison compared) =>
            compared.Differences.Select(difference => WindowsMsg.SecurityDifferenceName(difference));
        const string Stored = "O:BAG:SYD:AI(A;ID;FA;;;SY)(A;ID;FA;;;BA)(A;ID;0x1200a9;;;BU)";
        Assert.Empty(Compare(Stored, Stored).Differences);
        // A SACL, which the comparison leaves out, does not count.
        Assert.Empty(Compare(Stored, Stored + "S:(ML;;NW;;;LW)").Differences);
        Assert.Equal(["owner"], Names(Compare(Stored, Stored.Replace("O:BA", "O:SY", StringComparison.Ordinal))));
        Assert.Equal(["DACL flags"], Names(Compare(Stored, Stored.Replace("D:AI", "D:PAI", StringComparison.Ordinal))));
        Assert.Equal(["DACL order"], Names(Compare(Stored, "O:BAG:SYD:AI(A;ID;FA;;;BA)(A;ID;FA;;;SY)(A;ID;0x1200a9;;;BU)")));
        Assert.Equal(["group", "DACL entries"], Names(Compare(Stored, "O:BAG:BAD:AI(A;ID;FA;;;SY)(A;ID;FA;;;BA)(A;ID;FA;;;BU)")));
        // A DACL stored without inheritance marks (not auto-inherited): Windows marks the entries it finds in the folder
        // inherited and lists the item's own first. The same DACL, read by Windows.
        var unmarked = Compare("O:BAG:SYD:(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;WD)", "O:BAG:SYD:(A;;FR;;;WD)(A;ID;FA;;;SY)(A;ID;FA;;;BA)");
        Assert.Empty(unmarked.Differences);
        Assert.Equal(2, unmarked.MarkedInherited);
        // An entry that differs in more than its mark still differs.
        Assert.Equal(["DACL entries"], Names(Compare("O:BAG:SYD:(A;;FA;;;SY)", "O:BAG:SYD:(A;ID;FR;;;SY)")));
        // An auto-inherited DACL's marks are its own: a mark Windows reports that the stored copy lacks is a difference.
        Assert.Equal(["DACL entries"], Names(Compare("O:BAG:SYD:AI(A;;FA;;;SY)", "O:BAG:SYD:AI(A;ID;FA;;;SY)")));
    }

    [Fact]
    public void As_administrator_a_DACL_stored_without_inheritance_marks_is_the_same_as_Windows_reports()
    {
        if (!OperatingSystem.IsWindows() || !Environment.IsPrivilegedProcess) Assert.Skip("Needs Windows and administrator rights.");
        // These records come from the volume's own structures, so the fixtures need a volume FileCat may read raw.
        string dir = RawReadableVolume.NewFolder("filecat-record-tests");
        try
        {
            if (!OnNtfs(dir)) Assert.Skip("The test folder is not on NTFS.");
            // The folder's DACL set the pre-Windows 2000 way: inheritable entries, not marked auto-inherited (as some
            // profile folders are, a runner's Temp among them). Its files get the entries without inheritance marks.
            string user = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
            string old = Path.Combine(dir, "old");
            Directory.CreateDirectory(old);
            SetRawDacl(old, $"D:(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FA;;;{user})");
            string file = Path.Combine(old, "plain.txt");
            File.WriteAllText(file, "x");
            var secure = Section(Read(file), "Security descriptor in $Secure");
            Assert.Equal("the same owner, group, and DACL; Windows reports 3 of its entries as inherited (see below)", Field(secure, "As Windows reports"));
            Assert.Contains(secure.Lines, l => l.ToString().StartsWith("• Its DACL is stored without inheritance marks", StringComparison.Ordinal));
            Assert.Contains(secure.Lines, l => l.ToString().Trim() == "(A;;FA;;;SY)");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>Sets a DACL as given (SetFileSecurity: no inheritance worked out, no flags added).</summary>
    private static void SetRawDacl(string path, string sddl)
    {
        var descriptor = new System.Security.AccessControl.RawSecurityDescriptor(sddl);
        var bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);
        Assert.True(SetFileSecurity(path, 4 /* DACL_SECURITY_INFORMATION */, bytes), $"SetFileSecurity: {Marshal.GetLastPInvokeError()}");
    }

    [LibraryImport("advapi32.dll", EntryPoint = "SetFileSecurityW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileSecurity(string path, uint information, byte[] descriptor);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateHardLinkW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLink(string link, string existing, nint security);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle device, uint code, nint input, uint inputSize, nint output, uint outputSize, out uint returned, nint overlapped);
}
