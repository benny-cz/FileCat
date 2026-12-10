using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Avalonia.Input;
using Avalonia.Threading;

namespace FileCat.App.Services;

internal static partial class WindowsFileDrag
{
    private const short CfHdrop = 15;
    private const uint GlobalMemoryFlags = 0x2042; // GMEM_MOVEABLE | GMEM_ZEROINIT | GMEM_SHARE
    private const int Dropped = 0x00040100;
    private const int Cancelled = 0x00040101;
    private const int UseDefaultCursors = 0x00040102;

    internal static DragDropEffects Start(PointerPressedEventArgs press, IReadOnlyList<string> paths,
        byte[]? token, DragDropEffects allowed)
    {
        Dispatcher.UIThread.VerifyAccess();
        try
        {
            var data = CreateDataObject(paths, token);
            try
            {
                // Avalonia has already initialized OLE on the Windows UI thread.
                press.Pointer.Capture(null);
                int result = DoDragDrop(data, new DropSource(), (uint)allowed, out uint effect);
                Marshal.ThrowExceptionForHR(result);
                return result == Dropped ? (DragDropEffects)effect & allowed : DragDropEffects.None;
            }
            finally { Marshal.ReleaseComObject(data); }
        }
        catch (Exception ex) when (ex is COMException or Win32Exception)
        {
            throw new IOException(ex.Message, ex);
        }
    }

    internal static IDataObject CreateDataObject(IReadOnlyList<string> paths, byte[]? token)
    {
        // Gecko and WPF ask for CF_HDROP with several TYMED bits set. Avalonia 12.1.4's
        // OLE wrapper rejects those requests. The shell data object accepts any mask
        // that includes HGLOBAL and returns the standard Windows file list.
        Guid iid = typeof(IDataObject).GUID;
        Marshal.ThrowExceptionForHR(SHCreateDataObject(0, 0, 0, 0, in iid, out var data));
        try
        {
            SetFileList(data, paths);
            if (token is not null)
            {
                uint format = RegisterClipboardFormat(DragExport.OwnedDragFormat.Identifier);
                if (format == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                SetGlobalData(data, unchecked((short)format), token.Length,
                    pointer => Marshal.Copy(token, 0, pointer, token.Length));
            }
            return data;
        }
        catch
        {
            Marshal.ReleaseComObject(data);
            throw;
        }
    }

    private static unsafe void SetFileList(IDataObject data, IReadOnlyList<string> paths)
    {
        int characters = checked(paths.Sum(path => path.Length + 1) + 1);
        SetGlobalData(data, CfHdrop, checked(sizeof(DropFiles) + characters * sizeof(char)), pointer =>
        {
            *(DropFiles*)pointer = new DropFiles { FilesOffset = sizeof(DropFiles), Wide = 1 };
            var remaining = new Span<char>((void*)(pointer + sizeof(DropFiles)), characters);
            foreach (string path in paths)
            {
                path.AsSpan().CopyTo(remaining);
                remaining = remaining[(path.Length + 1)..]; // The zeroed buffer supplies the terminators.
            }
        });
    }

    private static void SetGlobalData(IDataObject data, short formatId, int length, Action<nint> fill)
    {
        nint memory = GlobalAlloc(GlobalMemoryFlags, (nuint)length);
        if (memory == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            nint pointer = GlobalLock(memory);
            if (pointer == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            try { fill(pointer); }
            finally { GlobalUnlock(memory); }

            var format = new FORMATETC
            {
                cfFormat = formatId, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL
            };
            var medium = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = memory };
            data.SetData(ref format, ref medium, release: true);
            memory = 0; // The data object owns the medium after SetData succeeds.
        }
        finally { if (memory != 0) GlobalFree(memory); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DropFiles
    {
        public int FilesOffset, X, Y, NonClient, Wide;
    }

    [ComImport, Guid("00000121-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDropSource
    {
        [PreserveSig] int QueryContinueDrag(int escapePressed, uint keyState);
        [PreserveSig] int GiveFeedback(uint effect);
    }

    private sealed class DropSource : IDropSource
    {
        public int QueryContinueDrag(int escapePressed, uint keyState)
        {
            const uint leftButton = 0x0001, rightButton = 0x0002, middleButton = 0x0010;
            if (escapePressed != 0 || (keyState & (rightButton | middleButton)) != 0) return Cancelled;
            return (keyState & leftButton) != 0 ? 0 : Dropped;
        }

        public int GiveFeedback(uint effect) => UseDefaultCursors;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHCreateDataObject(nint parent, uint count, nint children, nint inner,
        in Guid iid, out IDataObject data);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int DoDragDrop(IDataObject data, IDropSource source, uint allowed, out uint effect);

    [LibraryImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint RegisterClipboardFormat(string name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GlobalAlloc(uint flags, nuint length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GlobalLock(nint memory);

    [LibraryImport("kernel32.dll")]
    private static partial int GlobalUnlock(nint memory);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalFree(nint memory);
}
