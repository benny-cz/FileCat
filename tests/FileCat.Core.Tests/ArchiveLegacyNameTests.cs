using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using FileCat.Archives;
using FileCat.Archives.Rar;
using FileCat.Core.Archives;
using FileCat.Core.Content;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

/// <summary>
/// Names an archive stores without saying their encoding (<see cref="ArchiveLegacyNames"/>): a ZIP member without the UTF-8
/// flag and a RAR 4 name without its Unicode form read in the OEM code page of the user's culture, or as UTF-8 where they
/// are valid UTF-8, never as U+FFFD. The ZIPs are built like one a user reported, whose writer stores a name in IBM 437
/// where the name fits that page and in UTF-8 with the flag where it does not: Windows Explorer listed it correctly, while
/// FileCat showed U+FFFD for each é, í and á, and members copied out of it kept those names on disk.
/// </summary>
public sealed class ArchiveLegacyNameTests : IDisposable
{
    private const char Replacement = (char)0xFFFD;
    private readonly TempDir _dir = new();
    private readonly ProviderRegistry _providers = new();
    private readonly ZipProvider _zip;

    public ArchiveLegacyNameTests()
    {
        TextDecoding.EnsureCodePages();
        _zip = new ZipProvider(_dir.Dir("spool"));
        _providers.Register(new LocalFileSystemProvider());
        _providers.Register(_zip);
    }

    public void Dispose()
    {
        foreach (string zip in Directory.EnumerateFiles(_dir.Path, "*.zip")) _zip.Release(zip);
        _dir.Dispose();
    }

    [Theory]
    [InlineData("cs-CZ")]
    [InlineData("en-US")]
    public void A_zip_lists_unflagged_names_in_the_oem_code_page_and_keeps_utf8_ones(string culture)
    {
        string zip = Zip("smluvni.zip",
            (Utf8("Průvodní dopis.pdf"), 0x0800, [1]),
            (Oem("Pojistné podmínky.pdf", 437), 0, [2]),
            (Oem("Záznam z jednání.pdf", 437), 0, [3]),
            (Oem("Sazebník poplatku.pdf", 437), 0, [4]),
            // UTF-8 without the flag, as tools on macOS and Linux write it: read as before.
            (Utf8("Informační povinnost.pdf"), 0, [5]),
            (Utf8("readme.txt"), 0, [6]));
        string[] names = InCulture(culture, () => Names(ZipProvider.ForFile(zip)));
        Assert.Equal(Sorted("Průvodní dopis.pdf", "Pojistné podmínky.pdf", "Záznam z jednání.pdf", "Sazebník poplatku.pdf",
            "Informační povinnost.pdf", "readme.txt"), names);
        Assert.DoesNotContain(names, name => name.Contains(Replacement));
    }

    [Theory]
    [InlineData("cs-CZ", "Smlouva o úvěru.pdf")] // IBM 852: A3 ú, D8 ě
    [InlineData("en-US", "Smlouva o úv╪ru.pdf")] // IBM 437: A3 ú, D8 ╪
    public void An_unflagged_zip_name_reads_in_the_code_page_of_the_users_culture(string culture, string expected)
    {
        string zip = Zip("uver.zip", (Oem("Smlouva o úvěru.pdf", 852), 0, [1]));
        Assert.Equal([expected], InCulture(culture, () => Names(ZipProvider.ForFile(zip))));
    }

    [Fact]
    public void A_code_page_chosen_for_the_zip_reads_its_unflagged_names()
    {
        string zip = Zip("chosen.zip", (Oem("Smlouva o úvěru.pdf", 852), 0, [1]), (Utf8("Průvodní dopis.pdf"), 0x0800, [2]));
        Assert.Equal(Sorted("Smlouva o úvěru.pdf", "Průvodní dopis.pdf"), InCulture("en-US", () => Names(ZipProvider.ForFile(zip, "ibm852"))));
    }

