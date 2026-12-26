using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

internal sealed unsafe partial class WindowsStorageTransforms
{
    private static NativePath Walk(string path, bool reviewLeaf, CancellationToken ct)
    {
        if (!StoragePaths.IsOrdinaryLocalPath(path)) throw Refuse("path-grammar", Windows2Msg.StorageChangesRequireOrdinaryLocalUnnamedText);
        string raw = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
        int prefix = raw.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase) ? 45 : 3;
        string root = @"\??\" + raw[..prefix];
        string[] names = raw[prefix..].TrimEnd('\\').Length == 0 ? [] : raw[prefix..].TrimEnd('\\').Split('\\');
        if (names.Length + 1 > 64) throw Refuse("depth-limit", Windows2Msg.StoragePathExceeds64LevelAncestorText);
        if (reviewLeaf && names.Length == 0) throw Refuse("volume-root", Windows2Msg.VolumeRootCannotStorageChangeTargetText);
        var nodes = new List<Node>(names.Length + 1);
        try
        {
            var first = Open(null, root, directory: true, pin: false, ct);
            VolumeFacts volume;
            try { volume = Volume(first.File, ct); nodes.Add(new(first, Facts(first.File, volume.Binding, ct))); }
            catch { first.Dispose(); throw; }
            for (int i = 0; i < names.Length; i++)
            {
                var parent = nodes[^1];
                if (!parent.Facts.IsDirectory || (parent.Facts.Attributes & (uint)FileAttributes.ReparsePoint) != 0 || ManagedAttributes(parent.Facts.Attributes))
                    throw Refuse("ancestor-excluded", Windows2Msg.PathAncestorReparseBackedCloudManagedText);
                bool last = i == names.Length - 1;
                var child = Open(parent.Handle.File, names[i], directory: !last, pin: last && reviewLeaf, ct);
                try
                {
                    var currentParent = Facts(parent.Handle.File, volume.Binding, ct);
                    if (currentParent.Identity != parent.Facts.Identity || currentParent.CaseFlags != parent.Facts.CaseFlags || currentParent.DeletePending ||
                        (currentParent.Attributes & (uint)FileAttributes.ReparsePoint) != 0 || ManagedAttributes(currentParent.Attributes))
                        throw Changed("ancestor-changed", Windows2Msg.PathAncestorChangedDuringBindingInspectText);
                    nodes.Add(new(child, Facts(child.File, volume.Binding, ct)));
                }
                catch { child.Dispose(); throw; }
            }
            return new(nodes, volume);
        }
        catch { for (int i = nodes.Count - 1; i >= 0; i--) nodes[i].Handle.Dispose(); throw; }
    }

    private static Held Open(SafeFileHandle? parent, string name, bool directory, bool pin, CancellationToken ct)
    {
        if (parent is not null && !StoragePaths.IsChildName(name)) throw Refuse("child-grammar", Windows2Msg.RelativeStorageOpenMustNameOneText);
        ct.ThrowIfCancellationRequested();
        IDisposable? charge = pin ? null : StorageNativeAllowance.RequireCurrent().ClaimTraversal();
        SafeFileHandle? file = null;
        try
        {
            int status = NtFile.TryOpen(parent, name, NtFile.ReadAttributes | NtFile.Synchronize,
                pin ? NtFile.ShareAll : NtFile.ShareRead | NtFile.ShareWrite, NtFile.Open,
                NtFile.OpenReparsePoint | (directory ? NtFile.DirectoryFile : 0), out file, caseSensitive: parent is not null);
            if (status < 0)
            {
                var error = NtFile.Error(status, Windows2Msg.OpenExactStorageEntryText);
                var kind = error is UnauthorizedAccessException ? StorageReasonKind.PermissionOrPolicy : error is FileNotFoundException
                    ? StorageReasonKind.IdentityChanged : (error.HResult & 0xFFFF) is 32 or 33 ? StorageReasonKind.TransientFailure : StorageReasonKind.Unknown;
                throw new StorageInspectionException(Problem(kind, "open-status-" + ((uint)status).ToString("X8"), ErrorText.ForPeople(error)), error);
            }
            ct.ThrowIfCancellationRequested();
            return new(file, charge);
        }
        catch { file?.Dispose(); charge?.Dispose(); throw; }
    }

    private static NodeFacts Facts(SafeFileHandle file, string binding, CancellationToken ct)
    {
        Span<byte> basic = stackalloc byte[40], standard = stackalloc byte[24], id = stackalloc byte[24];
        Query(file, 0, basic, ct); Query(file, 1, standard, ct); Query(file, 18, id, ct);
        if (ActualVolumeBinding(file, rootOnly: false, ct) != binding)
            throw Changed("volume-changed", Windows2Msg.HeldObjectDifferentVolumeFromItsText);
        uint attributes = BinaryPrimitives.ReadUInt32LittleEndian(basic[32..]);
        bool folder = standard[21] != 0;
        if (folder != ((attributes & (uint)FileAttributes.Directory) != 0)) throw Changed("kind-inconsistent", Windows2Msg.NativeEntryKindChangedDuringInspectionText);
        uint caseFlags = 0;
        if (folder && (attributes & (uint)FileAttributes.ReparsePoint) == 0 && !ManagedAttributes(attributes))
        {
            Span<byte> mode = stackalloc byte[4]; Query(file, 23 /* FileCaseSensitiveInfo */, mode, ct);
            caseFlags = BinaryPrimitives.ReadUInt32LittleEndian(mode);
            if ((caseFlags & ~1u) != 0) throw Refuse("case-mode-unknown", Windows2Msg.DirectoryCaseModeOutsideQualifiedBindingText);
        }
        return new(new(BinaryPrimitives.ReadUInt64LittleEndian(id), Convert.ToHexString(id[8..])) { VolumeBinding = binding },
            attributes, BinaryPrimitives.ReadUInt32LittleEndian(standard[16..]), BinaryPrimitives.ReadInt64LittleEndian(standard[8..]), folder, standard[20] != 0, caseFlags);
    }

    private static void Query(SafeFileHandle file, int infoClass, Span<byte> output, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); output.Clear();
        fixed (byte* bytes = output)
            if (!GetInfo(file, infoClass, bytes, (uint)output.Length)) throw NativeFailure(Marshal.GetLastPInvokeError(), Windows2Msg.ReadHeldStorageMetadataText);
        ct.ThrowIfCancellationRequested();
    }

    private static VolumeFacts Volume(SafeFileHandle file, CancellationToken ct)
    {
        const uint remoteDevice = 0x10;
        Span<byte> device = stackalloc byte[8], size = stackalloc byte[24];
        QueryVolume(file, 4 /* FileFsDeviceInformation */, device, ct);
        uint characteristics = BinaryPrimitives.ReadUInt32LittleEndian(device[4..]);
        if ((characteristics & remoteDevice) != 0)
            throw Refuse("remote-volume", Windows2Msg.FileCatChangesCompressionEfsProtectionOnlyText);
        QueryVolume(file, 3 /* FileFsSizeInformation */, size, ct);
        ulong unit = (ulong)BinaryPrimitives.ReadUInt32LittleEndian(size[16..]) * BinaryPrimitives.ReadUInt32LittleEndian(size[20..]);
        char* fs = stackalloc char[64];
        ct.ThrowIfCancellationRequested();
        if (!GetVolume(file, null, 0, out _, out _, out uint flags, fs, 64)) throw NativeFailure(Marshal.GetLastPInvokeError(), Windows2Msg.ReadActualStorageVolumeText);
        ct.ThrowIfCancellationRequested();
        if (!new string(fs).Equals("NTFS", StringComparison.OrdinalIgnoreCase)) throw Refuse("filesystem", Windows2Msg.ThisChangeRequiresLocalNtfsVolumeText);
        string binding = ActualVolumeBinding(file, rootOnly: true, ct);
        ct.ThrowIfCancellationRequested();
        if (AttachmentProblem(WindowsStorageDevice.Describe(binding)) is { } attachment) throw new StorageInspectionException(attachment);
        ct.ThrowIfCancellationRequested();
        return new(binding, flags, unit);
    }

    /// <summary>
    /// Drives connected by USB, FireWire or a card reader, and removable NTFS media, take storage changes as fixed drives
    /// do, as they take every other file operation (owner's report, 18 December 2026: compressing a folder on an external
    /// USB drive was refused). Each change records its intent before the native call, and a volume that disappears is
    /// handled as in the device-loss cases qualified with detached virtual disks, before, during and after the call. Only
    /// a drive whose attachment cannot be established stays refused.
    /// </summary>
    internal static StorageProblem? AttachmentProblem(WindowsStorageDevice.Description device) => device.Attachment switch
    {
        WindowsStorageDevice.Attachment.Fixed or WindowsStorageDevice.Attachment.HotPlug => null,
        _ => Problem(StorageReasonKind.Unknown, "device-attachment-unknown",
            Windows2Msg.DrivesConnectionTypeCouldNotEstablishedText),
    };

    internal static string ActualVolumeBinding(SafeFileHandle file, bool rootOnly, CancellationToken ct)
    {
        var binding = ActualVolumeBinding(file, ct);
        if (rootOnly && !binding.WholeVolume)
            throw Refuse("volume-binding", Windows2Msg.DriveAliasItsActualVolumeRootText);
        return binding.Identity;
    }

    internal static (string Identity, bool WholeVolume) ActualVolumeBinding(SafeHandle file, CancellationToken ct)
    {
        Span<char> buffer = stackalloc char[256];
        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested(); uint chars;
            fixed (char* text = buffer) chars = FinalPath(file, text, (uint)buffer.Length, 9 /* VOLUME_NAME_GUID | FILE_NAME_OPENED */);
            ct.ThrowIfCancellationRequested();
            if (chars == 0) throw NativeFailure(Marshal.GetLastPInvokeError(), Windows2Msg.BindHeldObjectsActualVolumeText);
            if (chars >= buffer.Length)
            {
                if (chars >= 32768 || attempt >= 2) throw Refuse("volume-binding-length", Windows2Msg.HeldObjectsVolumeBindingExceededBoundedText);
                buffer = new char[chars + 1]; continue;
            }
            var name = buffer[..(int)chars];
            if (name.Length < 49 || !name.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) || name[48] != '\\' ||
                !Guid.TryParse(name.Slice(10, 38), out var guid))
            throw Refuse("volume-binding", Windows2Msg.DriveAliasItsActualVolumeRootText);
            return (guid.ToString("D"), name.Length == 49);
        }
    }

    private static void QueryVolume(SafeFileHandle file, int infoClass, Span<byte> output, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); output.Clear(); IoStatus io;
        fixed (byte* bytes = output)
        {
            int status = NtQueryVolumeInformationFile(file, &io, bytes, (uint)output.Length, infoClass);
            if (status < 0) throw new StorageInspectionException(Problem(StorageReasonKind.Unknown, "volume-query-" + ((uint)status).ToString("X8"), ErrorText.ForPeople(NtFile.Error(status, Windows2Msg.ReadHeldObjectsVolumeText))));
        }
        if ((nuint)io.Information != (nuint)output.Length) throw Refuse("volume-query-length", Windows2Msg.NativeVolumeQueryReturnedIncompleteMetadataText);
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>Strict membership for a held object without a held no-follow ancestor walk: only an explicit answer admits it.</summary>
    internal static StorageProblem? SyncRootProblem(SafeFileHandle file, CancellationToken ct) =>
        SyncRootProblem(WindowsStorageCloudQuery.Query(file, ct), volumeBinding: null, registeredRootVolumes: null, ct);

    /// <summary>Membership for an object reached by the held no-follow walk or held traversal (see the overload below).</summary>
    internal static StorageProblem? SyncRootProblemAfterHeldWalk(SafeFileHandle file, string volumeBinding, CancellationToken ct) =>
        SyncRootProblem(WindowsStorageCloudQuery.Query(file, ct), volumeBinding, WindowsStorageSyncRoots.RegisteredRootVolumes, ct);

    /// <summary>
    /// Membership of the held object. Only the Cloud Files filter can answer for the object itself. When no filter
    /// instance answers on its volume (ERROR_INVALID_FUNCTION) and the caller supplies the held volume binding, every
    /// component from the volume root to the object was held without following reparse points and refused when it was
    /// reparse-backed or carried cloud attributes, and every sync root's own directory is a Cloud Files reparse point.
    /// The object is then admitted only when no registered sync root of any account is on the same volume. Without a
    /// binding (no held walk) the unanswered query keeps refusing.
    /// </summary>
    internal static StorageProblem? SyncRootProblem(int result, string? volumeBinding, Func<IReadOnlySet<string>?>? registeredRootVolumes,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (result == 0) return Problem(StorageReasonKind.FileCatBoundary, "cloud-sync-root", Windows2Msg.ThisItemInsideRegisteredCloudSyncText);
        if (result == unchecked((int)0x80070186) /* ERROR_CLOUD_FILE_NOT_UNDER_SYNC_ROOT (390) */) return null;
        if (result != unchecked((int)0x80070001) /* ERROR_INVALID_FUNCTION: no filter instance answered */ ||
            volumeBinding is null || registeredRootVolumes is null)
            return Problem(StorageReasonKind.Unknown, "cloud-query-" + ((uint)result).ToString("X8"), Windows2Msg.CloudSyncRootMembershipCouldNotText);
        var volumes = registeredRootVolumes();
        ct.ThrowIfCancellationRequested();
        if (volumes is null)
            return Problem(StorageReasonKind.Unknown, "cloud-registrations-unknown", Windows2Msg.WindowsCloudFilesDidNotAnswerText);
        return volumes.Contains(volumeBinding)
            ? Problem(StorageReasonKind.Unknown, "cloud-sync-root-volume", Windows2Msg.CloudSyncRootRegisteredThisDriveText)
            : null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct IoStatus { public nint Status, Information; }
    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetInfo(SafeFileHandle file, int infoClass, void* output, uint length);
    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationByHandleW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetVolume(SafeFileHandle file, char* label, uint labelChars, out uint serial, out uint maxComponent, out uint flags, char* fs, uint fsChars);
    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static partial uint FinalPath(SafeHandle file, char* text, uint chars, uint flags);
    [LibraryImport("ntdll.dll")] private static partial int NtQueryVolumeInformationFile(SafeFileHandle file, IoStatus* io, void* output, uint length, int infoClass);
}
