using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using FileCat.Core.Archives;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

/// <summary>
/// Password-protected ZIP members (ZipProvider.Passwords.cs). ZipCrypto and WinZip AES archives written by 7-Zip 24.01
/// (TestData/Archives/FileCat.ZipPassword.*.zip) list without the password, open with it, and lock again when the last
/// holder lets go. This class's own writer covers what 7-Zip does not write: passwords outside ASCII (7-Zip refuses them
/// for ZIP), AE-1, damage, a member with a password of its own, flags FileCat cannot decrypt and a large member.
/// </summary>
public sealed class ZipPasswordTests : IDisposable
{
    private const string Password = "filecat-test";
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "TestData", "Archives");
    private static readonly byte[] Hello = "Hello from a password-protected ZIP.\n"u8.ToArray();
    private static readonly byte[] Pattern = Enumerable.Range(0, 700).Select(i => (byte)((i * 7 + 3) % 251)).ToArray();
    private readonly TempDir _dir = new();
    private readonly ProviderRegistry _providers = new();
    private readonly ZipProvider _zip;

    public ZipPasswordTests()
    {
        TextDecoding.EnsureCodePages();
        // The listing that holds a password is found again by the archive's file identity, as the platform supplies it.
        var identity = new IdentityAwareTestFiles();
        _zip = new ZipProvider(_dir.Dir("spool")) { GetSourceIdentity = identity.GetFileIdentity, GetOpenedSourceIdentity = identity.GetHandleIdentity };
        _providers.Register(new LocalFileSystemProvider());
        _providers.Register(_zip);
    }

    public void Dispose()
    {
        foreach (string zip in Directory.EnumerateFiles(_dir.Path, "*.zip")) _zip.Release(zip);
        _dir.Dispose();
    }

    [Theory]
    [InlineData("FileCat.ZipPassword.ZipCrypto.Deflate.zip")]
    [InlineData("FileCat.ZipPassword.ZipCrypto.Stored.zip")]
    [InlineData("FileCat.ZipPassword.ZipCrypto.Stream.zip")]
    [InlineData("FileCat.ZipPassword.Aes128.Stored.zip")]
    [InlineData("FileCat.ZipPassword.Aes192.Deflate.zip")]
    [InlineData("FileCat.ZipPassword.Aes256.Deflate.zip")]
    public void Seven_zip_archives_list_without_their_password_and_open_with_it(string fixture)
    {
        var root = ZipProvider.ForFile(Copy(fixture));
        var (names, notes) = List(root);
        Assert.Equal(["hello.txt", "pattern.bin"], names);
        Assert.Equal([ZipProvider.PasswordNote], notes);
        Assert.True(_zip.NeedsPassword(root));
        Assert.Equal(ArchiveReadPasswords.LockedMember, Assert.Throws<IOException>(() => Read(root, "hello.txt")).Message);
        Assert.Throws<ArchiveReadPasswordRequiredException>(() => _zip.OpenReadView(root, null, CancellationToken.None));
        using (var wrong = new ArchiveJobPassword("filecat-wrong"))
            Assert.Throws<InvalidDataException>(() => _zip.OpenReadView(root, wrong, CancellationToken.None));
        Assert.True(_zip.NeedsPassword(root));

        using var password = new ArchiveJobPassword(Password);
        using (_zip.OpenReadView(root, password, CancellationToken.None))
        {
            Assert.False(_zip.NeedsPassword(root));
            Assert.Equal(Hello, Read(root, "hello.txt"));
            Assert.Equal(Pattern, Read(root, "pattern.bin"));
            Assert.Empty(List(root).Notes);
        }
        // The last holder let go: the password is cleared and the members are locked again.
        Assert.True(_zip.NeedsPassword(root));
        Assert.Throws<IOException>(() => Read(root, "pattern.bin"));
    }

    [Fact]
    public void A_location_without_file_identities_refuses_a_password_session()
    {
        _zip.GetSourceIdentity = _ => null;
        var root = ZipProvider.ForFile(Copy("FileCat.ZipPassword.Aes256.Deflate.zip"));
        Assert.Equal(["hello.txt", "pattern.bin"], List(root).Names);
        using var password = new ArchiveJobPassword(Password);
        Assert.Contains("stable password session", Assert.Throws<IOException>(() => _zip.OpenReadView(root, password, CancellationToken.None)).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reread_asks_and_navigation_inside_an_unlocked_archive_holds_the_password()
    {
        var root = ZipProvider.ForFile(Copy("FileCat.ZipPassword.ZipCrypto.Stream.zip"));
        List(root);
        int asked = 0;
        _zip.PreparePasswordNavigation = (location, ct) =>
        {
            asked++;
            using var password = new ArchiveJobPassword(Password);
            return Task.FromResult(_zip.OpenReadView(location, password, ct));
        };
        // An ordinary navigation into a locked archive lists it as before and asks nothing.
        Assert.Null(_zip.PrepareNavigationAsync(root, CancellationToken.None));
        Task<PreparedLocation> unlocking;
        using (_zip.RequestUnlock(root)) unlocking = _zip.PrepareNavigationAsync(root, CancellationToken.None)!;
        Assert.Equal(1, asked);
        var tab = await unlocking;
        // A navigation inside holds the password itself, reading nothing; the tab's earlier view can then go.
        var inside = _zip.PrepareNavigationAsync(root, CancellationToken.None);
        Assert.NotNull(inside);
        Assert.True(inside.IsCompletedSuccessfully);
        tab.Dispose();
        Assert.False(_zip.NeedsPassword(root));
        (await inside).Dispose();
        Assert.True(_zip.NeedsPassword(root));
        // A request ends with the navigation it was made for.
        using (_zip.RequestUnlock(root)) { }
        Assert.Null(_zip.PrepareNavigationAsync(root, CancellationToken.None));
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task A_copy_job_keeps_the_password_after_the_tab_lets_go()
    {
        var root = ZipProvider.ForFile(Copy("FileCat.ZipPassword.ZipCrypto.Stream.zip"));
        var entries = Entries(root);
        using var password = new ArchiveJobPassword(Password);
        var view = _zip.OpenReadView(root, password, CancellationToken.None);
        string target = _dir.Dir("out");
        var jobs = new JobManager(new IdentityAwareTestFiles(), _providers, Path.Combine(_dir.Path, "journal"));
        var job = jobs.Submit(new JobRequest { Kind = JobKind.Copy, Sources = [.. entries.Select(e => _zip.GetItemRef(root, e))], Destination = Location.FileSystem(target) });
        view.Dispose();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!job.State.IsFinished() && DateTime.UtcNow < deadline) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Issues.Select(issue => issue.Message)));
        Assert.Equal(Hello, File.ReadAllBytes(Path.Combine(target, "hello.txt")));
        Assert.Equal(Pattern, File.ReadAllBytes(Path.Combine(target, "pattern.bin")));
        Assert.True(_zip.NeedsPassword(root));
    }

    [Theory]
    [InlineData(65001, false)] // UTF-8, as WinZip writes AES passwords
    [InlineData(65001, true)]
    [InlineData(852, false)] // the Czech DOS code page
    [InlineData(1250, false)] // the Czech Windows code page
    [InlineData(1250, true)]
    public void A_password_with_accents_opens_in_the_encoding_it_was_written_in(int codePage, bool aes)
    {
        const string accented = "heslo-ěščř";
        var encoding = codePage == 65001 ? new UTF8Encoding(false) : Encoding.GetEncoding(codePage);
        var root = Write("accents.zip", new TestMember("a.txt", Hello, encoding.GetBytes(accented), aes ? Cipher.Aes : Cipher.ZipCrypto));
        InCulture("cs-CZ", () =>
        {
            using var password = new ArchiveJobPassword(accented);
            using var view = _zip.OpenReadView(root, password, CancellationToken.None);
            Assert.Equal(Hello, Read(root, "a.txt"));
        });
    }

    [Theory]
    [InlineData(Cipher.ZipCrypto, 2, "checksum")]
    [InlineData(Cipher.Aes, 1, "authenticate")] // the authentication code covers the ciphertext and is checked first
    [InlineData(Cipher.Aes, 2, "authenticate")]
    public void Damage_in_a_protected_member_is_reported(Cipher cipher, int aesVersion, string expected)
    {
        byte[] large = Enumerable.Range(0, 20_000).Select(i => (byte)(i * 31 + 7)).ToArray();
        var archive = Build([new("small.txt", Hello, Ascii(Password), cipher, Deflate: false, AesVersion: aesVersion),
            new("large.bin", large, Ascii(Password), cipher, Deflate: false, AesVersion: aesVersion)], out var dataStarts);
        // One byte in the middle of the larger member's encrypted data.
        archive[dataStarts[1] + 5_000] ^= 0x20;
        var root = Save("damaged.zip", archive);
        using var password = new ArchiveJobPassword(Password);
        using var view = _zip.OpenReadView(root, password, CancellationToken.None);
        Assert.Equal(Hello, Read(root, "small.txt"));
        Assert.Contains(expected, Assert.Throws<InvalidDataException>(() => Read(root, "large.bin")).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, true)] // AE-1 keeps the content's CRC, and FileCat checks it
    [InlineData(2, false)] // AE-2's CRC field is not part of the format; the authentication code stands in for it
    public void Aes_checks_the_crc_only_where_the_member_keeps_one(int aesVersion, bool checksum)
    {
        var root = Write("crc.zip", new TestMember("small.txt", Hello, Ascii(Password), Cipher.Aes),
            new TestMember("wrong-crc.bin", Pattern, Ascii(Password), Cipher.Aes, AesVersion: aesVersion, WrongCrc: true));
        using var password = new ArchiveJobPassword(Password);
        using var view = _zip.OpenReadView(root, password, CancellationToken.None);
        if (checksum) Assert.Contains("checksum", Assert.Throws<InvalidDataException>(() => Read(root, "wrong-crc.bin")).Message, StringComparison.Ordinal);
        else Assert.Equal(Pattern, Read(root, "wrong-crc.bin"));
    }

    [Fact]
    public void A_member_with_a_password_of_its_own_says_so()
    {
        var root = Write("two.zip", new TestMember("a.txt", Hello, Ascii(Password), Cipher.Aes),
            new TestMember("b.bin", Pattern, Ascii("another-password"), Cipher.Aes));
        using var password = new ArchiveJobPassword(Password);
        using var view = _zip.OpenReadView(root, password, CancellationToken.None);
        Assert.Equal(Hello, Read(root, "a.txt"));
        Assert.Contains("password of its own", Assert.Throws<InvalidDataException>(() => Read(root, "b.bin")).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x40, "PKWARE strong encryption")]
    [InlineData(0x2000, "an encrypted central directory")]
    public void Encryption_FileCat_cannot_decrypt_is_named(ushort flag, string expected)
    {
        var root = Write("strong.zip", new TestMember("a.txt", Hello, Ascii(Password), Cipher.ZipCrypto, ExtraFlags: flag));
        using var password = new ArchiveJobPassword(Password);
        Assert.Contains(expected, Assert.Throws<NotSupportedException>(() => _zip.OpenReadView(root, password, CancellationToken.None)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_large_protected_member_reads_progressively_after_the_password_is_cleared()
    {
        byte[] large = new byte[40 << 20];
        for (int i = 0; i < large.Length; i += 4) BinaryPrimitives.WriteInt32LittleEndian(large.AsSpan(i), i ^ 0x5A5A5A5A);
        var root = Write("large.zip", new TestMember("large.bin", large, Ascii(Password), Cipher.Aes, Deflate: false));
        using var password = new ArchiveJobPassword(Password);
        IContentSource content;
        using (_zip.OpenReadView(root, password, CancellationToken.None))
            content = _zip.OpenContent(new ItemRef(root, "large.bin", EntryKind.File))!;
        using (content)
        {
            // The member stream holds its own keys: reading on after the password was cleared still decrypts, and its
            // authentication code is checked at the end.
            Assert.True(_zip.NeedsPassword(root));
            byte[] tail = new byte[4096];
            Assert.Equal(tail.Length, ReadAt(content, large.Length - tail.Length, tail));
            Assert.Equal(large.AsSpan(large.Length - tail.Length).ToArray(), tail);
            Assert.Equal(0, ReadAt(content, large.Length, tail));
        }
    }

    [Fact]
    public void An_archive_inside_a_protected_member_opens_while_the_password_is_held()
    {
        byte[] inner;
        using (var stream = new MemoryStream())
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            using (var entry = zip.CreateEntry("inside.txt").Open()) entry.Write(Hello);
            inner = stream.ToArray();
        }
        var root = Write("outer.zip", new TestMember("inner.zip", inner, Ascii(Password), Cipher.ZipCrypto));
        var entryData = Assert.Single(Entries(root));
        Assert.True(entryData.Has(EntryFlags.Protected) && entryData.Has(EntryFlags.Container));
        Assert.Null(_zip.GetChildLocation(root, entryData));
        using var password = new ArchiveJobPassword(Password);
        using var view = _zip.OpenReadView(root, password, CancellationToken.None);
        var nested = _zip.GetChildLocation(root, entryData);
        Assert.NotNull(nested);
        Assert.Equal(["inside.txt"], List(nested).Names);
        Assert.Equal(Hello, Read(nested, "inside.txt"));
    }

    [Fact]
    public void Password_encodings_are_tried_in_order_without_repeats()
    {
        InCulture("cs-CZ", () =>
        {
            // ASCII is the same in every code page: one candidate.
            Assert.Single(ZipPasswordSession.Encodings("filecat-test"));
            // UTF-8, then Windows-1250 and IBM 852 (the culture's); Windows-1252 and IBM 437 cannot write ě, š, č or ř.
            var encodings = ZipPasswordSession.Encodings("heslo-ěščř");
            Assert.Equal(3, encodings.Count);
            Assert.Equal(Encoding.UTF8.GetBytes("heslo-ěščř"), encodings[0]);
            Assert.Equal(Encoding.GetEncoding(1250).GetBytes("heslo-ěščř"), encodings[1]);
            Assert.Equal(Encoding.GetEncoding(852).GetBytes("heslo-ěščř"), encodings[2]);
        });
    }

    // ---- Helpers ------------------------------------------------------------------------------------------------

    public enum Cipher { ZipCrypto, Aes }

    /// <summary>One member of an archive this class writes: its name, content, password bytes and protection.</summary>
    public sealed record TestMember(string Name, byte[] Content, byte[] Password, Cipher Cipher, bool Deflate = true,
        bool Descriptor = false, int AesVersion = 2, int AesStrength = 3, ushort ExtraFlags = 0, bool WrongCrc = false);

    private string Copy(string fixture)
    {
        string path = Path.Combine(_dir.Path, fixture);
        File.Copy(Path.Combine(Fixtures, fixture), path);
        return path;
    }

    private Location Write(string name, params TestMember[] members) => Save(name, Build(members, out _));

    private Location Save(string name, byte[] archive)
    {
        string path = Path.Combine(_dir.Path, name);
        File.WriteAllBytes(path, archive);
        return ZipProvider.ForFile(path);
    }

    private List<EntryData> Entries(Location folder)
    {
        var sink = new Sink();
        Assert.True(_zip.EnumerateAsync(folder, sink, CancellationToken.None).IsCompletedSuccessfully);
        return sink.Entries;
    }

    private (string[] Names, List<string> Notes) List(Location folder)
    {
        var sink = new Sink();
        Assert.True(_zip.EnumerateAsync(folder, sink, CancellationToken.None).IsCompletedSuccessfully);
        return ([.. sink.Entries.Select(e => e.Name).Order(StringComparer.Ordinal)], sink.Notes);
    }

    private byte[] Read(Location folder, string name)
    {
        using var content = _zip.OpenContent(new ItemRef(folder, name, EntryKind.File)) ?? throw new InvalidOperationException("No content.");
        var bytes = new byte[content.Length];
        Assert.Equal(bytes.Length, ReadAt(content, 0, bytes));
        return bytes;
    }

    private static int ReadAt(IContentSource content, long offset, byte[] buffer)
    {
        int done = 0;
        while (done < buffer.Length)
        {
            int read = content.Read(offset + done, buffer.AsSpan(done));
            if (read <= 0) break;
            done += read;
        }
        return done;
    }

    private static void InCulture(string culture, Action action)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try { action(); }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    /// <summary>
    /// A ZIP of encrypted members, written by the APPNOTE and WinZip AES specifications: ZipCrypto (twelve header bytes
    /// whose last is the CRC's or, with a data descriptor, the time's high byte) or AES-256/192/128 (PBKDF2-HMAC-SHA1,
    /// AES-CTR from block 1, HMAC-SHA1 of the ciphertext cut to ten bytes). Salts and header bytes are fixed per member.
    /// </summary>
    internal static byte[] Build(IReadOnlyList<TestMember> members, out long[] dataStarts)
    {
        const ushort time = 0x6EAD, date = 0x5B87;
        using var file = new MemoryStream();
        var writer = new BinaryWriter(file);
        var central = new MemoryStream();
        var directory = new BinaryWriter(central);
        dataStarts = new long[members.Count];
        for (int index = 0; index < members.Count; index++)
        {
            var member = members[index];
            byte[] name = Encoding.UTF8.GetBytes(member.Name);
            uint crc = Crc32.HashToUInt32(member.Content);
            byte[] packed = member.Content;
            if (member.Deflate)
            {
                using var deflated = new MemoryStream();
                using (var deflate = new DeflateStream(deflated, CompressionLevel.Optimal, leaveOpen: true)) deflate.Write(member.Content);
                packed = deflated.ToArray();
            }
            byte[] data, extra = [];
            ushort method = (ushort)(member.Deflate ? 8 : 0), version = 20;
            uint storedCrc = crc;
            if (member.Cipher == Cipher.ZipCrypto)
            {
                var header = new byte[12];
                for (int i = 0; i < 11; i++) header[i] = (byte)(index * 37 + i * 11 + 1);
                header[11] = member.Descriptor ? (byte)(time >> 8) : (byte)(crc >> 24);
                var keys = ZipCryptoKeys.From(member.Password);
                data = [.. Encrypt(ref keys, header), .. Encrypt(ref keys, packed)];
            }
            else
            {
                int saltLength = member.AesStrength * 4 + 4, keyLength = member.AesStrength * 8 + 8;
                byte[] salt = Enumerable.Range(0, saltLength).Select(i => (byte)(index * 13 + i * 7 + 5)).ToArray();
                byte[] derived = Rfc2898DeriveBytes.Pbkdf2(member.Password, salt, 1000, HashAlgorithmName.SHA1, 2 * keyLength + 2);
                byte[] ciphertext = AesCtr(derived.AsSpan(0, keyLength), packed);
                byte[] mac = HMACSHA1.HashData(derived.AsSpan(keyLength, keyLength), ciphertext);
                data = [.. salt, .. derived.AsSpan(2 * keyLength, 2), .. ciphertext, .. mac.AsSpan(0, 10)];
                extra = new byte[11];
                BinaryPrimitives.WriteUInt16LittleEndian(extra, 0x9901);
                BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(2), 7);
                BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(4), (ushort)member.AesVersion);
                extra[6] = (byte)'A'; extra[7] = (byte)'E'; extra[8] = (byte)member.AesStrength;
                BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(9), method);
                method = 99; version = 51;
                storedCrc = member.WrongCrc ? crc ^ 0xA5A5A5A5 : member.AesVersion == 2 ? 0 : crc;
            }
            ushort flags = (ushort)(1 | (member.Descriptor ? 8 : 0) | 0x800 | member.ExtraFlags);
            long offset = file.Position;
            writer.Write(0x04034B50u); writer.Write(version); writer.Write(flags); writer.Write(method); writer.Write(time); writer.Write(date);
            writer.Write(member.Descriptor ? 0u : storedCrc); writer.Write(member.Descriptor ? 0u : (uint)data.Length);
            writer.Write(member.Descriptor ? 0u : (uint)member.Content.Length);
            writer.Write((ushort)name.Length); writer.Write((ushort)extra.Length); writer.Write(name); writer.Write(extra);
            dataStarts[index] = file.Position;
            writer.Write(data);
            if (member.Descriptor) { writer.Write(0x08074B50u); writer.Write(storedCrc); writer.Write((uint)data.Length); writer.Write((uint)member.Content.Length); }
            directory.Write(0x02014B50u); directory.Write((ushort)63); directory.Write(version); directory.Write(flags); directory.Write(method);
            directory.Write(time); directory.Write(date); directory.Write(storedCrc); directory.Write((uint)data.Length); directory.Write((uint)member.Content.Length);
            directory.Write((ushort)name.Length); directory.Write((ushort)extra.Length); directory.Write((ushort)0);
            directory.Write((ushort)0); directory.Write((ushort)0); directory.Write(0x20u); directory.Write((uint)offset);
            directory.Write(name); directory.Write(extra);
        }
        writer.Flush(); directory.Flush();
        uint start = (uint)file.Position, size = (uint)central.Length;
        central.WriteTo(file);
        writer.Write(0x06054B50u); writer.Write((ushort)0); writer.Write((ushort)0);
        writer.Write((ushort)members.Count); writer.Write((ushort)members.Count); writer.Write(size); writer.Write(start); writer.Write((ushort)0);
        writer.Flush();
        return file.ToArray();
    }

    private static byte[] Encrypt(ref ZipCryptoKeys keys, byte[] plain)
    {
        // Encrypting is decrypting's mirror: the keys advance on each plain byte, so run the cipher one byte at a time.
        var cipher = new byte[plain.Length];
        for (int i = 0; i < plain.Length; i++)
        {
            var probe = keys;
            Span<byte> one = [0];
            probe.Decrypt(one); // the keystream byte: decrypting zero gives it, but advances the probe with the wrong plain byte
            cipher[i] = (byte)(plain[i] ^ one[0]);
            Span<byte> real = [cipher[i]];
            keys.Decrypt(real);
        }
        return cipher;
    }

    private static byte[] AesCtr(ReadOnlySpan<byte> key, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = key.ToArray();
        var output = new byte[data.Length];
        var counter = new byte[16];
        var stream = new byte[16];
        for (long block = 0; block * 16 < data.Length; block++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(counter, (ulong)block + 1);
            aes.EncryptEcb(counter, stream, PaddingMode.None);
            int at = (int)(block * 16);
            for (int i = 0; i < 16 && at + i < data.Length; i++) output[at + i] = (byte)(data[at + i] ^ stream[i]);
        }
        return output;
    }

    private sealed class Sink : IEnumerationSink
    {
        public List<EntryData> Entries { get; } = [];
        public List<string> Notes { get; } = [];
        // The password note is context, not damage: anything reported as an issue fails the test.
        public void ReportIssue(LocalizedText message) => Assert.Fail("The listing reported an issue: " + message);
        public void ReportNote(LocalizedText message) => Notes.Add(message);
        public void AddBatch(ReadOnlySpan<EntryData> batch)
        {
            foreach (var entry in batch) Entries.Add(entry);
        }
    }
}
