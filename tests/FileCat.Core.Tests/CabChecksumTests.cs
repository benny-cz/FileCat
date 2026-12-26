using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class CabChecksumTests
{
    [Fact]
    public void The_three_makecab_vectors_have_their_checksums()
    {
        byte[] small = CabFixtureInputs.Small.ToArray();
        Assert.Equal(0x58152957u, CabChecksum.Compute([45, 0, 45, 0], small));
        Assert.Equal(0xe16c454cu, CabChecksum.Compute([23, 0, 45, 0], Convert.FromHexString("434bcb48cdc9c957484e4ccacc4b2dd151c0c7e5e50200")));
        Assert.Equal(0xd7459366u, CabChecksum.Compute([66, 0, 45, 0],
            [.. Convert.FromHexString("5b80808d0030d0020f0000000100000001000000"), .. small, 0]));
    }

    [Fact]
    public void One_two_and_three_trailing_bytes_fold_with_the_first_byte_highest()
    {
        uint[] expected = [0x00010010u, 0x00021120u, 0x00122230u, 0x44372215u];
        byte[] bytes = [0x11, 0x22, 0x33, 0x44];
        for (byte i = 1; i <= 4; i++)
            Assert.Equal(expected[i - 1], CabChecksum.Compute([i, 0, i, 0], bytes.AsSpan(0, i)));
    }

    [Fact]
    public void A_data_block_reserve_belongs_to_the_second_pass()
    {
        Assert.Equal(0x00a0a2b3u, CabChecksum.Compute([1, 0, 1, 0, 0xa1, 0xa2, 0xa3], [0x11]));
        Assert.NotEqual(0x00a0a2b3u, CabChecksum.Compute([], [1, 0, 1, 0, 0xa1, 0xa2, 0xa3, 0x11]));
    }

    [Fact]
    public void Every_record_of_every_makecab_fixture_has_the_checksum_it_carries()
    {
        foreach (string path in Directory.EnumerateFiles(CabFixtures.FixtureDirectory, "FileCat.Cab*.cab"))
        {
            byte[] bytes = File.ReadAllBytes(path);
            var cabinet = CabTestParser.Parse(bytes);
            foreach (var block in cabinet.Folders.SelectMany(folder => folder.Blocks))
                Assert.Equal(block.Checksum, CabChecksum.Compute(bytes.AsSpan(block.Start + 4, 4 + block.Reserve.Length), block.Payload));
        }
    }
}
