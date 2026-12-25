using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.HiddenData;

public sealed partial class UnixHiddenData
{
    private const int LinuxGetXattrAtNumber = 464, LinuxListXattrAtNumber = 465; // Linux x64 syscall table
    private const int LinuxNoSys = 38;
    private const int MacDirectoryFlags = 0x00100000 | 0x00008000 | 0x00000100 | 0x01000000; // O_DIRECTORY | O_EVTONLY | O_NOFOLLOW | O_CLOEXEC
    private const int MacShowCompression = 0x0020;

    /// <summary>
    /// Why macOS attribute values are read, copied and deleted only for folders (I651). Each action uses an object FileCat
    /// holds open. O_DIRECTORY makes that open fail before acquiring anything but a folder; Darwin has no such open for a
    /// file (no O_PATH, no regular-file-only flag), so an open of a file's name could open a FIFO or device swapped in at
    /// it, and that open acts on its own (an untyped event-only open of a FIFO acted as its reader, 20 November 2026).
    /// The path calls that list names and sizes hold nothing, so a value they returned could belong to another object.
    /// </summary>
    internal static LocalizedText MacValueRefusal => HiddenDataMsg.MacValueRefusalText;
    /// <summary>The refusal's first sentence: what a refused read says where one line is shown, such as a file record's table.</summary>
    internal static LocalizedText MacValueRefusalReason => HiddenDataMsg.MacValueRefusalReasonText;
    internal static LocalizedText MacValueRefusalSummary => HiddenDataMsg.MacValueRefusalSummaryText;

    private static readonly Lazy<bool> LinuxHasXattrAt = new(() =>
    {
        // Ask the kernel about an invalid descriptor before inspecting any object. A provider's own error must not
        // send an inventory through the legacy data-descriptor route.
        _ = LinuxListXattrAt(LinuxListXattrAtNumber, -1, string.Empty, 0x1000 /* AT_EMPTY_PATH */, null, 0);
        return Marshal.GetLastPInvokeError() != LinuxNoSys;
    });

    public HiddenInventory ReadInventory(string path, HiddenInventoryRequest request, CancellationToken ct)
    {
        PathUtil.RefuseAmbiguousUnixName(path);
        ct.ThrowIfCancellationRequested();
        if (!IsSupported) return HiddenInventory.Unavailable(path, HiddenInventoryState.Unsupported, HiddenDataMsg.ExtendedAttributesUnsupportedText);
        if (OperatingSystem.IsMacOS()) return MacMaterializationPolicy.Run(ct, () => MacInventory(path, request, ct),
            (failure, reason) => MacInventoryUnavailable(path, failure, reason));
        using var pin = PinInventoryFile(path, ct, out var stat);
        using var directory = OpenInventoryDescriptorDirectory(path, ct);
        var (result, source) = CollectLinuxInventory(path, pin, directory, stat, ct);
        return new(path, DateTimeOffset.UtcNow, result.Items,
            [new(HiddenKind.Attribute, result.State, result.Items.Length, HiddenDataMsg.ScopeHeldInodeText, result.Reason)], source)
        { Identity = stat.Identity, BoundToObject = true, Notice = HiddenDataMsg.NoAttributeValuesReadText };
    }

    private static (InventoryNames Names, LocalizedText Source) CollectLinuxInventory(string path, SafeFileHandle pin, SafeFileHandle directory,
        UnixStat original, CancellationToken ct)
    {
        string entry = pin.DangerousGetHandle().ToInt32().ToString(CultureInfo.InvariantCulture);
        if (RuntimeInformation.ProcessArchitecture == Architecture.X64 && LinuxHasXattrAt.Value)
        {
            // Resolve only the live pin's procfs magic link, relative to the checked directory. Path-based xattr
            // syscalls query the inode without opening its data fork. An empty path on O_PATH returns EBADF on older kernels.
            int fd = directory.DangerousGetHandle().ToInt32();
            var inventory = CollectInventory(path,
                (buffer, size) => LinuxListXattrAt(LinuxListXattrAtNumber, fd, entry, 0, buffer, size),
                name => LinuxGetXattrAtSize(directory, entry, name), ct);
            return (inventory, HiddenDataMsg.SourceHeldInodeAtText);
        }

        using var file = ReopenInventoryFile(path, directory, entry, original, ct);
        return (CollectInventory(path, (buffer, size) => LinuxFdList(file, buffer, size), name => LinuxFdGet(file, name, null, 0), ct),
            HiddenDataMsg.SourceHeldInodeText);
    }

