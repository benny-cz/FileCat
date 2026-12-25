using System.Runtime.InteropServices;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.FileSystem;

/// <summary>Changes only the Finder Hidden flag through a held parent directory.</summary>
internal static unsafe partial class MacFinderHidden
{
    internal const uint Hidden = 0x8000;
    private const uint CommonFlags = 0x40000, ReturnedAttributes = 0x80000000;
    private const nuint NoFollow = 1;
    private const uint NoFollowAny = 0x800;
    private const int SearchDirectory = 0x40100000, CloseOnExec = 0x1000000, OpenNoFollow = 0x100;

    private sealed record Result(bool SkippedLink);
    internal sealed class UncertainException : IOException
    {
        internal UncertainException(LocalizedText text) : base(text.ToString()) => Fault.Attach(this, text);
    }

    internal static bool? Observe(string path, CancellationToken ct)
    {
        if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64) return null;
        return MacMaterializationPolicy.Run(ct, () =>
        {
            try
            {
                using var parent = OpenParent(path, out string leaf);
                var entry = ReadEntry(parent, leaf);
                return new HiddenObservation(entry.Stat.IsLink ? null : (entry.Flags & Hidden) != 0);
            }
            catch (Exception error) when (error is IOException or NotSupportedException or EntryPointNotFoundException or DllNotFoundException)
            { return new HiddenObservation(null); }
        }, (_, _) => new HiddenObservation(null)).Value;
    }

    private sealed record HiddenObservation(bool? Value);

    /// <returns>False when the selected entry is a link and its visibility was left as it was.</returns>
    internal static bool Set(string path, bool hidden, CancellationToken ct)
    {
        if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
            throw Fault.New<NotSupportedException>(FileSystemMsg.ChangingFinderHiddenRequiresMacOSArm64Text);
        bool dispatched = false;
        var result = MacMaterializationPolicy.Run(CancellationToken.None, () =>
        {
            ct.ThrowIfCancellationRequested();
            using var parent = OpenParent(path, out string leaf);
            var before = ReadEntry(parent, leaf);
            if (before.Stat.IsLink) return new Result(true);
            if (!before.Stat.IsRegular && !before.Stat.IsDirectory)
                throw Fault.New<NotSupportedException>(FileSystemMsg.FinderHiddenCanChangedFilesFoldersText);
            uint wanted = WithFlag(before.Flags, hidden);
            if (wanted == before.Flags) return new Result(false);

            ct.ThrowIfCancellationRequested();
            if (UnixFiles.StatChild(parent, leaf) != before.Stat)
                throw Fault.New<IOException>(FileSystemMsg.ObjectChangedBeforeFinderHiddenCouldText);
            dispatched = true;
            int resultCode;
            try { resultCode = SetAt(parent, leaf, before.Flags, hidden); }
            catch (Exception missing) when (missing is EntryPointNotFoundException or DllNotFoundException)
            {
                dispatched = false;
                throw Fault.New<NotSupportedException>(FileSystemMsg.NativeFinderHiddenSetterUnavailableText, missing);
            }
            int error = resultCode == 0 ? 0 : Marshal.GetLastPInvokeError();
            (UnixStat Stat, uint Flags) after;
            try { after = ReadEntry(parent, leaf); }
            catch (IOException) { throw new UncertainException(FileSystemMsg.FinderHiddenCouldNotVerifiedAfterText); }
            bool sameEntry = after.Stat.Identity == before.Stat.Identity && after.Stat.IsDirectory == before.Stat.IsDirectory &&
                after.Stat.IsRegular == before.Stat.IsRegular && after.Stat.Mode == before.Stat.Mode && after.Stat.Owner == before.Stat.Owner;
            if (sameEntry && after.Flags == wanted) return new Result(false);
            if (error != 0 && sameEntry && after.Flags == before.Flags) throw Failed(FinderHiddenStep.Change, error);
            throw new UncertainException(FileSystemMsg.ObjectModeFlagsChangedDuringFinderText);
        }, (_, reason) =>
        {
            if (dispatched) throw new UncertainException(reason);
            throw Fault.New<IOException>(reason);
        });
        return !result.SkippedLink;
    }

    internal static uint WithFlag(uint flags, bool hidden) => hidden ? flags | Hidden : flags & ~Hidden;

    internal static int SetAt(SafeFileHandle parent, string leaf, uint observedFlags, bool hidden)
        => SetFlagsAt(parent, leaf, WithFlag(observedFlags, hidden));

    internal static int SetFlagsAt(SafeFileHandle parent, string leaf, uint flags)
    {
        var attributes = new AttrList { Count = 5, Common = CommonFlags };
        return SetAttrListAt(parent, leaf, &attributes, &flags, sizeof(uint), NoFollowAny);
    }

    private static SafeFileHandle OpenParent(string path, out string leaf)
    {
        PathUtil.RefuseAmbiguousUnixName(path);
        string trimmed = Path.TrimEndingDirectorySeparator(path);
        leaf = Path.GetFileName(trimmed);
        if (!Path.IsPathFullyQualified(path) || leaf is "" or "." or ".." || Path.GetDirectoryName(trimmed) is not { } directory)
            throw Fault.New<NotSupportedException>(FileSystemMsg.FinderHiddenRequiresExactOriginalFileText);
        int fd = Open(directory, SearchDirectory | CloseOnExec | OpenNoFollow);
        if (fd < 0) throw Failed(FinderHiddenStep.OpenParent, Marshal.GetLastPInvokeError());
        return new(fd, ownsHandle: true);
    }

    private static (UnixStat Stat, uint Flags) ReadEntry(SafeFileHandle parent, string leaf)
    {
        var before = UnixFiles.StatChild(parent, leaf) ?? throw Fault.New<IOException>(FileSystemMsg.OriginalFinderHiddenItemUnavailableText);
        if (before.IsLink) return (before, 0);
        var list = new AttrList { Count = 5, Common = CommonFlags | ReturnedAttributes };
        uint* data = stackalloc uint[7];
        if (GetAttrListAt(parent, leaf, &list, data, 7 * sizeof(uint), NoFollow) != 0)
            throw Failed(FinderHiddenStep.ReadFlags, Marshal.GetLastPInvokeError());
        if (data[0] != 7 * sizeof(uint) || (data[1] & CommonFlags) == 0 || UnixFiles.StatChild(parent, leaf) != before)
            throw Fault.New<IOException>(FileSystemMsg.OriginalFinderHiddenFlagsCouldNotText);
        return (before, data[6]);
    }

    private static IOException Failed(FinderHiddenStep step, int error)
    {
        var text = FileSystemMsg.FinderHiddenStepFailedText(step, error);
        return Fault.Attach(new IOException(text.ToString(), error), text);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttrList { public ushort Count, Reserved; public uint Common, Volume, Directory, File, Fork; }

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Open(string path, int flags);
    [LibraryImport("libc", EntryPoint = "getattrlistat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int GetAttrListAt(SafeFileHandle parent, string name, AttrList* list, uint* data, nuint length, nuint options);
    [LibraryImport("libc", EntryPoint = "setattrlistat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int SetAttrListAt(SafeFileHandle parent, string name, AttrList* list, uint* data, nuint length, uint options);
}
