using System.Net.Sockets;
using System.Runtime.InteropServices;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.State;

/// <summary>
/// The launch guard of FileCat's Flatpak. Its sandbox shows root as nobody and has no host processes to look at, so the
/// host service (eng/flatpak-bridge) checks the host's lock files and its other FileCat processes before it grants a start.
/// The sandbox receives only read-only lock descriptors, never the host paths. The service cannot tell a Flatpak from
/// another program of the same account.
/// </summary>
internal sealed unsafe partial class FlatpakBridgeGuard : IDisposable, ILaunchPermit
{
    [Technical]
    internal const string InstalledSocket = "/run/filecat/bridge-v1.sock";
    /// <summary>The protocol this FileCat speaks (PROTOCOL_NEWEST in filecat-account-bridge.py when it was built).</summary>
    internal const byte Protocol = 1;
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
            throw LaunchRefusal.Error(LaunchRefusalCause.UnverifiableEndpoint, StateMsg.HostServiceSentSameLockText);
    }

    internal static FlatpakBridgeGuard OpenInstalled(Action? waiting = null) => Open(InstalledSocket, waiting);

    /// <summary>The service has a limit of starts at a time (ACCOUNT_LIMIT there): one too many asks again for this long.</summary>
    internal static readonly TimeSpan CrowdedWait = TimeSpan.FromSeconds(10);

    /// <summary>Tests use a private socket.</summary>
    internal static FlatpakBridgeGuard Open(string socketPath, Action? waiting = null, TimeSpan? crowdedWait = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try { return Ask(socketPath, waiting); }
            catch (IOException refusal) when (LaunchRefusal.CauseOf(refusal) == LaunchRefusalCause.HostServiceCrowded &&
                clock.Elapsed < (crowdedWait ?? CrowdedWait)) { Thread.Sleep(200); }
        }
    }

    private static FlatpakBridgeGuard Ask(string socketPath, Action? waiting)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
            throw Fault.New<PlatformNotSupportedException>(StateMsg.FlatpakLaunchGuardNeedsLinuxText);
        SafeFileHandle? active = null, account = null;
        try
        {
            using var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified)
            { ReceiveTimeout = 20_000, SendTimeout = 20_000 };
            using var connectLimit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            connection.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), connectLimit.Token).GetAwaiter().GetResult();
            Send(connection, (byte)'B', Protocol);
            active = ReceiveDescriptor(connection, 0x1a4);
            // The service holds admission now, which a scan would hold: only a session that runs alone can be in the way.
            if (!TryLock(active, LockShared | LockNonBlocking))
                throw LaunchRefusal.Error(LaunchRefusalCause.SoleSessionRunning,
                    StateMsg.FileCatSessionHoldsMachineGuardAloneText);
            Send(connection, (byte)'L');
            Expect(connection, (byte)'G');
            account = ReceiveDescriptor(connection, 0x180);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool announced = false;
            while (!TryLock(account, LockExclusive | LockNonBlocking))
            {
                if (clock.Elapsed >= TimeSpan.FromSeconds(10))
                    throw LaunchRefusal.Error(LaunchRefusalCause.SessionBusy, StateMsg.AnotherFileCatSessionStillChangingFilesText);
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
            // Not there (or not granted to the sandbox), or there with nobody listening.
            bool missing = error.SocketErrorCode is SocketError.AddressNotAvailable or SocketError.ConnectionRefused or
                SocketError.AccessDenied || error.NativeErrorCode == 2 /* ENOENT */;
            throw LaunchRefusal.Error(missing ? LaunchRefusalCause.HostServiceMissing : LaunchRefusalCause.HostServiceFailed,
                StateMsg.HostServiceDidNotAnswerText, error);
        }
        catch (OperationCanceledException error)
        {
            throw LaunchRefusal.Error(LaunchRefusalCause.HostServiceFailed, StateMsg.HostServiceDidNotAcceptText, error);
        }
        finally
        {
            account?.Dispose();
            active?.Dispose();
        }
    }

    private static void Send(Socket connection, params ReadOnlySpan<byte> message)
    {
        Span<byte> answer = stackalloc byte[1];
        try
        {
            if (connection.Send(message) == message.Length) return;
        }
        catch (SocketException)
        {
            // The service may have refused and closed before this was sent; its reason can still be read.
            int count;
            try { count = connection.Receive(answer); }
            catch (SocketException) { count = 0; }
            if (count == 1 && answer[0] == (byte)'D') throw Refused(connection);
            throw;
        }
        throw LaunchRefusal.Error(LaunchRefusalCause.HostServiceFailed, StateMsg.HostServiceRequestCutShortText);
    }

    private static void Expect(Socket connection, byte wanted)
    {
        Span<byte> answer = stackalloc byte[1];
        int count = connection.Receive(answer);
        if (count == 1 && answer[0] == wanted) return;
        if (count == 1 && answer[0] == (byte)'D') throw Refused(connection);
        throw LaunchRefusal.Error(LaunchRefusalCause.HostServiceFailed, StateMsg.HostServiceEndedStartText);
    }

    /// <summary>The rest of a refusal, after its 'D': the reason, and the oldest and newest protocol the service speaks.</summary>
    private static IOException Refused(Socket connection)
    {
        Span<byte> rest = stackalloc byte[3];
        int read = 0;
        try
        {
            while (read < rest.Length && connection.Receive(rest[read..]) is > 0 and var more) read += more;
        }
        catch (SocketException) { }
        return read == rest.Length ? Refusal(rest[0], rest[1], rest[2])
            : LaunchRefusal.Error(LaunchRefusalCause.HostServiceFailed, StateMsg.HostServiceRefusedWithoutReasonText);
    }

    /// <summary>A refusal's reason as the cause that native starts use, where they have the same one.</summary>
    internal static IOException Refusal(byte reason, byte oldest, byte newest)
    {
        LaunchRefusalCause cause = reason switch
        {
            1 => newest < Protocol ? LaunchRefusalCause.HostServiceOutdated : LaunchRefusalCause.FlatpakOutdated,
            2 => LaunchRefusalCause.UnverifiableEndpoint,
            3 => LaunchRefusalCause.ScanBusy,
            4 => LaunchRefusalCause.LegacyPeer,
            5 => LaunchRefusalCause.CensusIncomplete,
            7 => LaunchRefusalCause.HostServiceCrowded,
            8 => LaunchRefusalCause.HostKernelOutdated,
            _ => LaunchRefusalCause.HostServiceFailed, // 6 the account's runtime folder, 9 anything else
        };
        return LaunchRefusal.Error(cause, StateMsg.HostServiceRefusedStartText(reason, oldest, newest, Protocol));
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
            if (count < 0) throw LaunchRefusal.Error(LaunchRefusalCause.HostServiceFailed, StateMsg.HostServiceSentNoLockText(Marshal.GetLastPInvokeError()));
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
                if (count == 1 && *data == (byte)'D' && received.Count == 0) throw Refused(connection);
                if (count != 1 || *data != (byte)'F' || (flags & 0x28 /* MSG_TRUNC | MSG_CTRUNC */) != 0 ||
                    !exactTransfer || received.Count != 1)
                    throw LaunchRefusal.Error(LaunchRefusalCause.HostServiceFailed, StateMsg.HostServiceSentIncompleteLockText);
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
            throw LaunchRefusal.Error(LaunchRefusalCause.UnverifiableEndpoint, StateMsg.HostServiceSentUnsafeLockText);
        return facts.Value.Identity;
    }

    private void Verify()
    {
        if (_closed || CheckDescriptor(_active, 0x1a4) != _activeIdentity ||
            CheckDescriptor(_account, 0x180) != _accountIdentity)
            throw Fault.New<IOException>(StateMsg.FlatpakLaunchLocksChangedText);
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
            if (Volatile.Read(ref _released) != 0) throw Fault.New<IOException>(StateMsg.FlatpakAccountClaimHasEndedText);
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
            if (Volatile.Read(ref _released) != 0) throw Fault.New<IOException>(StateMsg.FlatpakMachinePermitHasEndedText);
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
            throw Fault.Attach(new IOException(StateMsg.FlatpakGuardLockFailedErrnoError(error), error), StateMsg.FlatpakGuardLockFailedErrnoErrorText(error));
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
