using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using FileCat.Core.Localization;

namespace FileCat.Localization.Tests.Support;

/// <summary>Runs <c>tests/FileCat.Localization.Probe</c>, whose process is no test host, and reads what it prints about itself.</summary>
internal static class ProbeProcess
{
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(1);

    /// <summary>The child gets the environment of the tests without the language that <c>tests/PinUiLanguage.cs</c> has put there.</summary>
    public static JsonObject Run(string[] arguments, params (string Name, string? Value)[] environment) =>
        RunPinned(arguments, [(LanguageSelection.EnvironmentVariable, null), .. environment]);

    /// <summary>The child gets the environment of the tests, as every other program that a test starts.</summary>
    public static JsonObject RunPinned(string[] arguments, params (string Name, string? Value)[] environment) =>
        JsonNode.Parse(OutputOf(arguments, environment))!.AsObject();

    /// <summary>The bytes that the child has written into a pipe.</summary>
    public static byte[] OutputOf(string[] arguments, params (string Name, string? Value)[] environment)
    {
        string runtimes = new DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory()).Parent!.Parent!.Parent!.FullName;
        var start = new ProcessStartInfo(Path.Combine(runtimes, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"), [ProjectOutput.Probe, .. arguments])
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var (name, value) in environment) start.Environment[name] = value;

        using var process = Process.Start(start)!;
        using var output = new MemoryStream();
        var (read, error) = (process.StandardOutput.BaseStream.CopyToAsync(output), process.StandardError.ReadToEndAsync());
        if (!process.WaitForExit(Longest))
        {
            process.Kill();
            Assert.Fail($"The probe did not end within {Longest}.");
        }
        Assert.True(process.ExitCode == 0, $"The probe ended with {process.ExitCode}: {error.Result}");
        read.Wait(Longest);
        return output.ToArray();
    }
}