    private static SafeFileHandle OpenInventoryFile(string path, CancellationToken ct)
    {
        using var pin = PinInventoryFile(path, ct, out var original);
        using var directory = OpenInventoryDescriptorDirectory(path, ct);
        string entry = pin.DangerousGetHandle().ToInt32().ToString(CultureInfo.InvariantCulture);
        return ReopenInventoryFile(path, directory, entry, original, ct);
    }

    private static SafeFileHandle PinInventoryFile(string path, CancellationToken ct, out UnixStat original)
    {
        ct.ThrowIfCancellationRequested();
        int fd = InventoryOpen(path, 0x200000 | LinuxOpenFlags.CloseOnExec | LinuxOpenFlags.Current.NoFollow); // O_PATH | O_CLOEXEC | O_NOFOLLOW
        if (fd < 0) throw Error(path);
        var pin = new SafeFileHandle(fd, ownsHandle: true);
        try
        {
            ct.ThrowIfCancellationRequested();
            original = UnixFiles.Stat(pin) ?? throw Fault.New<IOException>(HiddenDataMsg.PinnedInodeMetadataUnavailableText);
            ct.ThrowIfCancellationRequested();
            if (!original.IsRegular && !original.IsDirectory)
                throw Fault.New<NotSupportedException>(HiddenDataMsg.SupplementaryDataUnavailableThisObjectKindText);
            return pin;
        }
        catch { pin.Dispose(); throw; }
    }

    private static SafeFileHandle OpenInventoryDescriptorDirectory(string path, CancellationToken ct)
    {
        var (directory, error) = LinuxPinnedDescriptors.OpenDirectory(ct);
        return directory ?? throw InventoryError(path, error);
    }

    private static SafeFileHandle ReopenInventoryFile(string path, SafeFileHandle directory, string entry, UnixStat original, CancellationToken ct)
    {
        var (opened, error) = LinuxPinnedDescriptors.ReopenReadOnly(directory, entry, ct);
        if (opened is null) throw InventoryError(path, error);
        try
        {
            ct.ThrowIfCancellationRequested();
            var current = UnixFiles.Stat(opened) ?? throw Fault.New<IOException>(HiddenDataMsg.ReopenedInodeMetadataUnavailableText);
            ct.ThrowIfCancellationRequested();
            if (current.Device != original.Device || current.Inode != original.Inode || current.IsRegular != original.IsRegular || current.IsDirectory != original.IsDirectory)
                throw Fault.New<IOException>(HiddenDataMsg.PinnedInodeCouldNotReacquiredSafelyText);
            return opened;
        }
        catch { opened.Dispose(); throw; }
    }

    private static unsafe nint LinuxGetXattrAtSize(SafeFileHandle directory, string entry, string name)
    {
        // struct xattr_args contains a 64-bit value pointer, 32-bit size and 32-bit flags. All zero requests only the length.
        ulong* arguments = stackalloc ulong[2];
        arguments[0] = arguments[1] = 0;
        return LinuxGetXattrAt(LinuxGetXattrAtNumber, directory, entry, 0, name, arguments, 16);
    }

    internal sealed record InventoryNames(ImmutableArray<HiddenItem> Items, HiddenInventoryState State, LocalizedText? Reason);

