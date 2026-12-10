using System.Globalization;
using System.Runtime.InteropServices;

namespace FileCat.App.Services;

internal static partial class WindowsContextMenu
{
    private const string OpenWithOption = "--open-with";
    private const int OpenWithCancelledExitCode = 22;

    internal static async Task<Result> ShowOpenWithAsync(string path, nint owner)
    {
        if (!CanShow([path])) return Result.Failed;
        return (await RunAsync([OpenWithOption, owner.ToInt64().ToString(CultureInfo.InvariantCulture), path])).Result;
    }

    private static int DisplayOpenWith(string[] args)
    {
        if (args.Length != 4 || !long.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long owner) ||
            !CanShow([args[3]]) || !File.Exists(args[3])) return 1;

        int ole = OleInitialize(0);
        if (ole < 0) return OpenWithFailure(ole);
        try
        {
            var input = new OpenAsInfo { File = args[3], Flags = 4 }; // OAIF_EXEC asks Windows to open a single file.
            nint parent = (nint)owner;
            Console.Out.WriteLine(ReadyMessage);
            Console.Out.Flush();
            return SHOpenWithDialog(IsWindow(parent) ? parent : 0, in input) switch
            {
                0 => 0,
                1 or unchecked((int)0x800704C7) or unchecked((int)0x80004004) => OpenWithCancelledExitCode,
                int hr => OpenWithFailure(hr),
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return OpenWithFailure(ex.HResult); }
        finally { OleUninitialize(); }
    }

    private static int OpenWithFailure(int hr)
    {
        Console.Error.WriteLine("Windows Open with failed 0x" + hr.ToString("X8", CultureInfo.InvariantCulture));
        return 1;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenAsInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string File;
        public nint FileClass;
        public uint Flags;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenWithDialog(nint owner, in OpenAsInfo info);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);
}
