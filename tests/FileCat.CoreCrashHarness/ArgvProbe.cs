using System.Runtime.InteropServices;
using System.Text.Json;

/// <summary>
/// Reports, as one line of ASCII JSON after <see cref="LinePrefix"/>, the arguments that follow <see cref="Marker"/> as
/// this .NET program received them (the C runtime's split on Windows), the process's raw command line on Windows (so a
/// test can split it with CommandLineToArgvW as other programs do), and the current directory. It reads and writes
/// nothing else, so tests can start it through cmd.exe and /bin/sh with hostile names (H-19).
/// </summary>
internal static partial class ArgvProbe
{
    internal const string Marker = "--argv-probe";
    internal const string LinePrefix = "argv-probe:";

    internal static int Run(string[] args)
    {
        var report = new ArgvProbeReport(
            args[1..],
            OperatingSystem.IsWindows() ? Marshal.PtrToStringUni(GetCommandLine()) : null,
            Environment.CurrentDirectory);
        // The default encoder escapes every non-ASCII character, so no code page can alter the report on its way.
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(report);
        using var output = Console.OpenStandardOutput();
        output.Write(System.Text.Encoding.ASCII.GetBytes(LinePrefix));
        output.Write(json);
        output.Write("\n"u8);
        return 0;
    }

    private sealed record ArgvProbeReport(string[] Arguments, string? CommandLine, string Directory);

    [LibraryImport("kernel32.dll", EntryPoint = "GetCommandLineW")]
    private static partial nint GetCommandLine();
}
