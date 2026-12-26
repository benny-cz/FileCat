using FileCat.Core.State;

namespace FileCat.Core.Tests;

/// <summary>
/// The account mutation lock is created with mode 0600 and can be reopened. On Apple arm64 the creation mode of the
/// variadic open(2) travels on the stack; passing it in a register once created locks with arbitrary permissions
/// that a later session could not reopen.
/// </summary>
public sealed class AccountMutationLockModeTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void The_owner_lock_is_private_and_reopens_after_release()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Unix creation modes only.");
        string root = _dir.Dir("owner");
        File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using (var first = new AccountMutationCoordinator(root))
        using (Assert.IsType<AccountMutationCoordinator.Lease>(first.TryAcquire())) { }
        string lockPath = Path.Join(root, ".filecat-mutation-owner-v1.lock");
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(lockPath));
        using var second = new AccountMutationCoordinator(root);
        using (Assert.IsType<AccountMutationCoordinator.Lease>(second.TryAcquire())) { }
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(lockPath));
    }
}