    internal static InventoryNames CollectInventory(string path, Func<byte[]?, nint, nint> list, Func<string, nint> sizeOf,
        CancellationToken ct)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            nint required = list(null, 0);
            int error = required < 0 ? Marshal.GetLastPInvokeError() : 0;
            ct.ThrowIfCancellationRequested();
            if (required < 0) throw InventoryError(path, error);
            if (required > HiddenInventory.MaxNameBytes) return new([], HiddenInventoryState.Partial, HiddenDataMsg.NamesExceedLimitText(HiddenInventory.MaxNameBytes));
            if (required == 0) return new([], HiddenInventoryState.Complete, null);
            byte[] names = new byte[(int)required];
            ct.ThrowIfCancellationRequested();
            nint got = list(names, names.Length);
            error = got < 0 ? Marshal.GetLastPInvokeError() : 0;
            ct.ThrowIfCancellationRequested();
            if (got < 0 && error == 34) continue; // inventory grew, bounded complete restart
            if (got < 0) throw InventoryError(path, error);
            if (got > names.Length) return new([], HiddenInventoryState.Failed, HiddenDataMsg.NamesLongerThanBufferText);
            var parsed = ParseInventoryNames(names.AsSpan(0, (int)got));
            if (parsed.State != HiddenInventoryState.Complete) return parsed;
            // A shorter result proves the namespace changed after the size probe. In particular, a
            // positive probe followed by an empty list must not become a complete zero inventory.
            if (got < required) return parsed with
            {
                State = HiddenInventoryState.Changed,
                Reason = HiddenDataMsg.NamesChangedDuringQueryText,
            };
            var items = ImmutableArray.CreateBuilder<HiddenItem>(parsed.Items.Length);
            bool changed = false;
            foreach (var item in parsed.Items)
            {
                ct.ThrowIfCancellationRequested();
                nint length = sizeOf(item.Name);
                ct.ThrowIfCancellationRequested();
                if (length < 0) changed = true;
                items.Add(item with { Size = length < 0 ? -1 : (long)length });
            }
            return new(items.MoveToImmutable(), changed ? HiddenInventoryState.Partial : HiddenInventoryState.Complete,
                changed ? HiddenDataMsg.LengthsUnavailableOrChangedText : null);
        }
        return new([], HiddenInventoryState.Partial, HiddenDataMsg.NamesKeptGrowingText);
    }

    internal static InventoryNames ParseInventoryNames(ReadOnlySpan<byte> bytes)
    {
        var items = ImmutableArray.CreateBuilder<HiddenItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int retained = 0;
        while (!bytes.IsEmpty)
        {
            int end = bytes.IndexOf((byte)0);
            if (end <= 0) return new(items.ToImmutable(), HiddenInventoryState.Failed, HiddenDataMsg.NameMalformedText);
            if (end > 16 * 1024) return new(items.ToImmutable(), HiddenInventoryState.Partial, HiddenDataMsg.NameTooLongText);
            string name;
            try { name = new UTF8Encoding(false, true).GetString(bytes[..end]); }
            catch (DecoderFallbackException) { return new(items.ToImmutable(), HiddenInventoryState.Failed, HiddenDataMsg.NameNotUtf8Text); }
            if (!seen.Add(name)) return new(items.ToImmutable(), HiddenInventoryState.Changed, HiddenDataMsg.NameRepeatedText);
            if (items.Count == HiddenInventory.MaxEntries || (retained += 64 + name.Length * 2) > HiddenInventory.MaxNameBytes)
                return new(items.ToImmutable(), HiddenInventoryState.Partial, HiddenDataMsg.NamesLimitReachedText(HiddenInventory.MaxEntries, HiddenInventory.MaxNameBytes));
            var item = new HiddenItem(name, OperatingSystem.IsMacOS() && name == ResourceForkName ? HiddenKind.ResourceFork : HiddenKind.Attribute, -1);
            items.Add(item with { Role = HiddenMetadataRoles.Classify(item) });
            bytes = bytes[(end + 1)..];
        }
        return new(items.ToImmutable(), HiddenInventoryState.Complete, null);
    }

    private static HiddenInventory MacInventory(string path, HiddenInventoryRequest request, CancellationToken ct)
    {
        // O_DIRECTORY makes the open fail before acquiring a FIFO or device descriptor if a selected directory
        // changes kind. O_EVTONLY then permits metadata queries on the held directory without opening its data.
        int descriptor = InventoryOpen(path, MacDirectoryFlags);
        if (descriptor >= 0)
        {
            using var directory = new SafeFileHandle(descriptor, ownsHandle: true);
            ct.ThrowIfCancellationRequested();
            var stat = UnixFiles.Stat(directory) ?? throw Fault.New<IOException>(HiddenDataMsg.HeldDirectoryMetadataUnavailableText);
            if (!stat.IsDirectory) throw Fault.New<IOException>(HiddenDataMsg.HeldXattrObjectNotDirectoryText);
            var (held, compressionView) = CollectMacHeldInventory(path, directory, request.ShowCompressionBacking, ct);
            int heldAttributes = held.Items.Count(item => item.Kind == HiddenKind.Attribute);
            int heldForks = held.Items.Length - heldAttributes;
            var scope = compressionView ? HiddenDataMsg.ScopeCompressionViewText : HiddenDataMsg.ScopeOrdinaryViewText;
            var heldBacking = compressionView ? CompressionBacking.Included
                : request.ShowCompressionBacking ? CompressionBacking.Refused : CompressionBacking.NotRequested;
            return new(path, DateTimeOffset.UtcNow, held.Items,
                [new(HiddenKind.Attribute, held.State, heldAttributes, scope, held.Reason),
                 new(HiddenKind.ResourceFork, held.State, heldForks, scope, held.Reason)],
                HiddenDataMsg.SourceHeldDirectoryText)
            {
                Identity = stat.Identity,
                BoundToObject = true,
                ActionsAvailable = held.State == HiddenInventoryState.Complete,
                DeletionAvailable = compressionView,
                ValueRefusal = held.State == HiddenInventoryState.Complete ? null : HiddenDataMsg.IncompleteValueRefusalText,
                ValueRefusalSummary = held.State == HiddenInventoryState.Complete ? null : HiddenDataMsg.IncompleteValueSummaryText,
                Notice = HiddenDataMsg.MacInventoryNoticeText(heldBacking),
            };
        }
        if (Marshal.GetLastPInvokeError() == MacMaterializationPolicy.Required)
            throw InventoryError(path, MacMaterializationPolicy.Required);
        // Path xattr APIs are metadata-only and final-component no-follow. They do not supply a lifetime pin. Keep
        // that missing binding explicit rather than opening an arbitrary replacement device with O_RDONLY/O_EVTONLY.
        // The path-only fallback cannot claim the held directory's XATTR_SHOWCOMPRESSION view. Its ordinary view
        // must not imply that storage backing was inventoried, even when the caller requested the deeper view.
        int options = MacNoFollow;
        var result = CollectInventory(path, (buffer, size) => MacList(path, buffer, size, options), SizeWithoutMaterialization, ct);
        int attributes = result.Items.Count(item => item.Kind == HiddenKind.Attribute);
        int forks = result.Items.Length - attributes;
        var categories = ImmutableArray.CreateBuilder<HiddenCategoryInventory>();
        foreach (var kind in new[] { HiddenKind.Attribute, HiddenKind.ResourceFork })
            categories.Add(new(kind, result.State == HiddenInventoryState.Complete ? HiddenInventoryState.Partial : result.State,
                kind == HiddenKind.Attribute ? attributes : forks, HiddenDataMsg.ScopePathViewText,
                result.Reason ?? HiddenDataMsg.BindingNotQualifiedText));
        var backing = request.ShowCompressionBacking ? HiddenDataMsg.BackingNotInventoriedText : HiddenDataMsg.BackingNotRequestedText;
        var observed = Fmt.List([HiddenDataMsg.OrdinaryAttributesText(attributes), HiddenDataMsg.ResourceForksText(forks)], ListKind.And);
        return new(path, DateTimeOffset.UtcNow, result.Items, categories.ToImmutable(), HiddenDataMsg.SourcePathQueriesText)
        {
            Notice = Fmt.Sentences(HiddenDataMsg.ObservedAttributesText(observed), backing, HiddenDataMsg.NoValuesReadText, MacValueRefusal),
            ValueRefusal = MacValueRefusal,
            ValueRefusalSummary = MacValueRefusalSummary,
        };

        nint SizeWithoutMaterialization(string name)
            => MacSizeWithoutMaterialization(path, () => MacGet(path, name, null, 0, 0, options));
    }

    private static (InventoryNames Names, bool CompressionView) CollectMacHeldInventory(string path,
        SafeFileHandle directory, bool showCompression, CancellationToken ct)
    {
        InventoryNames Read(int options) => CollectInventory(path,
            (buffer, size) => MacFdList(directory, buffer, size, options),
            name => MacSizeWithoutMaterialization(path, () => MacFdGet(directory, name, null, 0, 0, options)), ct);
        try { return (Read(showCompression ? MacShowCompression : 0), showCompression); }
        catch (IOException ex) when (showCompression && ex.HResult is 22 or 45) // EINVAL / ENOTSUP
        { return (Read(0), false); }
    }

    private static SafeFileHandle OpenMacActionDirectory(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int descriptor = InventoryOpen(path, MacDirectoryFlags);
        if (descriptor < 0)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error == 20) // ENOTDIR: a regular file or a path component cannot provide the held-directory adapter.
                throw Fault.New<NotSupportedException>(MacValueRefusalReason);
            throw InventoryError(path, error);
        }
        var directory = new SafeFileHandle(descriptor, ownsHandle: true);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (UnixFiles.Stat(directory)?.IsDirectory != true)
                throw Fault.New<IOException>(HiddenDataMsg.HeldSupplementaryDataObjectNotDirectoryText);
            return directory;
        }
        catch { directory.Dispose(); throw; }
    }

    private static byte[] ReadMacDirectoryValue(string path, HiddenItem item, int max,
        OutputEfsObservation? observation, FileIdentity? reviewed)
    {
        if (item.Kind is not (HiddenKind.Attribute or HiddenKind.ResourceFork) ||
            item.Name.Length == 0 || item.Name.Contains('\0') ||
            !Encoding.UTF8.GetString(new UTF8Encoding(false, true).GetBytes(item.Name)).Equals(item.Name, StringComparison.Ordinal))
            throw Fault.New<NotSupportedException>(HiddenDataMsg.AttributeCategoryNativeNameInvalidRefreshText);
        return MacMaterializationPolicy.Run(default, () =>
        {
            using var directory = OpenMacActionDirectory(path, default);
            var stat = UnixFiles.Stat(directory) ?? throw Fault.New<IOException>(HiddenDataMsg.HeldDirectoryMetadataUnavailableText);
            if (reviewed is { } expected && stat.Identity != expected)
                throw Fault.New<IOException>(HiddenDataMsg.SupplementaryValueBelongsToDifferentDirectoryText);
            var (names, compressionView) = CollectMacHeldInventory(path, directory, showCompression: true, ct: default);
            if (names.State != HiddenInventoryState.Complete)
                throw Fault.New<IOException>(Fmt.Sentences(HiddenDataMsg.AttributeCategoryNotResolvedText, names.Reason));
            if (!names.Items.Any(current => current.Kind == item.Kind && current.Name == item.Name))
                throw Fault.Attach(new FileNotFoundException(HiddenDataMsg.ExactAttributeMissingRefreshRequired, path), HiddenDataMsg.ExactAttributeMissingRefreshRequiredText);
            string? before = SourceChangeToken.FromHandle(directory);
            if (before is null) throw Fault.New<IOException>(HiddenDataMsg.HeldDirectoryRevisionUnavailableRefreshRequiredText);
            observation?.ObserveOpenedMac(directory);
            byte[] value = ReadMacHeldAttribute(directory, path, item.Name, max, compressionView ? MacShowCompression : 0);
            string? after = SourceChangeToken.FromHandle(directory);
            if (after is null || after != before)
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(value);
                throw Fault.New<IOException>(HiddenDataMsg.DirectoryChangedWhileItsAttributeReadText);
            }
            observation?.ObserveOpenedMac(directory);
            return value;
        }, (failure, reason) => throw Fault.New<IOException>(reason));
    }

    private static void DeleteMacDirectoryValue(string path, HiddenItem item, FileIdentity? reviewed, CancellationToken ct)
    {
        if (item.Kind is not (HiddenKind.Attribute or HiddenKind.ResourceFork) || item.Name.Length == 0 || item.Name.Contains('\0') ||
            !Encoding.UTF8.GetString(new UTF8Encoding(false, true).GetBytes(item.Name)).Equals(item.Name, StringComparison.Ordinal))
            throw Fault.New<NotSupportedException>(HiddenDataMsg.AttributeCategoryNativeNameInvalidRefreshText);
        bool removed = false;
        // Cancellation is checked before the native call, never after its effect may have occurred.
        _ = MacMaterializationPolicy.Run(default, () =>
        {
            using var directory = OpenMacActionDirectory(path, ct);
            var stat = UnixFiles.Stat(directory) ?? throw Fault.New<IOException>(HiddenDataMsg.HeldDirectoryMetadataUnavailableText);
            if (reviewed is { } expected && stat.Identity != expected)
                throw Fault.New<IOException>(HiddenDataMsg.SupplementaryValueBelongsToDifferentDirectoryText);
            string? before = SourceChangeToken.FromHandle(directory);
            if (before is null) throw Fault.New<IOException>(HiddenDataMsg.HeldDirectoryRevisionUnavailableRefreshRequiredText);
            var (names, compressionView) = CollectMacHeldInventory(path, directory, showCompression: true, ct);
            if (!compressionView) throw Fault.New<NotSupportedException>(HiddenDataMsg.DeletionRequiresCompleteCompressionVisibleText);
            if (names.State != HiddenInventoryState.Complete)
                throw Fault.New<IOException>(Fmt.Sentences(HiddenDataMsg.AttributeCategoryNotResolvedText, names.Reason));
            var current = names.Items.SingleOrDefault(i => i.Kind == item.Kind && i.Name == item.Name)
                ?? throw Fault.Attach(new FileNotFoundException(HiddenDataMsg.ExactAttributeMissingRefreshRequired, path), HiddenDataMsg.ExactAttributeMissingRefreshRequiredText);
            if (HiddenMetadataRoles.DeleteRefusal(current) is { } reason) throw Fault.New<NotSupportedException>(reason);
            if (SourceChangeToken.FromHandle(directory) != before)
                throw Fault.New<IOException>(HiddenDataMsg.DirectoryChangedBeforeItsAttributeCouldText);
            ct.ThrowIfCancellationRequested();
            if (MacFdRemove(directory, current.Name, 0) != 0) throw InventoryError(path, Marshal.GetLastPInvokeError());
            removed = true;
            return new object();
        }, (failure, reason) =>
        {
            if (failure == MacMaterializationPolicy.Failure.RestoreFailed && removed)
                throw Fault.New<HiddenDataMutationUncertainException>(HiddenDataMsg.AttributeMayHaveRemovedButFileCatText);
            throw Fault.New<IOException>(reason);
        });
    }

    private static byte[] ReadMacHeldAttribute(SafeFileHandle directory, string path, string name, int max, int options)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            nint length = MacFdGet(directory, name, null, 0, 0, options);
            if (length < 0) throw InventoryError(path, Marshal.GetLastPInvokeError());
            if (length > MaxValue) throw Fault.New<NotSupportedException>(HiddenDataMsg.AttributeExceedsSizeExplicitValueAcquisitionText(16L << 20));
            if (max == 0) return [];
            byte[] buffer = new byte[(int)length];
            try
            {
                nint got = MacFdGet(directory, name, buffer, buffer.Length, 0, options);
                if (got < 0 && Marshal.GetLastPInvokeError() == 34 && attempt < 2) continue;
                if (got < 0) throw InventoryError(path, Marshal.GetLastPInvokeError());
                if (got > buffer.Length) throw Fault.New<IOException>(HiddenDataMsg.AttributeQueryReturnedInvalidLengthText);
                return buffer.AsSpan(0, (int)Math.Min(got, max)).ToArray();
            }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(buffer); }
        }
        throw Fault.New<IOException>(HiddenDataMsg.AttributeKeptGrowingBeyondTwoRetriesText);
    }

    internal static nint MacSizeWithoutMaterialization(string path, Func<nint> query)
    {
        nint size = query();
        if (size < 0 && Marshal.GetLastPInvokeError() == MacMaterializationPolicy.Required)
            throw InventoryError(path, MacMaterializationPolicy.Required);
        return size;
    }

    private static HiddenInventory MacInventoryUnavailable(string path, MacMaterializationPolicy.Failure failure, LocalizedText reason)
    {
        var state = failure switch
        {
            MacMaterializationPolicy.Failure.WouldMaterialize => HiddenInventoryState.NotInspected,
            MacMaterializationPolicy.Failure.RestoreFailed => HiddenInventoryState.Failed,
            _ => HiddenInventoryState.Unsupported,
        };
        return new(path, DateTimeOffset.UtcNow, [],
            [new(HiddenKind.Attribute, state, 0, HiddenDataMsg.ScopePathViewText, reason),
             new(HiddenKind.ResourceFork, state, 0, HiddenDataMsg.ScopePathViewText, reason)],
            HiddenDataMsg.SourceNoMaterializationText) { Notice = reason };
    }

    private static Exception InventoryError(string path, int error) => error is 1 or 13 ? new UnauthorizedAccessException($"{path}: {Marshal.GetPInvokeErrorMessage(error)}")
        : error == 2 ? Fault.Attach(new FileNotFoundException(HiddenDataMsg.InventoryObjectMissing, path), HiddenDataMsg.InventoryObjectMissingText)
        : new IOException($"{path}: {Marshal.GetPInvokeErrorMessage(error)}", error);

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int InventoryOpen(string path, int flags);
    [LibraryImport("libc", EntryPoint = "flistxattr", SetLastError = true)]
    private static partial nint LinuxFdList(SafeFileHandle file, byte[]? names, nint size);
    [LibraryImport("libc", EntryPoint = "fgetxattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint LinuxFdGet(SafeFileHandle file, string name, byte[]? value, nint size);
    [LibraryImport("libc", EntryPoint = "flistxattr", SetLastError = true)]
    private static partial nint MacFdList(SafeFileHandle directory, byte[]? names, nint size, int options);
    [LibraryImport("libc", EntryPoint = "fgetxattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint MacFdGet(SafeFileHandle directory, string name, byte[]? value, nint size, uint position, int options);
    [LibraryImport("libc", EntryPoint = "fremovexattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int MacFdRemove(SafeFileHandle directory, string name, int options);
    [LibraryImport("libc", EntryPoint = "syscall", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint LinuxListXattrAt(nint syscall, int directory, string entry, uint flags, byte[]? names, nint size);
    [LibraryImport("libc", EntryPoint = "syscall", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static unsafe partial nint LinuxGetXattrAt(nint syscall, SafeFileHandle directory, string entry, uint flags,
        string name, ulong* arguments, nuint argumentSize);
}
