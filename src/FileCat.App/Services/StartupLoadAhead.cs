using System.Runtime.InteropServices;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

/// <summary>
/// The first start on a computer that has never run these files. Windows checks each program file when something first maps
/// it as code: for Smart App Control, it asks Microsoft's cloud about a file it does not know, and the thread that loads the
/// file waits, for up to about ten seconds. A start loads about thirty such files one after another, so the waits added up to
/// a minute (docs/design/FILECAT_WINDOWS_FIRST_START_PLAN.md). Here, threads of their own map these files before the start
/// needs them, and the same checks overlap instead. No check is skipped and no code of the files runs. On a computer that
/// knows the files, this takes a few milliseconds.
/// </summary>
internal static partial class StartupLoadAhead
{
    /// <summary>
    /// At least one for each file that is not Microsoft's, so that Windows is asked about all of them at once. It works on a
    /// few at a time, but about one check in ten gets no answer, and eight seconds after the question Windows asks again.
    /// </summary>
    internal const int Threads = 32;

    /// <summary>
    /// What an ordinary start loads after Main, as a trace of a first start listed it. First the two files of FileCat's that
    /// its launch checks need. Then Microsoft's: they pass in hundredths of a second, but not while they wait behind the
    /// rest, and the launch checks need some of them too. Then all others, which Windows knows least. A file a package does
    /// not have is passed over.
    /// </summary>
    [Technical]
    internal static readonly string[] Files =
    [
        "FileCat.Core.dll", "FileCat.Platform.Windows.dll", "System.Runtime.dll", "System.Linq.dll",
        "System.Runtime.InteropServices.dll", "System.Collections.dll", "System.Security.Principal.Windows.dll",
        "System.Security.Claims.dll", "System.Diagnostics.Process.dll", "System.Memory.dll", "System.Threading.dll",
        "System.Text.Json.dll", "System.IO.Pipes.dll", "System.Security.Cryptography.dll", "System.ObjectModel.dll",
        "System.Collections.Concurrent.dll", "System.Numerics.Vectors.dll", "System.ComponentModel.Primitives.dll",
        "System.Private.Uri.dll", "Microsoft.Win32.Primitives.dll", "System.ComponentModel.dll",
        "System.Threading.Thread.dll", "System.ComponentModel.TypeConverter.dll", "System.IO.Compression.dll",
        "System.Text.Encodings.Web.dll", "System.Text.Encoding.Extensions.dll", "System.IO.Pipelines.dll",
        "System.Collections.Immutable.dll", "Microsoft.Win32.Registry.dll", "System.Text.Encoding.CodePages.dll",
        "System.Threading.ThreadPool.dll", "System.IO.FileSystem.DriveInfo.dll", "System.Security.AccessControl.dll",
        "System.Threading.Channels.dll", "System.Diagnostics.DiagnosticSource.dll", "System.Diagnostics.TraceSource.dll",
        "System.Diagnostics.Tracing.dll", "System.IO.FileSystem.Watcher.dll", "System.Threading.Overlapped.dll",
        "System.Runtime.Intrinsics.dll", "System.Net.Http.dll", "System.Net.Primitives.dll", "System.Net.Security.dll",
        "System.Net.Sockets.dll", "System.Net.NameResolution.dll", "System.Collections.NonGeneric.dll",
        "System.Text.RegularExpressions.dll", "System.IO.MemoryMappedFiles.dll", "Avalonia.Controls.dll",
        "Avalonia.Base.dll", "Avalonia.Win32.dll", "MicroCom.Runtime.dll", "Avalonia.Desktop.dll",
        "Avalonia.HarfBuzz.dll", "Avalonia.Skia.dll", "Avalonia.OpenGL.dll", "SkiaSharp.dll", "libSkiaSharp.dll",
        "Avalonia.Vulkan.dll", "av_libglesv2.dll", "Avalonia.Markup.Xaml.dll", "Avalonia.Themes.Fluent.dll",
        "Avalonia.Dialogs.dll", "CommunityToolkit.Mvvm.dll", "FileCat.Remote.dll", "FileCat.Archives.dll",
        "FileCat.Recovery.dll", "FileCat.SshNet.dll", "FileCat.Application.dll", "Avalonia.MicroCom.dll",
        "Avalonia.Win32.Automation.dll", "HarfBuzzSharp.dll", "libHarfBuzzSharp.dll", "Avalonia.Markup.dll",
        "FileCat.ShellHost.exe", "FileCat.ShellHost.dll",
    ];

    /// <summary>
    /// Has the files checked, and returns when the first one has been: the start needs this file next, and would otherwise
    /// ask about it a second time, which can take longer. Windows only; elsewhere nothing checks files this way.
    /// </summary>
    internal static void Run()
    {
        if (!OperatingSystem.IsWindows()) return;
        string folder = AppContext.BaseDirectory;
        // An antivirus scans a file when it is first opened, and this one, the largest, takes longest. Opened before the
        // others, it does not wait behind them.
        if (Open(folder + Files[0]) is var file && file != -1) CloseHandle(file);
        Run(Files, Threads, name => Map(folder + name), TimeSpan.FromSeconds(20));
    }

    /// <summary>Asks about each file once, on this many threads, and waits for the answer about the first, up to a limit.</summary>
    internal static void Run(string[] files, int threads, Action<string> ask, TimeSpan limit)
    {
        int next = 0;
        var first = Start(() => ask(files[0]));
        for (int i = 1; i < threads; i++)
            Start(() => { while (Interlocked.Increment(ref next) is var index && index < files.Length) ask(files[index]); });
        first.Join(limit);

        static Thread Start(Action work)
        {
            var thread = new Thread(() => work(), 256 * 1024) { IsBackground = true, Name = "FileCat load ahead" };
            thread.Start();
            return thread;
        }
    }

    /// <summary>
    /// Maps one file as Windows' loader does, without loading it: the check happens when the section is made. Whatever goes
    /// wrong is left to the real load, which reports it.
    /// </summary>
    internal static bool Map(string path)
    {
        const uint imageReadExecute = 0x01000020;
        nint file = Open(path);
        if (file == -1) return false;
        nint section = CreateFileMapping(file, 0, imageReadExecute, 0, 0, null);
        if (section != 0) CloseHandle(section);
        CloseHandle(file);
        return section != 0;
    }

    private static nint Open(string path)
    {
        const uint readAndExecute = 0xA0000000, shareReadAndDelete = 5, openExisting = 3;
        return CreateFile(path, readAndExecute, shareReadAndDelete, 0, openExisting, 0, 0);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileMappingW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFileMapping(nint file, nint security, uint protection, uint sizeHigh, uint sizeLow, string? name);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
