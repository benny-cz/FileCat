using System.ComponentModel;
using System.Diagnostics;

namespace FileCat.Localization.Tests.Support;

/// <summary>A script of the repository, started as a person or CI starts it.</summary>
internal static class PowerShellScript
{
    /// <summary>Runs it; without PowerShell 7 the test is skipped.</summary>
    /// <param name="script">Its path in the repository.</param>
    /// <returns>Its exit code, and what it wrote as output and as errors.</returns>
    public static (int Exit, string Said) Run(string script, params IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo("pwsh", ["-NoProfile", "-File", Path.Combine([NativeCompiler.Root, .. script.Split('/')]), .. arguments])
        {
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        };
        Process process;
        try { process = Process.Start(start)!; }
        catch (Win32Exception) { Assert.Skip("PowerShell 7 is not installed here."); throw; }
        using (process)
        {
            var errors = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            string said = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, said + errors.Result);
        }
    }
}
