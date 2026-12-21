using System.Net.Sockets;
using System.Runtime.InteropServices;
using FileCat.Core.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.State;

/// <summary>
/// Development client for the fixed account-only host bridge. The broker performs host endpoint validation and
/// the host process census before it grants startup. The sandbox receives only read-only lock descriptors, never
/// the host paths. This does not authenticate a Flatpak app or qualify archive workers after UI process death.
/// </summary>
internal sealed unsafe partial class FlatpakBridgeGuard : IDisposable, ILaunchPermit
{
    internal const string InstalledSocket = "/run/filecat/bridge-v1.sock";
    private const int LockShared = 1, LockExclusive = 2, LockNonBlocking = 4, LockRelease = 8;
    private const int MsgCmsgCloexec = 0x40000000, SolSocket = 1, ScmRights = 1;
    private readonly SafeFileHandle _active;
    private readonly SafeFileHandle _account;
    private readonly FileIdentity _activeIdentity;
    private readonly FileIdentity _accountIdentity;
    private readonly object _gate = new();
    private int _work;
    private bool _disposed, _closed;

    private FlatpakBridgeGuard(SafeFileHandle active, SafeFileHandle account)
    {
        _active = active;
        _account = account;
        _activeIdentity = CheckDescriptor(active, 0x1a4 /* 0644 */);
        _accountIdentity = CheckDescriptor(account, 0x180 /* 0600 */);
        if (_activeIdentity == _accountIdentity)
            throw new IOException("The host bridge returned the same endpoint for both guard roles.");
    }

    internal static FlatpakBridgeGuard OpenInstalled(Action? waiting = null) => Open(InstalledSocket, waiting);

