using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FileCat.Core.Archives.Cab;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Elevation;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows.Shell;

internal interface ITrustHelper : IDisposable
{
    Stream Input { get; }
    Stream Output { get; }
    void Kill();
    bool WaitForExit(TimeSpan remaining, out int exitCode);
}

/// <summary>Names and holds the exact local file before asking a one-shot low-integrity helper for Windows' opinion.</summary>
internal sealed unsafe partial class CabinetTrustVerifier(string helperPath, Func<string, string, ITrustHelper>? start = null) : ISignatureTrustVerifier
{
    internal const int MaxGuardComponents = 256;
    internal static readonly TimeSpan BaseTimeout = TimeSpan.FromSeconds(10);
    internal const long BytesPerExtraSecond = 50L * 1024 * 1024;
    internal static readonly TimeSpan MaxTimeout = TimeSpan.FromSeconds(120);
    private readonly Func<string, string, ITrustHelper> _start = start ?? ((executable, argument) =>
        new NativeTrustHelper(RestrictedProcess.Start(executable, argument, lowIntegrity: true,
            memoryLimitBytes: 1L << 30, requireLowIntegrity: true)));

    /// <summary>
    /// Runs the helper's start and conversation on a thread of their own. The limit runs from before they begin, and work
    /// queued on the shared pool could wait there for a thread on a busy machine while the helper's time ran out.
    /// </summary>
    private static Task<T> OwnThread<T>(Func<T> work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    internal static TimeSpan TimeLimit(long bytes) => TimeSpan.FromSeconds(Math.Min(MaxTimeout.TotalSeconds,
        BaseTimeout.TotalSeconds + Math.Max(0, bytes) / BytesPerExtraSecond));

    public ICabTrustLease? TryAcquire(FileContentSource source, CancellationToken ct, out SignatureTrustOutcome failure)
    {
        failure = SignatureTrustOutcome.Unavailable;
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows() || source.LocalPath is not { } selected || PathUtil.IsOnNetwork(selected))
        {
            failure = SignatureTrustOutcome.NotLocal;
            return null;
        }
        SafeFileHandle? exclusive = null;
        List<SafeFileHandle> guards = [];
        try
        {
            SignatureTrustAnswer originalId;
            try { originalId = Identity(source.HeldFile); }
            catch (Win32Exception error) when (error.NativeErrorCode is 1 or 50 or 87)
            {
                // FAT32, exFAT and UDF give no 128-bit file ID, so Windows' answer cannot be tied to this file (CAB-S-33).
                failure = SignatureTrustOutcome.NotLocal;
                return null;
            }
            string? originalToken = SourceChangeToken.FromHandle(source.HeldFile);
            if (originalToken is null)
            {
                // A volume that keeps no change evidence cannot show that the file stays the one Windows checked.
                failure = SignatureTrustOutcome.NotLocal;
                return null;
            }
            exclusive = ReOpenFile(source.HeldFile, NtFile.GenericRead, NtFile.ShareRead, 0);
            if (exclusive.IsInvalid)
            {
                failure = Marshal.GetLastPInvokeError() == 32 /* sharing violation */
                    ? SignatureTrustOutcome.FileChanged : SignatureTrustOutcome.Unavailable;
                return null;
            }
            if (GetFileType(exclusive) != 1 /* FILE_TYPE_DISK */) return null;
            if (Identity(exclusive) != originalId || !SourceChangeToken.Holds(SourceChangeToken.FromHandle(exclusive), originalToken))
            {
                failure = SignatureTrustOutcome.FileChanged;
                return null;
            }
            string canonical;
            try { canonical = FinalGuidPath(exclusive); }
            catch (Win32Exception)
            {
                // A file on a network file system has no volume GUID path: Windows refuses that form (ERROR_PATH_NOT_FOUND).
                // One reached through a link from a local-looking path is as remote as one named by a network path.
                if (!IsRemote(exclusive)) throw;
                failure = SignatureTrustOutcome.NotLocal;
                return null;
            }
            if (canonical.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            {
                failure = SignatureTrustOutcome.NotLocal;
                return null;
            }
            int brace = canonical.IndexOf('}', @"\\?\Volume{".Length);
            if (!canonical.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) || brace < 0 ||
                brace + 1 >= canonical.Length || canonical[brace + 1] != '\\') return null;
            string root = canonical[..(brace + 2)];
            // Removable, fixed, CD-ROM and RAM-disk volumes are local; what each file system keeps decides above.
            if (GetDriveTypeW(root) is not (2 or 3 or 5 or 6))
            {
                failure = SignatureTrustOutcome.NotLocal;
                return null;
            }
            string[] components = canonical[root.Length..].Split('\\');
            if (components.Length is < 1 or > MaxGuardComponents ||
                components.Any(part => part.Length == 0 || part is "." or ".." || part.Contains(':'))) return null;
            // The folders of the path, the volume's root included, share reading and writing but never deletion: their
            // names stay pinned (renaming or removing one needs delete access), while other programs can still create
            // entries in them and rename or move files into them. Opening a folder as the target of a rename asks for
            // write access, so read sharing alone would make every such rename fail while a check runs. The leaf
            // shares reading only.
            const uint folderSharing = NtFile.ShareRead | NtFile.ShareWrite;
            var parent = NtFile.OpenOrThrow(null, @"\??\" + root[4..], NtFile.Traverse | NtFile.ReadAttributes | NtFile.Synchronize,
                folderSharing, NtFile.Open, NtFile.DirectoryFile | NtFile.OpenReparsePoint, "Open trust volume");
            guards.Add(parent);
            if (NtFile.IsReparsePoint(NtFile.GetBasic(parent).FileAttributes)) return null;
            for (int i = 0; i < components.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                bool leaf = i == components.Length - 1;
                uint access = (leaf ? NtFile.GenericRead : NtFile.Traverse | NtFile.ReadAttributes) | NtFile.Synchronize;
                uint options = (leaf ? NtFile.NonDirectoryFile : NtFile.DirectoryFile) | NtFile.OpenReparsePoint;
                var next = NtFile.OpenOrThrow(parent, components[i], access, leaf ? NtFile.ShareRead : folderSharing, NtFile.Open, options,
                    "Guard trust path");
                guards.Add(next);
                if (NtFile.IsReparsePoint(NtFile.GetBasic(next).FileAttributes)) return null;
                parent = next;
            }
            if (Identity(parent) != originalId || !SourceChangeToken.Holds(SourceChangeToken.FromHandle(source.HeldFile), originalToken))
            {
                failure = SignatureTrustOutcome.FileChanged;
                return null;
            }
            var held = exclusive;
            exclusive = null;
            var heldGuards = guards;
            guards = [];
            failure = SignatureTrustOutcome.Checked;
            return new Lease(source, held, heldGuards, canonical, originalId, originalToken, _start, helperPath);
        }
        catch (OperationCanceledException) { throw; }
        catch (IOException error) when (error.HResult == unchecked((int)0x80070020))
        {
            // Another program holds a folder of the path, or the file, in a way that conflicts with read sharing:
            // a sharing conflict is FileChanged (§3.3, lease step 1), not an unavailable helper.
            failure = SignatureTrustOutcome.FileChanged;
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException)
        {
            return null;
        }
        finally
        {
            exclusive?.Dispose();
            for (int i = guards.Count - 1; i >= 0; i--) guards[i].Dispose();
        }
    }

