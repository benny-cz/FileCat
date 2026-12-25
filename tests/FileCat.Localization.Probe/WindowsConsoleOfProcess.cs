using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FileCat.Localization.Probe;

/// <summary>The console that this process has for itself, since the tests start it without a window.</summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsConsoleOfProcess
{
    /// <param name="what"><c>detached</c> to leave the console, or its new output code page.</param>
    public static void Set(string what)
    {
        if (!(what == "detached" ? FreeConsole() : SetConsoleOutputCP(uint.Parse(what, CultureInfo.InvariantCulture))))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FreeConsole();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleOutputCP(uint codePage);
}
