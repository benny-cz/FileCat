extern alias tool;

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests.Support;

/// <summary>What a program ended with and wrote, the output as it came through the pipes.</summary>
internal sealed record NativeRun(int ExitCode, byte[] Output, byte[] Error)
{
    /// <summary>The output in UTF-8; what is none fails the test.</summary>
    public string Text => Strict.GetString(Output);

    /// <summary>The same of standard error.</summary>
    public string ErrorText => Strict.GetString(Error);

    private static UTF8Encoding Strict { get; } = new(false, throwOnInvalidBytes: true);
}

/// <summary>Compiles a C or C++ source as the product's build does: with its compiler and the options that its build file names.</summary>
internal static partial class NativeCompiler
{
    public const string WindowsBuild = "eng/Build-PrivilegedBootstrap.ps1", LinuxBuild = "eng/package-terminal-linux.sh", MacBuild = "eng/package-terminal-macos.sh";
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(5);

    /// <summary>The checkout that these tests are built from.</summary>
    public static string Root { get; } = Repository.FindRoot(AppContext.BaseDirectory)!;

    /// <summary>Builds a program, or fails the test with what the compiler says or with what is missing here.</summary>
    /// <param name="folder">Where <c>filecat_text.h</c> lies; the program and the compiler's own files go there too.</param>
    /// <param name="link">For Windows: the libraries and the linker's options.</param>
    /// <returns>The path of the program.</returns>
    public static string Build(string source, string folder, string name, string[] definitions, string link = "")
    {
        string program = Path.Combine(folder, OperatingSystem.IsWindows() ? name + ".exe" : name);
        var run = OperatingSystem.IsWindows() ? BuildForWindows() : BuildForUnix();
        Assert.True(run.ExitCode == 0 && File.Exists(program), $"{Path.GetFileName(source)} does not compile:\n{Encoding.Latin1.GetString(run.Output)}{Encoding.Latin1.GetString(run.Error)}");
        return program;

        NativeRun BuildForWindows()
        {
            string finder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe");
            string installation = File.Exists(finder) ? Run(finder, ["-latest", "-products", "*", "-property", "installationPath"]).Text.Trim() : "";
            Assert.True(installation.Length > 0, "The test compiles FileCat's native programs: install the Visual Studio C++ tools and the Windows SDK.");
            string architecture = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "amd64";
            string options = string.Join(' ', definitions.Select(d => "/D" + d).Prepend(OptionsIn(WindowsBuild, WindowsOptions)));
            string commands = Path.Combine(folder, name + ".cmd");
            // The source is C++ as the product's programs are, whatever its file name says.
            File.WriteAllText(commands, $"""
                @echo off
                call "{installation}\Common7\Tools\VsDevCmd.bat" -arch={architecture} -host_arch={architecture} >nul
                if errorlevel 1 exit /b 1
                set VSLANG=1033
                cl.exe /nologo {options} /TP /I "{folder}" /Fo"{Path.Combine(folder, name)}.obj" /Fe"{program}" "{source}" /link /INCREMENTAL:NO {link}
                """.ReplaceLineEndings("\r\n"));
            return Run(Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/d", "/c", commands]);
        }

        NativeRun BuildForUnix()
        {
            // Position-independent code and hardening are the package's; what the compiler accepts is decided by the rest.
            string[] options = [.. OptionsIn(OperatingSystem.IsMacOS() ? MacBuild : LinuxBuild, UnixOptions).Split(' ')];
            string compiler = Environment.GetEnvironmentVariable("CC") is { Length: > 0 } own ? own : "cc";
            // As the package does. Without it the linker of an older Xcode meets the SDK of newer command line tools, which it cannot read.
            string[] sdk = OperatingSystem.IsMacOS() ? ["-isysroot", Run("/usr/bin/xcrun", ["--sdk", "macosx", "--show-sdk-path"]).Text.Trim()] : [];
            try { return Run(compiler, [.. options, .. sdk, .. definitions.Select(d => "-D" + d), "-I", folder, source, "-o", program]); }
            catch (System.ComponentModel.Win32Exception) { throw new InvalidOperationException($"The test compiles FileCat's native programs: install a C compiler ({compiler})."); }
        }
    }

    /// <summary>What a build file says once.</summary>
    public static string OptionsIn(string buildFile, Regex form)
    {
        var found = form.Matches(File.ReadAllText(Path.Combine(Root, buildFile)));
        Assert.True(found.Count == 1, $"{buildFile} has {found.Count} lines of the form {form}.");
        return found[0].Groups[1].Value;
    }

    public static NativeRun Run(string program, IEnumerable<string> arguments, params (string Name, string? Value)[] environment) =>
        Run(new ProcessStartInfo(program, arguments), environment);

    /// <summary>Runs a program of Windows with a command line that it splits itself.</summary>
    public static NativeRun RunLine(string program, string commandLine) => Run(new ProcessStartInfo(program, commandLine), []);

    private static NativeRun Run(ProcessStartInfo start, (string Name, string? Value)[] environment)
    {
        (start.UseShellExecute, start.CreateNoWindow, start.RedirectStandardOutput, start.RedirectStandardError) = (false, true, true, true);
        string program = start.FileName;
        foreach (var (name, value) in environment) start.Environment[name] = value;
        using var process = Process.Start(start)!;
        using var output = new MemoryStream();
        using var error = new MemoryStream();
        var read = Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(output), process.StandardError.BaseStream.CopyToAsync(error));
        if (!process.WaitForExit(Longest))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"{Path.GetFileName(program)} did not end within {Longest}.");
        }
        read.Wait(Longest);
        return new NativeRun(process.ExitCode, output.ToArray(), error.ToArray());
    }

    [GeneratedRegex(@"^\$CompilerOptions = '([^'\r\n]+)'", RegexOptions.Multiline)]
    private static partial Regex WindowsOptions { get; }

    [GeneratedRegex(@" (-std=c11 -O2 -Wall -Wextra -Werror)(?= )")]
    private static partial Regex UnixOptions { get; }
}
