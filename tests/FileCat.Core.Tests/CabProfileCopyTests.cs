using FileCat.Core.Archives;

namespace FileCat.Core.Tests;

public sealed class CabProfileCopyTests
{
    [Fact]
    public void A_cabinet_profile_rebuilt_without_its_Cab_options_is_refused_and_with_them_is_equal()
    {
        foreach (var original in new[]
        {
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2),
        })
        {
            var error = Assert.Throws<ArchiveWriteException>(() => new ArchiveWriteProfile(original.Format, original.Version,
                original.CompressionLevel, original.DictionaryBytes, original.SevenZip, original.Rar5));
            Assert.Equal(ArchiveWriteReason.InvalidRequest, error.Reason);
            Assert.Equal(original, new ArchiveWriteProfile(original.Format, original.Version, original.CompressionLevel,
                original.DictionaryBytes, original.SevenZip, original.Rar5, cab: original.Cab));
        }
    }
}
