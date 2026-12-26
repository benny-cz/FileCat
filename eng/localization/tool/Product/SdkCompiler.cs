using System.Diagnostics;
using System.Runtime.Loader;

namespace FileCat.Localization.Tool;

/// <summary>
/// The C# compiler of the SDK that <c>global.json</c> selects (<c>CONVERSION_RULES.md</c> §8.1). The tool ships none and
/// references that one: a verb that reads product source calls <see cref="Load"/> before it enters code that names a type of
/// the compiler, and every other verb runs without it.
/// </summary>
internal static class SdkCompiler
{
    private const string Host = "dotnet";
    private const string CSharp = "Microsoft.CodeAnalysis.CSharp.dll";

    private static readonly Lock s_gate = new();
    private static bool s_loaded;

    /// <exception cref="ToolFailure">The SDK's compiler is not where the running <c>dotnet</c> has its SDKs.</exception>
    public static void Load(Repository repository)
    {
        lock (s_gate)
        {
            if (s_loaded) return;
            string folder = Folder(HostFolder(Environment.ProcessPath, Environment.GetEnvironmentVariable), repository.Root);
            AssemblyLoadContext.Default.Resolving += (context, name) =>
                Path.Combine(folder, name.Name + ".dll") is var path && File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
            s_loaded = true;
        }
    }

    /// <summary>The folder of the running <c>dotnet</c>; for a program with its own host, such as a test, the installed one.</summary>
    public static string HostFolder(string? processPath, Func<string, string?> variable)
    {
        if (processPath is not null && Path.GetFileNameWithoutExtension(processPath) == Host) return Path.GetDirectoryName(processPath)!;
        if (variable("DOTNET_ROOT") is { Length: > 0 } root) return root;
        string name = OperatingSystem.IsWindows() ? Host + ".exe" : Host;
        foreach (string folder in (variable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string path = Path.Combine(folder, name);
            if (File.Exists(path)) return Path.GetDirectoryName(File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path)!;
        }
        throw new ToolFailure($"L10N-SDK: {name}");
    }

    /// <exception cref="ToolFailure">There is no compiler in that SDK's folder. The message names the folder.</exception>
    public static string Folder(string hostFolder, string repository)
    {
        string folder = Path.Combine(hostFolder, "sdk", Version(hostFolder, repository), "Roslyn", "bincore");
        return File.Exists(Path.Combine(folder, CSharp)) ? folder : throw new ToolFailure($"L10N-SDK: {folder}");
    }

    private static string Version(string hostFolder, string repository)
    {
        var start = new ProcessStartInfo(Path.Combine(hostFolder, Host), "--version")
        {
            WorkingDirectory = repository, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        try
        {
            using var process = Process.Start(start)!;
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            string version = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit();
            if (process.ExitCode == 0 && version.Length > 0) return version;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // There is no such program.
        }
        throw new ToolFailure($"L10N-SDK: {Path.Combine(hostFolder, "sdk")}");
    }
}
