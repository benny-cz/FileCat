using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using FileCat.Core.Archives;

namespace FileCat.Core.Tests;

public sealed class ArchiveCabProfileTests
{
    private static ArchiveWriteProfile Profile(int index) => index switch
    {
        60 => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored),
        >= 61 and <= 63 => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: index - 60),
        >= 64 and <= 77 => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 15 + (index - 64) / 2,
            2 + (index - 64) % 2),
        78 => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
        _ => throw new ArgumentOutOfRangeException(nameof(index)),
    };

    private static byte[] Encode(ArchiveWriteProfile profile)
    {
        var data = new byte[ArchiveWriteProfileEncoding.MaximumBytes];
        Assert.Equal(52, ArchiveWriteProfileEncoding.Write(profile, data));
        return data;
    }

    private static int[] Values(ArchiveWriteProfile profile) => Enumerable.Range(0, 13)
        .Select(i => BinaryPrimitives.ReadInt32LittleEndian(Encode(profile).AsSpan(i * 4))).ToArray();

    private static void Invalid(Action action) =>
        Assert.Equal(ArchiveWriteReason.InvalidRequest, Assert.Throws<ArchiveWriteException>(action).Reason);

    [Fact]
    public void The_four_vectors_of_the_plan_are_the_encoding()
    {
        var vectors = new (ArchiveWriteProfile Profile, int[] Values)[]
        {
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), [10, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: 2), [10, 2, 2, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0]),
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2), [10, 2, 2, 2097152, 3, 0, 0, 0, 0, 0, 0, 0, 0]),
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3), [10, 2, 3, 0, 255, 0, 0, 0, 0, 0, 0, 0, 0]),
        };
        foreach (var (profile, expected) in vectors)
        {
            Assert.Equal(expected, Values(profile));
            Assert.Equal(profile, ArchiveWriteProfileEncoding.Decode(Encode(profile)));
            var json = ArchiveWriteProfileEncoding.ToJson(profile);
            Assert.Equal(13, json.Count);
            Assert.Equal(expected, json.Select(pair => (int)pair.Value!).ToArray());
        }
    }

    public static IEnumerable<object[]> Profiles() => Enumerable.Range(60, 19).Select(i => new object[] { i });

    [Theory]
    [MemberData(nameof(Profiles))]
    public void Every_cab_profile_round_trips_all_public_contracts(int index) =>
        ArchiveWriteProfileV2Tests.CheckPublicContracts(index, Profile(index));

    [Fact]
    public void Only_the_combinations_of_the_validation_table_are_profiles()
    {
        Invalid(() => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored, level: 1));
        Invalid(() => new ArchiveWriteProfile(ArchiveWriteFormat.Cab, 2, 0, 1, cab: new(ArchiveCabMethod.Stored)));
        Invalid(() => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip));
        Invalid(() => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: 4));
        Invalid(() => new ArchiveWriteProfile(ArchiveWriteFormat.Cab, 2, 2, 1, cab: new(ArchiveCabMethod.Mszip)));
        Invalid(() => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 1));
        Invalid(() => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 4));
        Invalid(() => new ArchiveWriteProfile(ArchiveWriteFormat.Cab, 2, 2, 98304, cab: new(ArchiveCabMethod.Lzx)));
        Invalid(() => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve));
        Invalid(() => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 2));
        Invalid(() => new ArchiveWriteProfile(ArchiveWriteFormat.Cab, 2, 3, 1, cab: new(ArchiveCabMethod.Preserve)));
        Invalid(() => new ArchiveCabOptions((ArchiveCabMethod)2));
        Invalid(() => new ArchiveCabOptions((ArchiveCabMethod)4));
        Invalid(() => new ArchiveWriteProfile(ArchiveWriteFormat.Cab, 2, 0, 0, new(), cab: new(ArchiveCabMethod.Stored)));
        Invalid(() => new ArchiveWriteProfile(ArchiveWriteFormat.Cab, 2, 0, 0, rar5: new(), cab: new(ArchiveCabMethod.Stored)));
        Invalid(() => new ArchiveWriteProfile(ArchiveWriteFormat.Cab, 2, 0, 0, encryption: new(ArchiveEncryptionMode.Data), cab: new(ArchiveCabMethod.Stored)));
        Invalid(() => new ArchiveWriteProfile(ArchiveWriteFormat.Cab, 2, 0, 0));
        Invalid(() => new ArchiveWriteProfile(ArchiveWriteFormat.Cab));
        Invalid(() => new ArchiveWriteProfile(ArchiveWriteFormat.Cab, cab: new(ArchiveCabMethod.Stored)));
        Invalid(() => new ArchiveWriteProfile(ArchiveWriteFormat.Zip, cab: new(ArchiveCabMethod.Stored)));
        Invalid(() => new ArchiveWriteProfile(ArchiveWriteFormat.SevenZip, 2, 0, 8 << 20, new(), cab: new(ArchiveCabMethod.Stored)));
    }

    [Fact]
    public void Reserved_slots_must_be_zero_when_decoding()
    {
        var original = Encode(Profile(64));
        for (int slot = 5; slot <= 12; slot++)
        {
            byte[] invalid = (byte[])original.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(invalid.AsSpan(slot * 4), 1);
            Invalid(() => ArchiveWriteProfileEncoding.Decode(invalid));
        }
        byte[] method = (byte[])original.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(method.AsSpan(16), 2);
        Invalid(() => ArchiveWriteProfileEncoding.Decode(method));
        byte[] dictionary = Encode(Profile(62));
        BinaryPrimitives.WriteInt32LittleEndian(dictionary.AsSpan(12), 1);
        Invalid(() => ArchiveWriteProfileEncoding.Decode(dictionary));
    }

    [Fact]
    public void ForCab_maps_the_exponent_to_bytes_and_0_to_0()
    {
        for (int exponent = 15; exponent <= 21; exponent++)
        {
            var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, exponent, 2);
            Assert.Equal(1 << exponent, profile.DictionaryBytes);
            Assert.Equal(2, profile.Version);
        }
        Assert.Equal(0, Profile(60).DictionaryBytes);
        Assert.Equal(0, Profile(62).DictionaryBytes);
        foreach (int exponent in new[] { 14, 22, 47, 53, -17 })
            Invalid(() => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, exponent, 2));
        foreach (var method in new[] { ArchiveCabMethod.Stored, ArchiveCabMethod.Mszip, ArchiveCabMethod.Preserve })
            Invalid(() => ArchiveWriteProfile.ForCab(method, 21, method == ArchiveCabMethod.Stored ? 0 : method == ArchiveCabMethod.Mszip ? 2 : 3));
    }

    [Fact]
    public void A_changed_option_changes_digests_and_is_not_accepted_by_readers_of_the_other()
    {
        foreach (var (before, after) in new[] { (Profile(62), Profile(78)), (Profile(64), Profile(66)), (Profile(64), Profile(65)) })
        {
            Assert.NotEqual(before, after);
            Assert.NotEqual(Encode(before), Encode(after));
            Assert.NotEqual(ArchiveAssessmentWire.RequestDigest(new(before, 1, new string('0', 64))),
                ArchiveAssessmentWire.RequestDigest(new(after, 1, new string('0', 64))));
        }
    }

    [Fact]
    public void The_reflection_JSON_of_a_profile_keeps_the_persisted_names()
    {
        var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
        foreach (var method in Enum.GetValues<ArchiveCabMethod>())
        {
            var profile = ArchiveWriteProfile.ForCab(method, method == ArchiveCabMethod.Lzx ? 21 : 0,
                method == ArchiveCabMethod.Stored ? 0 : method == ArchiveCabMethod.Mszip ? 2 : method == ArchiveCabMethod.Lzx ? 2 : 3);
            string json = JsonSerializer.Serialize(profile, options);
            Assert.Contains("\"Format\":\"Cab\"", json, StringComparison.Ordinal);
            Assert.Contains("\"Cab\":{\"Method\":\"" + method + "\"}", json, StringComparison.Ordinal);
            Assert.Equal(profile, JsonSerializer.Deserialize<ArchiveWriteProfile>(json, options));
        }
        Assert.DoesNotContain("\"Cab\"", JsonSerializer.Serialize(ArchiveWriteProfile.ForRar5(), options), StringComparison.Ordinal);
    }

    [Fact]
    public void The_smallest_output_of_a_cabinet_transform_is_36_bytes() =>
        Assert.Equal(36, ArchiveTransformWire.MinimumOutputLength(ArchiveWriteFormat.Cab));
}
