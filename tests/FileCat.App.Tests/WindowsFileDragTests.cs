using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using FileCat.App.Services;

namespace FileCat.App.Tests;

public sealed class WindowsFileDragTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task File_list_is_available_to_drop_targets_that_request_multiple_media(bool owned)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows OLE file drags.");
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sta = new Thread(() =>
        {
            try
            {
                VerifyDragData(owned);
                completion.SetResult();
            }
            catch (Exception ex) { completion.SetException(ex); }
        }) { IsBackground = true };
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        await completion.Task.WaitAsync(TestContext.Current.CancellationToken);
    }

    private static void VerifyDragData(bool owned)
    {
        Marshal.ThrowExceptionForHR(OleInitialize(0));
        try
        {
            string[] paths = [@"C:\attachments\příloha 1.txt", @"\\server\share\二.txt"];
            byte[]? token = owned ? Guid.NewGuid().ToByteArray() : null;
            var data = WindowsFileDrag.CreateDataObject(paths, token);
            try
            {
                // Gecko probes with multiple media, then reads the file count with HGLOBAL alone.
                var files = Format(15, TYMED.TYMED_HGLOBAL | TYMED.TYMED_FILE | TYMED.TYMED_GDI);
                Assert.Equal(0, data.QueryGetData(ref files));
                CheckFileList(data, files, paths);

                files.tymed = TYMED.TYMED_HGLOBAL;
                Assert.Equal(0, data.QueryGetData(ref files));
                CheckFileList(data, files, paths);

                files.tymed = TYMED.TYMED_ISTREAM;
                Assert.NotEqual(0, data.QueryGetData(ref files));

                uint tokenFormat = RegisterClipboardFormat(DragExport.OwnedDragFormat.Identifier);
                Assert.NotEqual(0u, tokenFormat);
                var ownership = Format(unchecked((short)tokenFormat), TYMED.TYMED_HGLOBAL);
                if (token is null)
                {
                    Assert.NotEqual(0, data.QueryGetData(ref ownership));
                    return;
                }
                data.GetData(ref ownership, out var medium);
                try
                {
                    Assert.Equal((nuint)token.Length, GlobalSize(medium.unionmember));
                    nint pointer = GlobalLock(medium.unionmember);
                    Assert.NotEqual(0, pointer);
                    try
                    {
                        var received = new byte[token.Length];
                        Marshal.Copy(pointer, received, 0, received.Length);
                        Assert.Equal(token, received);
                    }
                    finally { GlobalUnlock(medium.unionmember); }
                }
                finally { ReleaseStgMedium(ref medium); }
            }
            finally { Marshal.ReleaseComObject(data); }
        }
        finally { OleUninitialize(); }
    }

    private static FORMATETC Format(short format, TYMED medium) => new()
    {
        cfFormat = format, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = medium
    };

    private static void CheckFileList(IDataObject data, FORMATETC format, string[] paths)
    {
        data.GetData(ref format, out var medium);
        try
        {
            Assert.Equal(TYMED.TYMED_HGLOBAL, medium.tymed);
            Assert.Equal((uint)paths.Length, DragQueryFile(medium.unionmember, uint.MaxValue, null, 0));
            for (uint i = 0; i < paths.Length; i++)
            {
                var path = new StringBuilder(260);
                DragQueryFile(medium.unionmember, i, path, (uint)path.Capacity);
                Assert.Equal(paths[i], path.ToString());
            }
        }
        finally { ReleaseStgMedium(ref medium); }
    }

    [DllImport("ole32.dll")]
    private static extern int OleInitialize(nint reserved);

    [DllImport("ole32.dll")]
    private static extern void OleUninitialize();

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    [DllImport("shell32.dll", EntryPoint = "DragQueryFileW", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFile(nint drop, uint index, StringBuilder? path, uint length);

    [DllImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string name);

    [DllImport("kernel32.dll")]
    private static extern nuint GlobalSize(nint memory);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalLock(nint memory);

    [DllImport("kernel32.dll")]
    private static extern int GlobalUnlock(nint memory);
}