    /// <summary>A private bridge socket may be used for development qualification without a product profile.</summary>
    internal static FlatpakBridgeGuard Open(string socketPath, Action? waiting = null)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
            throw new PlatformNotSupportedException("The account-only bridge client requires Linux x64 or arm64.");
        SafeFileHandle? active = null, account = null;
        try
        {
            using var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified)
            { ReceiveTimeout = 20_000, SendTimeout = 20_000 };
            using var connectLimit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            connection.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), connectLimit.Token).GetAwaiter().GetResult();
            Send(connection, (byte)'B');
            active = ReceiveDescriptor(connection, 0x1a4);
            if (!TryLock(active, LockShared | LockNonBlocking))
                throw new IOException("A native FileCat scan owns the machine guard; Flatpak startup was refused.");
            Send(connection, (byte)'L');
            Expect(connection, (byte)'G');
            account = ReceiveDescriptor(connection, 0x180);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool announced = false;
            while (!TryLock(account, LockExclusive | LockNonBlocking))
            {
                if (clock.Elapsed >= TimeSpan.FromSeconds(10))
                    throw new IOException("Another FileCat session is still changing files for this account.");
                if (!announced && clock.ElapsedMilliseconds >= 250)
                {
                    announced = true;
                    waiting?.Invoke();
                }
                Thread.Sleep(50);
            }
            Send(connection, (byte)'A');
            Expect(connection, (byte)'S');
            var guard = new FlatpakBridgeGuard(active, account);
            active = account = null;
            return guard;
        }
        catch (SocketException error)
        {
            throw new IOException("The installed account-only host bridge is unavailable or refused admission.", error);
        }
        catch (OperationCanceledException error)
        {
            throw new IOException("Connecting to the account-only host bridge exceeded its time budget.", error);
        }
        finally
        {
            account?.Dispose();
            active?.Dispose();
        }
    }

    private static void Send(Socket connection, byte tag)
    {
        if (connection.Send([tag]) != 1) throw new IOException("The host bridge request was incomplete.");
    }

    private static void Expect(Socket connection, byte wanted)
    {
        Span<byte> answer = stackalloc byte[1];
        if (connection.Receive(answer) != 1 || answer[0] != wanted)
            throw new IOException("The host bridge refused startup or returned an incompatible protocol response.");
    }

    private static SafeFileHandle ReceiveDescriptor(Socket connection, uint mode)
    {
        byte* message = stackalloc byte[64];
        byte* control = stackalloc byte[64];
        byte* data = stackalloc byte[1];
        long* iov = stackalloc long[2];
        new Span<byte>(message, 64).Clear();
        new Span<byte>(control, 64).Clear();
        iov[0] = (long)data;
        iov[1] = 1;
        *(long*)(message + 16) = (long)iov;
        *(long*)(message + 24) = 1;
        *(long*)(message + 32) = (long)control;
        *(long*)(message + 40) = 64;
        bool referenced = false;
        try
        {
            connection.SafeHandle.DangerousAddRef(ref referenced);
            long count;
            long deadline = Environment.TickCount64 + 20_000;
            while (true)
            {
                count = RecvMsg(checked((int)connection.SafeHandle.DangerousGetHandle()), message, MsgCmsgCloexec);
                if (count >= 0) break;
                int error = Marshal.GetLastPInvokeError();
                if (error == 4 /* EINTR */) continue;
                if (error != 11 /* EAGAIN */ || Environment.TickCount64 >= deadline) break;
                _ = connection.Poll(100_000, SelectMode.SelectRead);
            }
            if (count < 0) throw new IOException($"The host bridge descriptor transfer failed (errno {Marshal.GetLastPInvokeError()}).");
            long controlLength = *(long*)(message + 40);
            int flags = *(int*)(message + 48);
            var received = new List<SafeFileHandle>();
            bool exactTransfer = false;
            try
            {
                // Linux x64 and arm64: cmsghdr is 16 bytes, CMSG_LEN(sizeof(int)) is 20 and CMSG_SPACE is 24.
                for (long offset = 0; offset + 16 <= controlLength && offset < 64;)
                {
                    long length = *(long*)(control + offset);
                    if (length < 16 || offset + length > controlLength || offset + length > 64) break;
                    if (*(int*)(control + offset + 8) == SolSocket && *(int*)(control + offset + 12) == ScmRights)
                    {
                        for (long at = offset + 16; at + 4 <= offset + length; at += 4)
                            received.Add(new SafeFileHandle(*(int*)(control + at), ownsHandle: true));
                        exactTransfer = offset == 0 && length == 20 && controlLength == 24 && received.Count == 1;
                    }
                    offset += (length + 7) & ~7L;
                }
                if (count != 1 || *data != (byte)'F' || (flags & 0x28 /* MSG_TRUNC | MSG_CTRUNC */) != 0 ||
                    !exactTransfer || received.Count != 1)
                    throw new IOException("The host bridge returned an incomplete or incompatible descriptor transfer.");
                _ = CheckDescriptor(received[0], mode);
                var accepted = received[0];
                received.Clear();
                return accepted;
            }
            finally { foreach (var descriptor in received) descriptor.Dispose(); }
        }
        finally { if (referenced) connection.SafeHandle.DangerousRelease(); }
    }

    private static FileIdentity CheckDescriptor(SafeFileHandle file, uint mode)
    {
        var facts = UnixFiles.Stat(file);
        int flags = Fcntl(checked((int)file.DangerousGetHandle()), 3 /* F_GETFL */);
        if (facts is not { IsRegular: true, LinkCount: 1 } || facts.Value.Mode != mode ||
            (mode == 0x180 && facts.Value.Owner != UnixPermissions.CurrentUserId) ||
            !MachineLaunchGuard.IsTmpfs(file) || flags < 0 || (flags & 3) != 0)
            throw new IOException("The host bridge returned an unsafe lock descriptor.");
        return facts.Value.Identity;
    }

    private void Verify()
    {
        if (_closed || CheckDescriptor(_active, 0x1a4) != _activeIdentity ||
            CheckDescriptor(_account, 0x180) != _accountIdentity)
            throw new IOException("The host bridge guard descriptors changed after admission.");
    }

    T ILaunchPermit.WithOrdinaryStartupPermit<T>(Func<T> action)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Verify();
            T value = action();
            Verify();
            return value;
        }
    }

    ILaunchWorkLease ILaunchPermit.HoldOrdinaryWork()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Verify();
            _work++;
            return new WorkLease(this);
        }
    }

    internal IAccountOwnerHold? TryHoldAccountOwner()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Verify();
            return TryLock(_account, LockExclusive | LockNonBlocking) ? new AccountHold(this) : null;
        }
    }

    private sealed class AccountHold(FlatpakBridgeGuard owner) : IAccountOwnerHold
    {
        private int _released;
        public void Verify()
        {
            if (Volatile.Read(ref _released) != 0) throw new IOException("The Flatpak account claim has ended.");
            lock (owner._gate) owner.Verify();
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            lock (owner._gate) _ = TryLock(owner._account, LockRelease);
        }
    }

    private sealed class WorkLease(FlatpakBridgeGuard owner) : ILaunchWorkLease
    {
        private int _released;
        public void Verify()
        {
            if (Volatile.Read(ref _released) != 0) throw new IOException("The Flatpak machine permit has ended.");
            lock (owner._gate) owner.Verify();
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            lock (owner._gate)
            {
                if (--owner._work == 0 && owner._disposed) owner.Close();
            }
        }
    }

    private static bool TryLock(SafeFileHandle file, int operation)
    {
        int fd = checked((int)file.DangerousGetHandle());
        while (true)
        {
            if (Flock(fd, operation) == 0) return true;
            int error = Marshal.GetLastPInvokeError();
            if (error == 4) continue;
            if (error == 11) return false;
            throw new IOException($"The Flatpak guard lock failed (errno {error}).", error);
        }
    }

    private void Close()
    {
        if (_closed) return;
        _closed = true;
        _account.Dispose();
        _active.Dispose();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_work == 0) Close();
        }
    }

    [LibraryImport("libc", EntryPoint = "recvmsg", SetLastError = true)]
    private static partial long RecvMsg(int socket, byte* message, int flags);
    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static partial int Flock(int descriptor, int operation);
    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static partial int Fcntl(int descriptor, int command);
}
