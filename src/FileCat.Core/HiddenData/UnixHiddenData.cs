using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.HiddenData;

/// <summary>
/// Extended attributes on Linux (every namespace this user may read) and macOS (with the resource fork), through libc,
/// never following a link (D-55).
/// </summary>
public sealed partial class UnixHiddenData : IHiddenData, IHiddenValueOutput, IHiddenValueDeletion
{
    private const int MacNoFollow = 0x0001;
    [Technical]
    private const string ResourceForkName = "com.apple.ResourceFork";
    private const int MaxValue = 16 << 20;

    public bool IsSupported => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
    bool IHiddenValueOutput.SupportsValueReports => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    public IReadOnlyList<HiddenItem> List(string path)
    {
        nint size = ListNames(path, null, 0);
        if (size < 0) throw Error(path);
        if (size == 0) return [];
        var buffer = new byte[size];
        size = ListNames(path, buffer, size);
        if (size < 0) throw Error(path);
        var items = new List<HiddenItem>();
        foreach (string name in Encoding.UTF8.GetString(buffer, 0, (int)size).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            nint length = GetValue(path, name, null, 0);
            var kind = OperatingSystem.IsMacOS() && name == ResourceForkName ? HiddenKind.ResourceFork : HiddenKind.Attribute;
            items.Add(new HiddenItem(name, kind, length));
        }
        return items;
    }

