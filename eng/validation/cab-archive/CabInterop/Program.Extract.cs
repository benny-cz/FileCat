using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal static partial class Program
{
    private sealed record MatrixTool(string Name, string? Executable, bool Present, string? Version,
        string? Sha256);
    private sealed record MatrixExtraction(string Tool, bool Present, bool Applicable, string? Rule,
        string Command, int? ExitCode, int MembersExpected, int MembersEqual, int UnexpectedFiles,
        string Result, string? Detail);
    private sealed record ObservedFile(string Name, long Bytes, string Sha256);

    private static string MatrixMachine() => OperatingSystem.IsWindows() ? "windows-test"
        : OperatingSystem.IsMacOS() ? "macos-test" : "linux-test";

    private static string MatrixCheckout()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FileCat.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Run CabInterop from a source checkout.");
    }

    private static void PrepareMatrixWork(string work, string report, string checkout)
    {
        _ = SourceCommit(checkout);
        string relative = Path.GetRelativePath(checkout, work);
        if (!Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException("The matrix work directory must be outside the repository.");
        if (File.Exists(report) || !Directory.Exists(Path.GetDirectoryName(report)))
            throw new ArgumentException("The report must name a new file within an existing directory.");
        Directory.CreateDirectory(work);
        if (Directory.EnumerateFileSystemEntries(work).Any())
            throw new ArgumentException("The matrix work directory must be empty.");
    }

    private static string FileSha256(string path)
    {
        using var source = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(source));
    }

    private static string? MatrixTablesSha256(string path)
    {
        if (new FileInfo(path).Length > (64L << 20)) return null;
        byte[] bytes = File.ReadAllBytes(path);
        var cabinet = FileCat.Tests.CabTestParser.Parse(bytes);
        int end = cabinet.Folders.Length == 0 ? bytes.Length : cabinet.Folders.Min(folder => folder.Start);
        return Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan(0, end)));
    }

    private static MatrixTool[] MatrixTools()
    {
        string? SystemTool(string name) => OperatingSystem.IsWindows()
            ? Path.Combine(Environment.SystemDirectory, name) : null;
        string? explorer = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory,
            "WindowsPowerShell", "v1.0", "powershell.exe") : null;
        string? bsdtar = OperatingSystem.IsWindows() ? WindowsBsdtar() : FindExtractor("bsdtar");
        string? sevenZip = FindExtractor("7z") ?? FindExtractor("7zz");
        return
        [
            Tool("expand", SystemTool("expand.exe")),
            Tool("extrac32", SystemTool("extrac32.exe")),
            Tool("explorer", explorer, SystemTool("cabview.dll")),
            Tool("bsdtar", bsdtar),
            Tool("7z", sevenZip),
        ];

        static string WindowsBsdtar()
        {
            string? configured = Environment.GetEnvironmentVariable("FILECAT_CAB_BSDTAR");
            if (string.IsNullOrWhiteSpace(configured))
                return Path.Combine(Environment.SystemDirectory, "tar.exe");
            if (!Path.IsPathFullyQualified(configured) ||
                !Path.GetFileName(configured).Equals("bsdtar.exe", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(configured))
                throw new ArgumentException("FILECAT_CAB_BSDTAR must name an existing absolute bsdtar.exe path.");
            return configured;
        }

        static MatrixTool Tool(string name, string? executable, string? fingerprint = null)
        {
            bool present = executable is not null && File.Exists(executable) &&
                (fingerprint is null || File.Exists(fingerprint));
            string? metadata = fingerprint ?? executable;
            if (!present) return new(name, executable, false, null, null);
            string version = OperatingSystem.IsWindows() &&
                !(name == "bsdtar" && Path.GetFileName(executable!).Equals("bsdtar.exe",
                    StringComparison.OrdinalIgnoreCase))
                ? FileVersionInfo.GetVersionInfo(metadata!).FileVersion ??
                    FileVersionInfo.GetVersionInfo(metadata!).ProductVersion ?? "unknown"
                : ExtractorVersion(name, executable!);
            return new(name, executable, true,
                version, FileSha256(metadata!));
        }

        static string ExtractorVersion(string name, string executable)
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, RedirectStandardOutput = true,
                RedirectStandardError = true, CreateNoWindow = true,
            };
            process.StartInfo.ArgumentList.Add(name == "bsdtar" ? "--version" : "-h");
            process.Start();
            string output = process.StandardOutput.ReadToEnd();
            string error = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(10_000))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException($"The {name} version command exceeded 10 seconds.");
            }
            string? version = (output + "\n" + error).Split('\n')
                .Select(line => line.Trim())
                .FirstOrDefault(line => name == "bsdtar" ? line.StartsWith("bsdtar ",
                    StringComparison.OrdinalIgnoreCase) : line.Contains("7-Zip", StringComparison.OrdinalIgnoreCase));
            return version is { Length: > 0 and <= 160 } ? version :
                throw new InvalidDataException($"The {name} version command returned no version line.");
        }
    }

    private static MatrixExtraction[] ExtractAvailable(string id, string cabinet, string expectedFolder,
        string extractionRoot, MatrixTool[] tools, CancellationToken ct)
    {
        var expected = EnumerateFiles(expectedFolder);
        Directory.CreateDirectory(extractionRoot);
        var results = new List<MatrixExtraction>(tools.Length);
        foreach (MatrixTool tool in tools)
        {
            ct.ThrowIfCancellationRequested();
            if (!tool.Present)
            {
                results.Add(new(tool.Name, false, false, null, "", null, expected.Length, 0, 0,
                    "not applicable", "The extractor is absent on this machine."));
                continue;
            }
            string folder = Path.Combine(extractionRoot, Path.GetFileName(cabinet) + "-" + tool.Name);
            if (Directory.Exists(folder)) throw new InvalidOperationException("An extraction folder already exists.");
            Directory.CreateDirectory(folder);
            string command = tool.Name switch
            {
                "expand" => "expand -F:* <cabinet> <folder>",
                "extrac32" => "extrac32 /Y /A /E /L <folder> <cabinet>",
                "explorer" => "Shell.Application.NameSpace(<cabinet>).CopyHere(items, 0x614)",
                "bsdtar" => "bsdtar -xf <cabinet> -C <folder>",
                "7z" => "7z x -y -o<folder> <cabinet>",
                _ => throw new InvalidOperationException("Unknown CAB extractor."),
            };
            try
            {
                (int exit, string stdout, string stderr) = RunExtractor(tool, cabinet, folder,
                    extractionRoot, id == "W-07" ? expected : [],
                    id == "W-18" ? TimeSpan.FromMinutes(60) : TimeSpan.FromMinutes(10), ct);
                ObservedFile[] observed = EnumerateFiles(folder);
                results.Add(CompareExtraction(id, Path.GetFileName(cabinet), tool.Name, command,
                    exit, stdout, stderr, expected, observed, folder,
                    tool.Name == "bsdtar" && OperatingSystem.IsWindows() &&
                        Path.GetFileName(tool.Executable!).Equals("tar.exe", StringComparison.OrdinalIgnoreCase)));
            }
            catch (Exception error) when (error is IOException or TimeoutException or
                System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {
                results.Add(new(tool.Name, true, true, null, command, null, expected.Length, 0, 0,
                    "failed", error.Message));
            }
            finally
            {
                string root = Path.GetFullPath(extractionRoot);
                string target = Path.GetFullPath(folder);
                string relative = Path.GetRelativePath(root, target);
                if (relative == ".." || Path.IsPathRooted(relative) ||
                    relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    throw new InvalidOperationException("The extraction folder escaped its work root.");
                foreach (string file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(target, recursive: true);
            }
        }
        return results.ToArray();
    }

    private static ObservedFile[] EnumerateFiles(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(path => new ObservedFile(Path.GetRelativePath(folder, path).Replace('\\', '/')
                .Normalize(NormalizationForm.FormC),
                new FileInfo(path).Length, FileSha256(path)))
            .OrderBy(file => file.Name, StringComparer.Ordinal).ToArray();

    private static bool ExtractionsPassed(MatrixExtraction[] results) =>
        results.All(result => !result.Present || result.Result is "passed" or "expected difference" or "not applicable") &&
        (!OperatingSystem.IsWindows() || results.All(result => result.Present));

    private static MatrixExtraction[] SkipLargestExtraction(MatrixTool[] tools, int memberCount) =>
        tools.Select(tool => new MatrixExtraction(tool.Name, tool.Present, false, "W-18", "", null,
            memberCount, 0, 0, "not applicable",
            "W-18 extraction is qualified on the Windows writer's copies.")).ToArray();

    private static (int Exit, string Stdout, string Stderr) RunExtractor(MatrixTool tool, string cabinet,
        string folder, string extractionRoot, ObservedFile[] expected, TimeSpan timeout, CancellationToken ct)
    {
        var start = new ProcessStartInfo(tool.Executable!)
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = extractionRoot,
        };
        switch (tool.Name)
        {
            case "expand":
                start.ArgumentList.Add("-F:*");
                start.ArgumentList.Add(cabinet);
                start.ArgumentList.Add(folder);
                break;
            case "extrac32":
                foreach (string part in new[] { "/Y", "/A", "/E", "/L", folder, cabinet })
                    start.ArgumentList.Add(part);
                break;
            case "bsdtar":
                foreach (string part in new[] { "-xf", cabinet, "-C", folder })
                    start.ArgumentList.Add(part);
                break;
            case "7z":
                foreach (string part in new[] { "x", "-y", "-o" + folder, cabinet })
                    start.ArgumentList.Add(part);
                break;
            case "explorer":
                string script = Path.Combine(extractionRoot, "explorer-cab-extract.ps1");
                string names = Path.Combine(extractionRoot, "explorer-expected-names.json");
                File.WriteAllText(script, ExplorerScript, new UTF8Encoding(false));
                File.WriteAllText(names, System.Text.Json.JsonSerializer.Serialize(
                    expected.Select(item => item.Name)), new UTF8Encoding(false));
                foreach (string part in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                    "-File", script, "-Cabinet", cabinet, "-Destination", folder,
                    "-ExpectedNamesFile", names })
                    start.ArgumentList.Add(part);
                break;
            default: throw new InvalidOperationException("Unknown CAB extractor.");
        }
        using var process = Process.Start(start) ??
            throw new IOException($"The {tool.Name} extractor did not start.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(ct);
        Task<string> stderr = process.StandardError.ReadToEndAsync(ct);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        try { process.WaitForExitAsync(deadline.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"{tool.Name} exceeded {timeout}.");
        }
        return (process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    private const string ExplorerScript = """
        param([string]$Cabinet, [string]$Destination, [string]$ExpectedNamesFile)
        $ErrorActionPreference = 'Stop'
        $shell = New-Object -ComObject Shell.Application
        $source = $shell.NameSpace($Cabinet)
        $target = $shell.NameSpace($Destination)
        if ($null -eq $source -or $null -eq $target) { throw 'The CAB namespace did not open.' }
        $items = $source.Items()
        $target.CopyHere($items, 0x614)
        $visible = @{}
        foreach ($item in $items) { $visible[$item.Name] = $true }
        $names = Get-Content -LiteralPath $ExpectedNamesFile -Raw | ConvertFrom-Json
        foreach ($name in $names) {
            if ($visible.ContainsKey($name)) { continue }
            $item = $source.ParseName($name)
            if ($null -ne $item) { $target.CopyHere($item, 0x614) }
        }
        $limit = [DateTime]::UtcNow.AddMinutes(59)
        $last = ''
        $stable = 0
        while ([DateTime]::UtcNow -lt $limit -and $stable -lt 8) {
            Start-Sleep -Milliseconds 250
            $state = (Get-ChildItem -LiteralPath $Destination -File -Force -Recurse |
                ForEach-Object { $_.FullName + ':' + $_.Length }) -join '|'
            if ($state -eq $last) { $stable++ } else { $stable = 0; $last = $state }
        }
        if ($stable -lt 8) { throw 'Explorer extraction did not settle.' }
        $loaded = [Diagnostics.Process]::GetCurrentProcess().Modules |
            Where-Object { $_.ModuleName -ieq 'cabview.dll' }
        if (-not $loaded) { throw 'The CAB handler did not load in this script host.' }
        """;

    private static MatrixExtraction CompareExtraction(string id, string file, string tool, string command,
        int exit, string stdout, string stderr, ObservedFile[] expected, ObservedFile[] observed,
        string destination, bool windowsSystemTar)
    {
        string? rule = null;
        ObservedFile[] applicable = expected;
        if (tool == "extrac32" && id == "W-06")
        {
            applicable = expected.Where(item => destination.Length + item.Name.Length <= 260).ToArray();
            rule = "EX2-14";
        }
        if (windowsSystemTar && id == "W-06")
        {
            applicable = applicable.Where(item => item.Name.All(character => character < 128)).ToArray();
            rule = "EX5-15";
        }
        int equal = 0;
        int unexpected = 0;
        if (tool == "expand" && applicable.Length == 1)
        {
            equal = observed.Count(item => item.Sha256 == applicable[0].Sha256 &&
                item.Bytes == applicable[0].Bytes);
            unexpected = observed.Length - equal;
            rule = "EX5-19";
        }
        else if (tool == "extrac32" && id == "W-06")
        {
            var available = observed.ToList();
            foreach (ObservedFile item in applicable)
            {
                int index = available.FindIndex(candidate => candidate.Sha256 == item.Sha256 &&
                    candidate.Bytes == item.Bytes);
                if (index < 0) continue;
                equal++;
                available.RemoveAt(index);
            }
            unexpected = available.Count;
        }
        else
        {
            string[] names = new string[applicable.Length];
            var seenLeaves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int collision = 0;
            for (int i = 0; i < applicable.Length; i++)
            {
                ObservedFile item = applicable[i];
                string name = tool == "explorer" ? Path.GetFileName(item.Name) : item.Name;
                if (tool == "explorer" && !seenLeaves.Add(name))
                {
                    collision++;
                    name = Path.GetFileNameWithoutExtension(name) + $" ({collision})" +
                        Path.GetExtension(name);
                }
                names[i] = name;
                if (observed.Any(candidate => candidate.Name == name && candidate.Sha256 == item.Sha256 &&
                    candidate.Bytes == item.Bytes)) equal++;
            }
            unexpected = observed.Count(item => !applicable.Where((_, index) => names[index] == item.Name)
                .Any(candidate => candidate.Sha256 == item.Sha256 && candidate.Bytes == item.Bytes) &&
                !(windowsSystemTar && id == "W-06" &&
                    expected.Any(candidate => candidate.Name.Any(character => character >= 128) &&
                        candidate.Sha256 == item.Sha256 && candidate.Bytes == item.Bytes)));
        }
        bool passed = exit == 0 && equal == applicable.Length && unexpected == 0 &&
            observed.Length == applicable.Length;
        bool expectedDifference = false;
        if (!passed && observed.Length == 0 && tool == "explorer" &&
            (id == "W-05" || file is "W-15-rename-empty-folder.cab" or "W-15-only-empty-folder.cab"))
        {
            expectedDifference = exit == 0;
            rule = "EX5-15";
        }
        if (!passed && tool == "extrac32" && id == "W-06" && exit != 0 &&
            equal == applicable.Length && unexpected == 0 && observed.Length == applicable.Length &&
            (stdout.Contains("File name too long", StringComparison.OrdinalIgnoreCase) ||
                stderr.Contains("File name too long", StringComparison.OrdinalIgnoreCase)))
        {
            expectedDifference = true;
            rule = "EX2-14";
        }
        if (!passed && windowsSystemTar && id == "W-06" &&
            exit != 0 && equal == applicable.Length && unexpected == 0 &&
            observed.Length <= expected.Length &&
            stderr.Contains("unreadable filename", StringComparison.OrdinalIgnoreCase))
        {
            expectedDifference = true;
            rule = "EX5-15";
        }
        if (!passed && observed.Length == 0 && tool == "bsdtar" && exit != 0 &&
            file is ("W-10-no-files.cab" or "W-15-no-file-one-folder.cab" or "W-15-rename-empty-folder.cab"))
        {
            string expectedError = file == "W-10-no-files.cab" ? "Truncated CAB header" : "Invalid CAB header";
            expectedDifference = stderr.Contains(expectedError, StringComparison.OrdinalIgnoreCase);
            rule = file == "W-10-no-files.cab" ? "EX6-2" :
                file == "W-15-no-file-one-folder.cab" ? "EX6-3" : "EX5-15";
        }
        string result = passed ? "passed" : expectedDifference ? "expected difference" : "failed";
        string detail = (stdout + "\n" + stderr).Trim();
        if (detail.Length > 2048) detail = detail[..2048];
        return new(tool, true, true, rule, command, exit, applicable.Length, equal, unexpected,
            result, detail);
    }

    private static int ExtractMatrix(string cabinets, string work, string report)
    {
        string checkout = MatrixCheckout();
        PrepareMatrixWork(work, report, checkout);
        if (!Directory.Exists(cabinets)) throw new DirectoryNotFoundException(cabinets);
        using var sourceRecord = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(cabinets,
            "cabinet-source.json")));
        string sourceMachine = sourceRecord.RootElement.GetProperty("machine").GetString()!;
        if (sourceMachine is not ("linux-test" or "macos-test") || !OperatingSystem.IsWindows())
            throw new InvalidDataException("The extract form accepts Linux or macOS cabinets on Windows.");
        MatrixTool[] tools = MatrixTools();
        var results = new List<MatrixCabinet>();
        foreach (string path in Directory.EnumerateFiles(cabinets, "*.cab")
                     .Where(path => !Path.GetFileName(path).StartsWith("W-18-", StringComparison.Ordinal))
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            string expected = path + ".expected";
            if (!Directory.Exists(expected)) throw new InvalidDataException($"Missing expected files for {path}.");
            string file = Path.GetFileName(path);
            string id = file.Split('-', 3) is [var prefix, var number, ..] ? prefix + "-" + number :
                throw new InvalidDataException($"Unexpected CAB matrix file name {file}.");
            ObservedFile[] members = EnumerateFiles(expected);
            MatrixExtraction[] extractions = ExtractAvailable(id, path, expected, work, tools,
                CancellationToken.None);
            results.Add(new(id, file, new FileInfo(path).Length, FileSha256(path), MatrixTablesSha256(path),
                members.Select(item => new MatrixMember(item.Name, item.Bytes, item.Sha256)).ToArray(),
                extractions, ExtractionsPassed(extractions) ? "passed" : "failed"));
        }
        WriteMatrixReport(report, checkout, tools, results, "extract", sourceMachine);
        Console.WriteLine(report);
        return results.All(result => result.Result == "passed") ? 0 : 1;
    }
}
