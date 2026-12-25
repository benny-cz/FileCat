using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.HiddenData;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

public sealed unsafe partial class WindowsHiddenData
{
    private static void RefuseManagedObject(SafeFileHandle file)
    {
        uint attributes = NtFile.GetBasic(file).FileAttributes;
        if ((attributes & (uint)(FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0 || (attributes & 0x400000) != 0)
            throw Fault.New<NotSupportedException>(WindowsMsg.SupplementaryValuesActionsNotQualifiedThisText);
        var backing = WindowsStorageBacking.Query(file);
        if (backing.External != false) throw Fault.New<NotSupportedException>(backing.External == true
            ? WindowsMsg.SupplementaryActionsManagedByFilesystemText
            : Fmt.Sentences(WindowsMsg.SupplementaryActionBackingUnknownText, backing.Reason));
    }

    private static SafeFileHandle OpenExactStream(string path, HiddenItem requested, uint access, bool deleting = false,
        FileIdentity? reviewed = null, CancellationToken ct = default)
    {
        if (requested.Name.Length == 0 || requested.Name.Length > 32760 || requested.Name.IndexOfAny(['\0', ':', '/', '\\']) >= 0)
            throw Fault.Attach(new ArgumentException(WindowsMsg.InvalidNativeStreamName, nameof(requested)), WindowsMsg.InvalidNativeStreamNameText);
        using var root = OpenForEas(path, 0x80 | 0x100000);
        ct.ThrowIfCancellationRequested();
        RefuseManagedObject(root);
        RequireReviewedValue(root, reviewed);
        var inventory = ReadStreamInventory(root, ct);
        if (inventory.State != HiddenInventoryState.Complete) throw Fault.New<IOException>(WindowsMsg.StreamCategoryCouldNotCompletelyResolvedText);
        var current = inventory.Items.SingleOrDefault(i => i.Name == requested.Name) ?? throw Fault.New<FileNotFoundException>(WindowsMsg.ExactStreamMissingRefreshRequiredText);
        if (deleting && HiddenMetadataRoles.DeleteRefusal(current) is { } reason) throw Fault.New<NotSupportedException>(reason);
        // Relative ADS acquisition uses the held file object, not a second traversal of its mutable pathname.
        ct.ThrowIfCancellationRequested();
        int status = NtFile.TryOpen(root, ":" + current.Name + ":$DATA", access | NtFile.ReadAttributes | NtFile.Synchronize,
            NtFile.ShareAll, NtFile.Open, NtFile.OpenReparsePoint, out var opened, caseSensitive: true);
        if (status < 0) { opened.Dispose(); throw NtFile.Error(status, WindowsMsg.OpenHeldObjectsExactStreamText); }
        try
        {
            if (ProtectedHexFile.Identity(opened) != ProtectedHexFile.Identity(root)) throw Fault.New<IOException>(WindowsMsg.StreamDidNotBindToHeldText);
            RefuseManagedObject(opened);
            return opened;
        }
        catch { opened.Dispose(); throw; }
    }

    private static byte[] EaName(string name)
    {
        if (name.Length is < 1 or > 255 || name.Any(c => c == 0 || c > 255))
            throw Fault.Attach(new ArgumentException(WindowsMsg.EaNameCannotRoundTripTo, nameof(name)), WindowsMsg.EaNameCannotRoundTripToText);
        return Encoding.Latin1.GetBytes(name);
    }

    private static byte[] ReadExactEa(string path, HiddenItem item, int max, OutputEfsObservation? observation = null, FileIdentity? reviewed = null)
    {
        byte[] name = EaName(item.Name);
        using var file = OpenForEas(path, FileReadEa | 0x80 | 0x100000);
        RefuseManagedObject(file);
        RequireReviewedValue(file, reviewed);
        if (observation is not null)
        {
            observation.ObserveOpened(file);
            IHiddenValueOutput.RequireClear(observation);
        }
        byte[] filter = new byte[6 + name.Length];
        filter[4] = (byte)name.Length;
        name.CopyTo(filter, 5);
        byte[] buffer = new byte[128 * 1024];
        try
        {
            int status; IoStatusBlock io;
            fixed (byte* output = buffer)
            fixed (byte* wanted = filter) status = NtQueryEaFile(file, out io, output, (uint)buffer.Length, 1, wanted, (uint)filter.Length, null, 1);
            if (observation is not null)
            {
                if (reviewed is not null) observation.ObserveOpened(file);
                else observation.Observe(file);
                IHiddenValueOutput.RequireClear(observation);
            }
            if (status < 0) throw Error(RtlNtStatusToDosError(status), path);
            long got = io.Information;
            if (got < 9 || got > buffer.Length) throw Fault.New<IOException>(WindowsMsg.EaValueQueryReturnedInvalidLengthText);
            var parsed = ParseEaInventory(buffer.AsSpan(0, (int)got));
            if (parsed.State != HiddenInventoryState.Complete || parsed.Items.Length != 1 || parsed.Items[0].Name != item.Name)
                throw Fault.New<IOException>(WindowsMsg.EaChangedCouldNotResolvedExactlyText);
            int start = 9 + buffer[5], length = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(6));
            return buffer.AsSpan(start, Math.Min(length, max)).ToArray();
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInventoryInfo(SafeFileHandle file, int infoClass, void* buffer, uint size);
}
