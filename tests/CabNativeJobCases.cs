using System.Buffers.Binary;
using System.Text;
using FileCat.Core.Archives;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Tests;

internal static class CabNativeJobCases
{
    public static IEnumerable<object[]> CreationProfiles()
    {
        yield return [ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored)];
        yield return [ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: 2)];
        yield return [ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2)];
        yield return [ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 15, 3)];
    }

    internal static byte[] CreationPayload()
    {
        byte[] payload = new byte[3 * 32768 + 19];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i % 47);
        return payload;
    }

    internal static IReadOnlyDictionary<string, byte[]> MixedPayloads()
    {
        var payloads = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string prefix in new[] { "m", "l", "s" })
        {
            byte salt = (byte)prefix[0];
            payloads.Add(prefix + "/one.bin", Bytes(40000, salt));
            payloads.Add(prefix + "/two.bin", Bytes(5, (byte)(salt + 1)));
        }
        return payloads;
    }

    internal static byte[] MixedCabinet()
    {
        var payloads = MixedPayloads();
        byte[] m = [.. payloads["m/one.bin"], .. payloads["m/two.bin"]];
        byte[] l = [.. payloads["l/one.bin"], .. payloads["l/two.bin"]];
        byte[] s = [.. payloads["s/one.bin"], .. payloads["s/two.bin"]];
        var builder = new CabTestBuilder()
            .AddFolder(1, m.Chunk(32768).Select(Block.Mszip).ToArray())
            .AddFolder(0x1003, l.Chunk(32768).Select((frame, index) => Block.LzxRaw(frame, index == 0)).ToArray())
            .AddFolder(0, s.Chunk(32768).Select(Block.Stored).ToArray());
        foreach (string name in payloads.Keys) builder.AddFile(name, (ushort)(name[0] == 'm' ? 0 : name[0] == 'l' ? 1 : 2),
            name.Contains("/one", StringComparison.Ordinal) ? 0u : 40000u, (uint)payloads[name].Length);
        return builder.Build();
    }

    internal static byte[] UpdatePayload() => Bytes(211, 201);

    internal static IReadOnlyDictionary<string, ushort> CabFileAttributes(byte[] cabinet)
    {
        ReadOnlySpan<byte> bytes = cabinet;
        if (bytes.Length < 36 || !bytes[..4].SequenceEqual("MSCF"u8))
            throw new InvalidDataException("The test output is not a CAB file.");
        int at = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes[16..]));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(bytes[28..]);
        var attributes = new Dictionary<string, ushort>(count, StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            if (at < 0 || at > bytes.Length - 17)
                throw new InvalidDataException("The test output has a truncated CAB file entry.");
            ushort value = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(at + 14)..]);
            int nameEnd = bytes[(at + 16)..].IndexOf((byte)0);
            if (nameEnd < 0 || nameEnd > 255)
                throw new InvalidDataException("The test output has an invalid CAB file name.");
            string name = Encoding.UTF8.GetString(bytes.Slice(at + 16, nameEnd));
            if (!attributes.TryAdd(name, value))
                throw new InvalidDataException("The test output has a duplicate CAB file name.");
            at = checked(at + 17 + nameEnd);
        }
        return attributes;
    }

    internal static ArchiveChange UpdateChange(string operation, string sourcePath) => operation switch
    {
        "add" => new(ArchiveChangeKind.AddFile, "added.bin", sourcePath),
        "replace" => new(ArchiveChangeKind.Replace, "m/one.bin", sourcePath),
        "rename" => new(ArchiveChangeKind.Rename, "l/two.bin", NewMemberPath: "l/renamed.bin"),
        "delete" => new(ArchiveChangeKind.Delete, "s/two.bin"),
        _ => throw new ArgumentOutOfRangeException(nameof(operation)),
    };

    internal static Dictionary<string, byte[]> ExpectedUpdate(string operation)
    {
        var files = MixedPayloads().ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        byte[] replacement = UpdatePayload();
        switch (operation)
        {
            case "add": files.Add("added.bin", replacement); break;
            case "replace": files["m/one.bin"] = replacement; break;
            case "rename": files.Add("l/renamed.bin", files["l/two.bin"]); files.Remove("l/two.bin"); break;
            case "delete": files.Remove("s/two.bin"); break;
            default: throw new ArgumentOutOfRangeException(nameof(operation));
        }
        return files;
    }

    private static byte[] Bytes(int length, byte salt)
    {
        var bytes = new byte[length];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)((i * 17 + salt) % 251);
        return bytes;
    }
}
