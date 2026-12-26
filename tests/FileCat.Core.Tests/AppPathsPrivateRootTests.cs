using FileCat.Core.FileSystem;
using FileCat.Core.State;
using Xunit;

namespace FileCat.Core.Tests;

/// <summary>
/// The listing scratch and hex originals of a FileCat started without --data live in the account's own local data, also
/// when that folder does not exist yet (a fresh account, a disposable HOME). Before, .NET's empty answer for a missing
/// folder sent them to a shared /tmp/FileCat, which the first account to use it owned: the CI runner's account had made
/// it, and every other account's terminal refused to start there with errno 13.
/// </summary>
public sealed class AppPathsPrivateRootTests
{
    [Fact]
    public void The_private_root_is_the_accounts_local_data_whether_or_not_it_exists()
    {
        string missing = Path.Combine(Path.GetTempPath(), "filecat-missing-" + Guid.NewGuid().ToString("N"), ".local", "share");
        Assert.False(Directory.Exists(missing));
        Assert.Equal(Path.Combine(missing, "FileCat"), AppPaths.DefaultPrivateRoot(missing));
    }

    [Fact]
    public void Without_any_local_data_the_temporary_fallback_is_the_accounts_own()
    {
        string root = AppPaths.DefaultPrivateRoot("");
        Assert.Equal(Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetDirectoryName(Path.GetFullPath(root)));
        if (!OperatingSystem.IsWindows())
            Assert.Equal("FileCat-" + UnixPermissions.CurrentUserId, Path.GetFileName(root));
    }

    [Fact]
    public void A_fresh_accounts_scratch_and_hex_originals_are_under_its_local_data_not_the_temporary_folder()
    {
        // The test process's stand-in for the account's folders (tests/TestUserFolders.cs): its "local" folder does not
        // exist until FileCat creates its state there, as on a fresh account.
        string local = Path.Combine(AppPaths.UserFoldersForTests!, "local");
        var usual = AppPaths.Usual("fresh-" + Guid.NewGuid().ToString("N")[..8]);
        Assert.StartsWith(Path.Combine(local, "FileCat") + Path.DirectorySeparatorChar, usual.ListingScratchDirectory, StringComparison.Ordinal);
        Assert.StartsWith(Path.Combine(local, "FileCat") + Path.DirectorySeparatorChar, usual.HexRecoveryDirectory, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.Combine(Path.GetTempPath(), "FileCat") + Path.DirectorySeparatorChar, usual.ListingScratchDirectory, StringComparison.Ordinal);
    }
}
