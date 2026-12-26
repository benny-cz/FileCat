using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using FileCat.Tests;

internal static partial class Program
{
    private static int ReadCorpus(string work, string report)
    {
        var checkout = new DirectoryInfo(AppContext.BaseDirectory);
        while (checkout is not null && !File.Exists(Path.Combine(checkout.FullName, "FileCat.slnx"))) checkout = checkout.Parent;
        if (checkout is null) throw new InvalidOperationException("Run the corpus tool from a source checkout.");
        string relative = Path.GetRelativePath(checkout.FullName, work);
        if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException("The corpus work directory must be outside the repository.");
        if (File.Exists(report) || !Directory.Exists(Path.GetDirectoryName(report)))
            throw new ArgumentException("The report must name a new file within an existing directory.");
        Directory.CreateDirectory(work);
        if (Directory.EnumerateFileSystemEntries(work).Any()) throw new ArgumentException("The corpus work directory must be empty.");
        string fixtures = Path.Combine(checkout.FullName, "tests", "FileCat.Core.Tests", "TestData", "Archives");
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += Stop;
        try
        {
            var cases = CabReadCorpus.Cases(fixtures, work).ToArray();
            var results = cases.Select(test => CabReadCorpus.Read(test, work, cancel.Token)).ToArray();
            var checks = CrossCheck(cases, work, cancel.Token);
            int passed = results.Count(entry => entry.Result == "passed");
            using var output = new FileStream(report, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            JsonSerializer.Serialize(output, new
            {
                schema = "filecat-cab-interop/1",
                machine = OperatingSystem.IsWindows() ? "windows-test" : OperatingSystem.IsMacOS() ? "macos-test" : "linux-test",
                os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                commit = SourceCommit(checkout.FullName),
                tools = checks.Tools,
                crossChecks = checks.Cases,
                cabinets = results,
                summary = new { passed, failed = results.Length - passed },
            }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            Console.WriteLine(report);
            return passed == results.Length ? 0 : 1;
        }
        finally { Console.CancelKeyPress -= Stop; }

        void Stop(object? sender, ConsoleCancelEventArgs args)
        {
            args.Cancel = true;
            cancel.Cancel();
        }
    }

    private sealed record CrossCheckResult(object[] Tools, object[] Cases);

    private static CrossCheckResult CrossCheck(CabReadCorpus.Case[] cases, string work, CancellationToken ct)
    {
        var tools = new List<object>();
        var checks = new List<object>();
        foreach (string program in new[] { "bsdtar", "7z" })
        {
            string? executable = FindExtractor(program);
            if (executable is null)
            {
                tools.Add(new { name = program, available = false });
                continue;
            }
            string version = program == "7z" ? FileVersionInfo.GetVersionInfo(executable).FileVersion ?? "unknown"
                : RunVersion(executable);
            using var binary = File.OpenRead(executable);
            string digest = Convert.ToHexStringLower(SHA256.HashData(binary));
            tools.Add(new { name = program, available = true, version, sha256 = digest });
            foreach (var test in cases.Where(test => int.TryParse(test.Id.AsSpan(2), out int number) && number is >= 1 and <= 14))
            {
                ct.ThrowIfCancellationRequested();
                string directory = Directory.CreateDirectory(Path.Combine(work, "cross-check", program, test.Id)).FullName;
                var start = new ProcessStartInfo(executable)
                {
                    WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true,
                    UseShellExecute = false, CreateNoWindow = true,
                };
                if (program == "bsdtar")
                {
                    start.ArgumentList.Add("-xf"); start.ArgumentList.Add(test.Path);
                    start.ArgumentList.Add("-C"); start.ArgumentList.Add(directory);
                }
                else
                {
                    start.ArgumentList.Add("x"); start.ArgumentList.Add("-y");
                    start.ArgumentList.Add("-o" + directory); start.ArgumentList.Add(test.Path);
                }
                using var process = Process.Start(start) ?? throw new IOException("A cabinet cross-check extractor did not start.");
                var stdout = process.StandardOutput.ReadToEndAsync(ct);
                var stderr = process.StandardError.ReadToEndAsync(ct);
                process.WaitForExit();
                string toolOutput = stdout.GetAwaiter().GetResult();
                string toolError = stderr.GetAwaiter().GetResult();
                var extracted = new Dictionary<string, string>(StringComparer.Ordinal);
                var unreadable = new List<string>();
                foreach (string path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                {
                    string name = Path.GetRelativePath(directory, path).Replace('\\', '/');
                    try
                    {
                        string hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
                        if (!extracted.TryAdd(name, hash)) unreadable.Add(name);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        // An extractor may emit raw filename bytes that the runtime cannot reopen
                        // after decoding the directory entry. Keep the independent mismatch in the report.
                        unreadable.Add(name);
                    }
                }
                string[] missing = test.Members.Select(member => member.Name).Distinct(StringComparer.Ordinal)
                    .Where(name => !extracted.ContainsKey(name)).ToArray();
                string[] different = test.Members.GroupBy(member => member.Name, StringComparer.Ordinal)
                    .Where(group => extracted.TryGetValue(group.Key, out string? actual) &&
                                    !group.Any(member => member.Sha256 == actual))
                    .Select(group => group.Key).ToArray();
                string[] extra = extracted.Keys.Except(test.Members.Select(member => member.Name), StringComparer.Ordinal).ToArray();
                int collapsedDuplicates = test.Members.Count - test.Members.Select(member => member.Name)
                    .Distinct(StringComparer.Ordinal).Count();
                checks.Add(new { tool = program, test.Id, exitCode = process.ExitCode, matched = process.ExitCode == 0 &&
                    collapsedDuplicates == 0 && missing.Length == 0 && different.Length == 0 && extra.Length == 0 && unreadable.Count == 0,
                    collapsedDuplicates, missing, different, extra, unreadable,
                    output = toolOutput.Length <= 2048 ? toolOutput : toolOutput[..2048],
                    error = toolError.Length <= 2048 ? toolError : toolError[..2048] });
            }
        }
        return new(tools.ToArray(), checks.ToArray());
    }

    private static string? FindExtractor(string name)
    {
        string executable = OperatingSystem.IsWindows() ? name + ".exe" : name;
        var locations = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(value => value.Length != 0).Select(value => Path.Combine(value, executable));
        if (OperatingSystem.IsWindows() && name == "7z")
            locations = locations.Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "7-Zip", executable));
        return locations.FirstOrDefault(File.Exists);
    }

    private static string RunVersion(string executable)
    {
        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        start.ArgumentList.Add("--version");
        using var process = Process.Start(start) ?? throw new IOException("The extractor version command did not start.");
        string line = process.StandardOutput.ReadLine() ?? "unknown";
        process.WaitForExit();
        return line;
    }

    private static string SourceCommit(string checkout)
    {
        if (Environment.GetEnvironmentVariable("FILECAT_CAB_TEST_COMMIT") is { Length: 40 } sealedCommit &&
            sealedCommit.All(Uri.IsHexDigit)) return sealedCommit.ToLowerInvariant();
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = checkout, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        start.ArgumentList.Add("rev-parse");
        start.ArgumentList.Add("HEAD");
        using var process = Process.Start(start) ?? throw new IOException("Git did not start.");
        string commit = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        return process.ExitCode == 0 && commit.Length == 40 ? commit : throw new IOException("The tested source commit could not be read.");
    }
}