    private sealed class Lease(FileContentSource source, SafeFileHandle held, List<SafeFileHandle> guards,
        string canonicalPath, SignatureTrustAnswer identity, string token, Func<string, string, ITrustHelper> start, string helperPath) : ICabTrustLease
    {
        public SignatureTrustResult Verify(ReadOnlyMemory<byte> signatureAreaSha256, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!SourceChangeToken.Holds(SourceChangeToken.FromHandle(source.HeldFile), token) ||
                    !SourceChangeToken.Holds(SourceChangeToken.FromHandle(held), token) || Identity(held) != identity)
                    return new(SignatureTrustOutcome.FileChanged, 0, null);
                if (!AreaHashMatches(held, signatureAreaSha256.Span, ct))
                    return new(SignatureTrustOutcome.FileChanged, 0, null);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return new(SignatureTrustOutcome.Unavailable, 0, null);
            }

            TimeSpan limit = TimeLimit(RandomAccess.GetLength(held));
            var clock = Stopwatch.StartNew();
            Task<ITrustHelper> starting = OwnThread(() => start(helperPath, ShellHostProtocol.TrustArgument));
            ITrustHelper helper;
            try { helper = starting.WaitAsync(limit, ct).GetAwaiter().GetResult(); }
            catch (TimeoutException)
            {
                _ = starting.ContinueWith(task => { if (task.IsCompletedSuccessfully) { task.Result.Kill(); task.Result.Dispose(); } },
                    TaskScheduler.Default);
                return new(SignatureTrustOutcome.TimedOut, 0, null);
            }
            catch (OperationCanceledException)
            {
                _ = starting.ContinueWith(task => { if (task.IsCompletedSuccessfully) { task.Result.Kill(); task.Result.Dispose(); } },
                    TaskScheduler.Default);
                throw;
            }
            catch (Exception error) when (error is IOException or Win32Exception or AggregateException or UnauthorizedAccessException)
            {
                return new(SignatureTrustOutcome.Unavailable, 0, null);
            }
            using (helper)
            {
                Task<SignatureTrustAnswer> conversation = OwnThread(() => Converse(helper, canonicalPath, limit - clock.Elapsed));
                SignatureTrustAnswer answer;
                try { answer = conversation.WaitAsync(Remaining(limit, clock), ct).GetAwaiter().GetResult(); }
                catch (TimeoutException)
                {
                    helper.Kill();
                    return new(SignatureTrustOutcome.TimedOut, 0, null);
                }
                catch (OperationCanceledException) { helper.Kill(); throw; }
                catch (Exception error) when (error is IOException or InvalidDataException or EndOfStreamException or
                    ObjectDisposedException or AggregateException)
                {
                    helper.Kill();
                    return new(SignatureTrustOutcome.Unavailable, 0, null);
                }
                if (answer.VolumeSerial != identity.VolumeSerial || answer.FileId != identity.FileId)
                    return new(SignatureTrustOutcome.FileChanged, 0, null);
                try
                {
                    if (!SourceChangeToken.Holds(SourceChangeToken.FromHandle(source.HeldFile), token) ||
                        !SourceChangeToken.Holds(SourceChangeToken.FromHandle(held), token))
                        return new(SignatureTrustOutcome.FileChanged, 0, null);
                }
                catch (IOException) { return new(SignatureTrustOutcome.Unavailable, 0, null); }
                return answer.NotACabinet
                    ? new(SignatureTrustOutcome.NotACabinet, 0, null)
                    : new(SignatureTrustOutcome.Checked, answer.Embedded, answer.Catalog);
            }
        }

        public void Dispose()
        {
            for (int i = guards.Count - 1; i >= 0; i--) guards[i].Dispose();
            held.Dispose();
        }
    }

    private static SignatureTrustAnswer Converse(ITrustHelper helper, string path, TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero) throw new EndOfStreamException();
        using var input = new BinaryWriter(helper.Input, System.Text.Encoding.UTF8, leaveOpen: true);
        using var output = new BinaryReader(helper.Output, System.Text.Encoding.UTF8, leaveOpen: true);
        if (ReadText(output, 5) != ShellHostProtocol.ReadyMessage) throw new InvalidDataException("No trust ready frame.");
        ShellHostProtocol.WriteRequest(input, ShellHostProtocol.TrustRequest, 1, path);
        string line = ReadText(output, 80);
        if (!SignatureTrustAnswer.TryParse(line, out var answer) || helper.Output.ReadByte() != -1 ||
            !helper.WaitForExit(remaining, out int exitCode) || exitCode != 0)
            throw new InvalidDataException("The trust helper did not finish a single valid answer.");
        return answer;
    }

    private static string ReadText(BinaryReader reader, int maxChars)
    {
        if (reader.ReadByte() != (byte)ShellHostProtocol.Status.Text) throw new InvalidDataException("Unexpected trust status.");
        int length = reader.ReadInt32();
        if (length < 0 || length > maxChars) throw new InvalidDataException("Overlong trust text.");
        var chars = new char[length];
        for (int i = 0; i < length; i++) chars[i] = (char)reader.ReadUInt16();
        return new string(chars);
    }

    private static TimeSpan Remaining(TimeSpan limit, Stopwatch clock) => limit - clock.Elapsed is var left && left > TimeSpan.Zero
        ? left : TimeSpan.FromMilliseconds(1);

    private static bool AreaHashMatches(SafeFileHandle held, ReadOnlySpan<byte> expected, CancellationToken ct)
    {
        long length = RandomAccess.GetLength(held);
        var source = new HeldCabSource(held, length);
        var header = CabHeader.Read(source, 0, length, ct);
        var area = CabSignatureLocator.Find(header, length, out bool broken);
        if (broken) return false;
        if (area is null) return expected.IsEmpty;
        if (expected.Length != 32) return false;
        byte[] blob = new byte[area.Length];
        source.ReadExactly(area.Offset, blob);
        return SHA256.HashData(blob).AsSpan().SequenceEqual(expected);
    }

    private sealed class HeldCabSource(SafeFileHandle file, long length) : ICabSource
    {
        public long Length { get; } = length;
        public void ReadExactly(long offset, Span<byte> buffer)
        {
            while (!buffer.IsEmpty)
            {
                int count = RandomAccess.Read(file, buffer, offset);
                if (count <= 0) throw new EndOfStreamException();
                offset += count;
                buffer = buffer[count..];
            }
        }
    }

    private static SignatureTrustAnswer Identity(SafeFileHandle file)
    {
        byte* data = stackalloc byte[24];
        if (!GetFileInformationByHandleEx(file, 18 /* FileIdInfo */, data, 24))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        return new(false, 0, null, BinaryPrimitives.ReadUInt64LittleEndian(new ReadOnlySpan<byte>(data, 8)),
            BinaryPrimitives.ReadUInt128LittleEndian(new ReadOnlySpan<byte>(data + 8, 16)));
    }

    private static string FinalGuidPath(SafeFileHandle file) => FinalPath(file, 1 /* VOLUME_NAME_GUID | FILE_NAME_NORMALIZED */);

    /// <summary>Whether the file is on a network file system: its NT path lies below the multiple UNC provider.</summary>
    private static bool IsRemote(SafeFileHandle file) =>
        FinalPath(file, 2 /* VOLUME_NAME_NT */).StartsWith(@"\Device\Mup\", StringComparison.OrdinalIgnoreCase);

    private static string FinalPath(SafeFileHandle file, uint flags)
    {
        char* chars = stackalloc char[32768];
        uint length = GetFinalPathNameByHandleW(file, chars, 32768, flags);
        if (length == 0 || length >= 32768) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return new string(chars, 0, (int)length);
    }

    private sealed class NativeTrustHelper : ITrustHelper
    {
        private readonly RestrictedProcess process;
        private readonly GuardedProcessExit exit;
        public NativeTrustHelper(RestrictedProcess process)
        {
            this.process = process;
            exit = new(() => process.HasExited, () => process.ExitCode, process.Dispose);
        }
        public Stream Input => process.Input;
        public Stream Output => process.Output;
        public void Kill() => process.Kill();
        public bool WaitForExit(TimeSpan remaining, out int exitCode) => exit.WaitForExit(remaining, out exitCode);
        public void Dispose() => exit.Dispose();
    }

    [LibraryImport("kernel32.dll", EntryPoint = "ReOpenFile", SetLastError = true)]
    private static partial SafeFileHandle ReOpenFile(SafeFileHandle file, uint access, uint share, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint GetFileType(SafeFileHandle file);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, byte* info, uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static partial uint GetFinalPathNameByHandleW(SafeFileHandle file, char* path, uint size, uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDriveTypeW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetDriveTypeW(string root);
}