    public byte[] Read(string path, HiddenItem item, int max)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(max);
        if (OperatingSystem.IsMacOS()) return ReadMacDirectoryValue(path, item, max, null, null);
        return ReadBoundAttribute(path, item, max);
    }

    public Stream Open(string path, HiddenItem item)
    {
        return new MemoryStream(Read(path, item, MaxValue), writable: false);
    }

    void IHiddenValueOutput.RequireClearSource(string path)
    {
        if (OperatingSystem.IsMacOS())
        {
            _ = MacMaterializationPolicy.Run(default, () =>
            {
                using var directory = OpenMacActionDirectory(path, default);
                return new object();
            }, (failure, reason) => throw Fault.New<IOException>(reason));
            return;
        }
        if (!OperatingSystem.IsLinux()) throw Fault.New<NotSupportedException>(HiddenDataMsg.BoundSupplementaryValueAdapterUnavailableThisText);
        using var file = OpenInventoryFile(path, default);
    }

    Stream IHiddenValueOutput.OpenClearValue(string path, HiddenItem item, OutputEfsObservation observation, FileIdentity? reviewed)
    {
        if (OperatingSystem.IsMacOS())
            return new MemoryStream(ReadMacDirectoryValue(path, item, MaxValue, observation, reviewed), writable: false);
        using var file = OpenActionFile(path, item);
        if (reviewed is { } expected && UnixFiles.Stat(file)?.Identity != expected)
            throw Fault.New<IOException>(HiddenDataMsg.SupplementaryValueBelongsToDifferentFileText);
        observation.ObserveOpenedLinux(file);
        byte[] value = ReadAttribute(file, path, item, MaxValue);
        observation.ObserveOpenedLinux(file);
        return new MemoryStream(value, writable: false);
    }

    public void Delete(string path, HiddenItem item) => DeleteCore(path, item, null, default);

    void IHiddenValueDeletion.DeleteReviewedValue(string path, HiddenItem item, FileIdentity reviewed, CancellationToken ct) =>
        DeleteCore(path, item, reviewed, ct);

    private static void DeleteCore(string path, HiddenItem item, FileIdentity? reviewed, CancellationToken ct)
    {
        if (OperatingSystem.IsMacOS())
        {
            DeleteMacDirectoryValue(path, item, reviewed, ct);
            return;
        }
        using var file = OpenActionFile(path, item, ct);
        if (reviewed is { } expected && UnixFiles.Stat(file)?.Identity != expected)
            throw Fault.New<IOException>(HiddenDataMsg.SupplementaryValueBelongsToDifferentFileText);
        var inventory = CollectInventory(path, (buffer, size) => LinuxFdList(file, buffer, size), name => LinuxFdGet(file, name, null, 0), ct);
        if (inventory.State != HiddenInventoryState.Complete) throw Fault.New<IOException>(HiddenDataMsg.AttributeCategoryNotResolvedText);
        var current = inventory.Items.SingleOrDefault(i => i.Kind == item.Kind && i.Name == item.Name)
            ?? throw Fault.New<FileNotFoundException>(HiddenDataMsg.ExactAttributeMissingRefreshRequiredText);
        if (HiddenMetadataRoles.DeleteRefusal(current) is { } reason) throw Fault.New<NotSupportedException>(reason);
        ct.ThrowIfCancellationRequested();
        if (LinuxFdRemove(file, current.Name) != 0) throw Error(path);
    }

    private static SafeFileHandle OpenActionFile(string path, HiddenItem item, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsLinux()) throw Fault.New<NotSupportedException>(HiddenDataMsg.HeldObjectAttributeValueActionAdapterText);
        if (item.Kind != HiddenKind.Attribute || item.Name.Length == 0 || item.Name.Contains('\0') ||
            !new UTF8Encoding(false, true).GetString(new UTF8Encoding(false, true).GetBytes(item.Name)).Equals(item.Name, StringComparison.Ordinal))
            throw Fault.New<NotSupportedException>(HiddenDataMsg.AttributeCategoryNativeNameInvalidRefreshText);
        return OpenInventoryFile(path, ct);
    }

    private static byte[] ReadBoundAttribute(string path, HiddenItem item, int max)
    {
        using var file = OpenActionFile(path, item);
        return ReadAttribute(file, path, item, max);
    }

    private static byte[] ReadAttribute(SafeFileHandle file, string path, HiddenItem item, int max)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            nint size = LinuxFdGet(file, item.Name, null, 0);
            if (size < 0) throw Error(path);
            if (size > MaxValue) throw Fault.New<NotSupportedException>(HiddenDataMsg.AttributeExceedsSizeExplicitValueAcquisitionText(16L << 20));
            if (max == 0) return [];
            byte[] value = new byte[(int)size];
            try
            {
                nint got = LinuxFdGet(file, item.Name, value, value.Length);
                if (got < 0 && Marshal.GetLastPInvokeError() == 34 && attempt < 2) continue;
                if (got < 0) throw Error(path);
                if (got > value.Length) throw Fault.New<IOException>(HiddenDataMsg.AttributeQueryReturnedInvalidLengthText);
                return value.AsSpan(0, (int)Math.Min(got, max)).ToArray();
            }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(value); }
        }
        throw Fault.New<IOException>(HiddenDataMsg.AttributeKeptGrowingBeyondTwoRetriesText);
    }

    private static nint ListNames(string path, byte[]? buffer, nint size) =>
        OperatingSystem.IsMacOS() ? MacList(path, buffer, size, MacNoFollow) : LinuxList(path, buffer, size);

    private static nint GetValue(string path, string name, byte[]? buffer, nint size) =>
        OperatingSystem.IsMacOS() ? MacGet(path, name, buffer, size, 0, MacNoFollow) : LinuxGet(path, name, buffer, size);

    private static Exception Error(string path)
    {
        int errno = Marshal.GetLastPInvokeError();
        string message = Marshal.GetPInvokeErrorMessage(errno);
        // l10n: technical (the system's own message)
        return errno switch
        {
            1 or 13 => new UnauthorizedAccessException($"{path}: {message}"),
            2 => new FileNotFoundException(message, path),
            _ => new IOException($"{path}: {message}", errno),
        };
    }

    [LibraryImport("libc", EntryPoint = "llistxattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint LinuxList(string path, byte[]? list, nint size);

    [LibraryImport("libc", EntryPoint = "lgetxattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint LinuxGet(string path, string name, byte[]? value, nint size);

    [LibraryImport("libc", EntryPoint = "lremovexattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int LinuxRemove(string path, string name);

    [LibraryImport("libc", EntryPoint = "fremovexattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int LinuxFdRemove(Microsoft.Win32.SafeHandles.SafeFileHandle file, string name);

    [LibraryImport("libc", EntryPoint = "listxattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint MacList(string path, byte[]? list, nint size, int options);

    [LibraryImport("libc", EntryPoint = "getxattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint MacGet(string path, string name, byte[]? value, nint size, uint position, int options);

    [LibraryImport("libc", EntryPoint = "removexattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int MacRemove(string path, string name, int options);
}