    [Fact]
    public async Task Members_copied_out_of_a_zip_keep_their_names_on_disk()
    {
        byte[] first = "%PDF-1.7 first"u8.ToArray(), second = "%PDF-1.7 second"u8.ToArray();
        string zip = Zip("extract.zip", (Oem("Pojistné podmínky.pdf", 437), 0, first), (Utf8("Průvodní dopis.pdf"), 0x0800, second));
        var root = ZipProvider.ForFile(zip);
        var members = InCulture("cs-CZ", () => List(root)).Select(entry => _zip.GetItemRef(root, entry)).ToList();
        string target = _dir.Dir("out");
        var jobs = new JobManager(new IdentityAwareTestFiles(), _providers, Path.Combine(_dir.Path, "journal"));
        var job = jobs.Submit(new JobRequest { Kind = JobKind.Copy, Sources = [.. members], Destination = Location.FileSystem(target) });
        await Finished(job);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Issues.Select(issue => issue.Message)));
        Assert.Equal(Sorted("Pojistné podmínky.pdf", "Průvodní dopis.pdf"), Directory.GetFiles(target).Select(file => new FileInfo(file).Name).Order(StringComparer.Ordinal));
        Assert.Equal(first, File.ReadAllBytes(Path.Combine(target, "Pojistné podmínky.pdf")));
        Assert.Equal(second, File.ReadAllBytes(Path.Combine(target, "Průvodní dopis.pdf")));
    }

    [Fact]
    public async Task Updating_a_zip_by_the_old_route_keeps_its_unflagged_names()
    {
        string zip = Zip("update.zip", (Oem("Pojistné podmínky.pdf", 437), 0, [1, 2, 3]), (Utf8("Průvodní dopis.pdf"), 0x0800, [4, 5]));
        string note = _dir.File("added.txt", "added");
        // As the publication tests drive the old route: portable operations leave Windows file identity to the platform.
        var jobs = new JobManager(new PortableFileOperations(), _providers, Path.Combine(_dir.Path, "journal"));
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.ArchiveUpdate,
            Archive = new ArchivePlan(zip, ArchiveBaseline.Of(zip), [new ArchiveChange(ArchiveChangeKind.AddFile, "added.txt", note)]),
        });
        await Finished(job);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Issues.Select(issue => issue.Message)));
        _zip.Release(zip);
        // The rebuilt archive stores every name as .NET writes one, in UTF-8 with the flag where it is not ASCII, so any reader
        // sees the names. Read as UTF-8, the old route wrote U+FFFD into the kept member's name for good.
        using var rebuilt = ZipFile.OpenRead(zip);
        Assert.Equal(["Pojistné podmínky.pdf", "Průvodní dopis.pdf", "added.txt"], rebuilt.Entries.Select(entry => entry.FullName));
        using var kept = new MemoryStream();
        using (var data = rebuilt.Entries[0].Open()) data.CopyTo(kept);
        Assert.Equal([1, 2, 3], kept.ToArray());
    }

    [Fact]
    public void An_edit_session_finds_an_unflagged_member_by_its_listed_name()
    {
        string zip = Zip("edit.zip", (Oem("Pojistné podmínky.pdf", 437), 0, "original"u8.ToArray()));
        var root = ZipProvider.ForFile(zip);
        string name = Assert.Single(Names(root));
        var store = new EditSessionStore(_dir.Dir("sessions"), new PortableFileOperations());
        var record = store.Create(_zip, new ItemRef(root, name, EntryKind.File), TestContext.Current.CancellationToken);
        Assert.Equal("Pojistné podmínky.pdf", record.MemberPath);
        Assert.Equal("Pojistné podmínky.pdf", Path.GetFileName(record.WorkingPath));
        Assert.Equal("original", File.ReadAllText(record.WorkingPath));
    }

    [Theory]
    [InlineData("cs-CZ", "Smlouva o úvěru.pdf")]
    [InlineData("en-US", "Smlouva o úv╪ru.pdf")]
    public void A_rar4_name_without_its_unicode_form_reads_in_the_oem_code_page(string culture, string expected)
    {
        string rar = Rar4("uver.rar", Oem("Smlouva o úvěru.pdf", 852), "data"u8.ToArray());
        Assert.Equal([expected], InCulture(culture, () =>
        {
            using var reader = ArchiveFormats.Open(rar, ArchiveKind.Rar, Path.GetFileName(rar));
            return reader.List(_ => { }, CancellationToken.None).Select(member => member.Path).ToArray();
        }));
    }

    [Fact]
    public void Rar4_names_in_utf8_or_in_rars_unicode_form_read_as_before()
    {
        InCulture("cs-CZ", () =>
        {
            // Valid UTF-8 without the Unicode flag, as an archive made on Unix stores it.
            Assert.Equal("Průvodní dopis.pdf", RarArchive.DecodeRar4Name(Utf8("Průvodní dopis.pdf"), unicode: false));
            // The flag without a second part means UTF-8 (libarchive reads it so); bytes that are not UTF-8 there read in
            // the OEM code page rather than as U+FFFD.
            Assert.Equal("Průvodní dopis.pdf", RarArchive.DecodeRar4Name(Utf8("Průvodní dopis.pdf"), unicode: true));
            Assert.Equal("Smlouva o úvěru.pdf", RarArchive.DecodeRar4Name(Oem("Smlouva o úvěru.pdf", 852), unicode: true));
            // A second part too short to decode leaves the OEM name before it.
            Assert.Equal("Smlouva o úvěru.pdf", RarArchive.DecodeRar4Name([.. Oem("Smlouva o úvěru.pdf", 852), 0, 0x41], unicode: true));
            // ASCII is ASCII.
            Assert.Equal("readme.txt", RarArchive.DecodeRar4Name("readme.txt"u8, unicode: false));
            return 0;
        });
    }

    [Fact]
    public void The_rule_reads_valid_utf8_as_utf8_and_any_other_name_in_the_legacy_code_page()
    {
        var cp852 = new LegacyNameEncoding(Encoding.GetEncoding(852));
        Assert.Equal("Informační povinnost.pdf", cp852.GetString(Utf8("Informační povinnost.pdf")));
        Assert.Equal("Smlouva o úvěru.pdf", cp852.GetString(Oem("Smlouva o úvěru.pdf", 852)));
        Assert.Equal("readme.txt", cp852.GetString("readme.txt"u8.ToArray()));
        // The array calls .NET's ZIP reader makes and the span calls of the RAR reader agree.
        byte[] legacy = Oem("Smlouva o úvěru.pdf", 852);
        Assert.Equal(cp852.GetString(legacy), cp852.Decode(legacy));
        Assert.Equal(cp852.GetCharCount(legacy, 0, legacy.Length), cp852.GetCharCount(legacy.AsSpan()));
        char[] chars = new char[cp852.GetMaxCharCount(legacy.Length)];
        Assert.Equal("Smlouva o úvěru.pdf", new string(chars, 0, cp852.GetChars(legacy, 0, legacy.Length, chars, 0)));
        // .NET's base class would look these up in its own table, which has no IBM 852.
        Assert.Equal("ibm852", cp852.WebName);
        Assert.Contains("UTF-8", cp852.EncodingName, StringComparison.Ordinal);
        Assert.Equal(new LegacyNameEncoding(Encoding.GetEncoding(852)), cp852);
        Assert.NotEqual(Encoding.GetEncoding(852), (Encoding)cp852);
    }

    [Theory]
    [InlineData("cs-CZ", 852)]
    [InlineData("en-US", 437)]
    [InlineData("ru-RU", 866)]
    [InlineData("hi-IN", 437)] // a Unicode-only culture has no OEM code page
    public void The_rule_follows_the_current_culture(string culture, int codePage)
    {
        Assert.Equal(codePage, InCulture(culture, () => ((LegacyNameEncoding)ArchiveLegacyNames.Encoding).Legacy.CodePage));
        Assert.Equal(437, ArchiveLegacyNames.CultureOem(65001).CodePage);
    }

    private static T InCulture<T>(string culture, Func<T> action)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try { return action(); }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    private List<EntryData> List(Location folder)
    {
        var entries = new List<EntryData>();
        // ZipProvider lists synchronously: the index is built on this thread, in its culture.
        Assert.True(_zip.EnumerateAsync(folder, new Sink(entries), CancellationToken.None).IsCompletedSuccessfully);
        return entries;
    }

    private string[] Names(Location folder) => List(folder).Select(entry => entry.Name).Order(StringComparer.Ordinal).ToArray();

    private static string[] Sorted(params string[] names) => [.. names.Order(StringComparer.Ordinal)];

    private static async Task Finished(Job job)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!job.State.IsFinished() && DateTime.UtcNow < deadline) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(job.State.IsFinished(), "The job did not finish in time.");
    }

    private static byte[] Utf8(string name) => Encoding.UTF8.GetBytes(name);

    /// <summary>A name in a DOS code page, as an archiver stores it there; such a test name must not also be valid UTF-8.</summary>
    private static byte[] Oem(string name, int codePage)
    {
        byte[] bytes = Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetBytes(name);
        Assert.False(System.Text.Unicode.Utf8.IsValid(bytes));
        return bytes;
    }

    /// <summary>A ZIP of stored members with the given name bytes and general-purpose flags, made on MS-DOS (host 0).</summary>
    private string Zip(string fileName, params (byte[] Name, ushort Flags, byte[] Data)[] members)
    {
        using var file = new MemoryStream();
        using var central = new MemoryStream();
        var local = new BinaryWriter(file);
        var directory = new BinaryWriter(central);
        foreach (var (name, flags, data) in members)
        {
            uint offset = (uint)file.Position, crc = Crc32.HashToUInt32(data);
            local.Write(0x04034B50u); local.Write((ushort)20); local.Write(flags); local.Write((ushort)0);
            local.Write((ushort)0); local.Write((ushort)0x5B5D); // 2025-10-29 00:00
            local.Write(crc); local.Write((uint)data.Length); local.Write((uint)data.Length);
            local.Write((ushort)name.Length); local.Write((ushort)0); local.Write(name); local.Write(data);
            directory.Write(0x02014B50u); directory.Write((ushort)20); directory.Write((ushort)20); directory.Write(flags); directory.Write((ushort)0);
            directory.Write((ushort)0); directory.Write((ushort)0x5B5D);
            directory.Write(crc); directory.Write((uint)data.Length); directory.Write((uint)data.Length);
            directory.Write((ushort)name.Length); directory.Write((ushort)0); directory.Write((ushort)0);
            directory.Write((ushort)0); directory.Write((ushort)0); directory.Write(0x20u); directory.Write(offset);
            directory.Write(name);
        }
        local.Flush(); directory.Flush();
        uint start = (uint)file.Position, size = (uint)central.Length;
        central.WriteTo(file);
        local.Write(0x06054B50u); local.Write((ushort)0); local.Write((ushort)0);
        local.Write((ushort)members.Length); local.Write((ushort)members.Length); local.Write(size); local.Write(start); local.Write((ushort)0);
        local.Flush();
        string path = Path.Combine(_dir.Path, fileName);
        File.WriteAllBytes(path, file.ToArray());
        return path;
    }

    /// <summary>A RAR 4 archive of one stored member made on Windows, its name the given bytes without the Unicode flag.</summary>
    private string Rar4(string fileName, byte[] name, byte[] content)
    {
        using var archive = new MemoryStream();
        archive.Write([0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00]);
        Block(archive, 0x73, 0, new byte[6]);
        var body = new byte[25 + name.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(body, (uint)content.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), (uint)content.Length);
        body[8] = 2; // Windows
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(9), Crc32.HashToUInt32(content));
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13), 0x5B5D0000); // 2025-10-29 as a DOS time
        body[17] = 20;   // unpack version
        body[18] = 0x30; // stored
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(19), (ushort)name.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(21), 0x20);
        name.CopyTo(body.AsSpan(25));
        Block(archive, 0x74, 0x8000, body);
        archive.Write(content);
        Block(archive, 0x7B, 0x4000, []);
        string path = Path.Combine(_dir.Path, fileName);
        File.WriteAllBytes(path, archive.ToArray());
        return path;

        static void Block(Stream archive, byte type, ushort flags, byte[] body)
        {
            var header = new byte[7 + body.Length];
            header[2] = type;
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(3), flags);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(5), (ushort)header.Length);
            body.CopyTo(header, 7);
            BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)Crc32.HashToUInt32(header.AsSpan(2)));
            archive.Write(header);
        }
    }

    private sealed class Sink(List<EntryData> entries) : IEnumerationSink
    {
        public void ReportIssue(LocalizedText message) => Assert.Fail("The listing reported: " + message);

        public void AddBatch(ReadOnlySpan<EntryData> batch)
        {
            foreach (var entry in batch) entries.Add(entry);
        }
    }
}
