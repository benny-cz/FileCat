using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FileCat.Tests;
using Microsoft.Win32;
using Cabinet = FileCat.Tests.CabTestParser.Cabinet;
using Input = FileCat.Tests.CabFixtureInputs.Input;
using Recipe = FileCat.Tests.CabFixtureRecipes.Recipe;

internal static partial class Program
{
    private sealed record Tool(string File, string Version, string Sha256)
    {
        internal static Tool Read(string path) => new(Path.GetFileName(path), FileVersionInfo.GetVersionInfo(path).FileVersion ?? "", Hash(path));
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args is ["read", "--work", var scratch, "--report", var report])
                return ReadCorpus(Path.GetFullPath(scratch), Path.GetFullPath(report));
            if (args is ["write", "--work", var writeWork, "--report", var writeReport])
                return WriteMatrix(Path.GetFullPath(writeWork), Path.GetFullPath(writeReport));
            if (args is ["extract", "--cabinets", var cabinets, "--work", var extractWork,
                    "--report", var extractReport])
                return ExtractMatrix(Path.GetFullPath(cabinets), Path.GetFullPath(extractWork),
                    Path.GetFullPath(extractReport));
            if (args.Length >= 5 && args[0] == "compare" && args[1] == "--reports" &&
                args[^2] == "--report")
                return CompareMatrix(args[2..^2].Select(Path.GetFullPath).ToArray(),
                    Path.GetFullPath(args[^1]));
            if (args is ["make-msi", "--work", var msiWork])
            {
                if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("make-msi requires Windows.");
                return MakeMsi(Path.GetFullPath(msiWork));
            }
            if (args is not ["make-fixtures", "--work", var work])
                throw new ArgumentException("Use make-fixtures, make-msi, read, write, extract, or compare with the arguments documented in TESTS.md §7.4.");
            if (!OperatingSystem.IsWindows())
                throw new InvalidOperationException("make-fixtures requires the pinned Windows cabinet tools.");
            Console.WriteLine(MakeFixtures(Path.GetFullPath(work)));
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or InvalidDataException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    [SupportedOSPlatform("windows")]
    private static string MakeFixtures(string work)
    {
        string system = Environment.SystemDirectory;
        string makecab = Path.Combine(system, "makecab.exe");
        string cabinetDll = Path.Combine(system, "cabinet.dll");
        Tool makecabPin = Tool.Read(makecab), cabinetPin = Tool.Read(cabinetDll);
        if (makecabPin.Sha256 != CabFixtureRecipes.MakeCabHash || cabinetPin.Sha256 != CabFixtureRecipes.CabinetDllHash)
            throw new InvalidDataException($"Unexpected reference binaries. makecab.exe {makecabPin.Sha256}, cabinet.dll {cabinetPin.Sha256}.");
        string expand = Path.Combine(system, "expand.exe"), extrac = Path.Combine(system, "extrac32.exe");
        var checkout = new DirectoryInfo(AppContext.BaseDirectory);
        while (checkout is not null && !File.Exists(Path.Combine(checkout.FullName, "FileCat.slnx"))) checkout = checkout.Parent;
        if (checkout is not null)
        {
            string relative = Path.GetRelativePath(checkout.FullName, work);
            if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new ArgumentException("The fixture work directory must be outside the repository.");
        }
        Directory.CreateDirectory(work);
        if (Directory.EnumerateFileSystemEntries(work).Any()) throw new ArgumentException("The fixture work directory must be empty.");
        string inputDir = Directory.CreateDirectory(Path.Combine(work, "in")).FullName;
        string output = Directory.CreateDirectory(Path.Combine(work, "fixtures")).FullName;
        var inputs = CabFixtureInputs.All();
        var byInputName = inputs.ToDictionary(input => input.Name, StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            string path = Path.Combine(inputDir, input.Name);
            File.WriteAllBytes(path, input.Bytes);
            File.SetLastWriteTimeUtc(path, CabFixtureInputs.ModifiedUtc);
            File.SetAttributes(path, input.Attributes);
        }

        List<object> recipes = [];
        List<object> pins = [];
        foreach (var recipe in CabFixtureRecipes.All())
        {
            string ddf = Path.Combine(work, recipe.Id + ".ddf");
            File.WriteAllText(ddf, recipe.Directive(inputDir, output), recipe.FileEncoding ?? Encoding.ASCII);
            Run(work, makecab, "/F", ddf);
            var files = Enumerable.Range(1, recipe.Cabinets).Select(index => Path.Combine(output, recipe.FileName(index))).ToArray();
            if (recipe.IsSet && File.Exists(Path.Combine(output, recipe.FileName(recipe.Cabinets + 1))))
                throw Refusal(recipe, "The cabinet count differs from the pin.");
            var cabinets = files.Select(file => CabTestParser.Parse(File.ReadAllBytes(file))).ToArray();
            var placements = recipe.Files.OfType<CabFixtureRecipes.Placement>().ToArray();
            CabFixtureRecipes.ValidateLayout(recipe, cabinets);
            if (!recipe.IsSet)
            {
                var namesAndLengths = placements.Select(placement => (placement.Name, (uint)byInputName[placement.Input].Bytes.Length));
                if (!namesAndLengths.SequenceEqual(cabinets[0].Entries.Select(entry => (entry.TextName, entry.Length))))
                    throw Refusal(recipe, "Names, occurrence order or file lengths differ from the recipe.");
            }
            string extracted = Directory.CreateDirectory(Path.Combine(work, "verify-" + recipe.Id)).FullName;
            if (recipe.IsSet)
                Run(work, extrac, "/Y", "/A", "/E", "/L", extracted, files[0]);
            else if (recipe.Id == "OnlyEmpty")
                Run(work, extrac, "/Y", "/E", "/L", extracted, files[0]);
            else
                Run(work, expand, "-F:*", files[0], extracted);
            VerifyExtraction(recipe, extracted, placements, byInputName);
            recipes.Add(new { recipe.Id, recipe.Template, Directive = recipe.Directive("<in>", "<out>") });
            for (int i = 0; i < files.Length; i++)
                pins.Add(Pin(recipe, files[i], cabinets[i], placements, byInputName));
        }

        var data = new
        {
            Schema = "filecat-cab-fixtures/1",
            WindowsBuild = WindowsBuild(),
            Tools = new[] { makecabPin, cabinetPin, Tool.Read(expand), Tool.Read(extrac) },
            Inputs = inputs.Select(input => new { Id = $"I{input.Number}", input.Name, Length = input.Bytes.Length, input.Sha256 }).ToArray(),
            Recipes = recipes,
            Cabinets = pins,
        };
        string record = Path.Combine(output, "FileCat.Cab.json");
        File.WriteAllText(record, JsonSerializer.Serialize(data, new JsonSerializerOptions
        {
            WriteIndented = true, NewLine = "\n", PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        }) + "\n", new UTF8Encoding(false));
        return record;
    }

    [SupportedOSPlatform("windows")]
    private static string WindowsBuild()
    {
        var version = Environment.OSVersion.Version;
        var revision = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", 0);
        return FormattableString.Invariant($"{version.Major}.{version.Minor}.{version.Build}.{revision}");
    }

    private static void VerifyExtraction(Recipe recipe, string folder, CabFixtureRecipes.Placement[] placements,
        Dictionary<string, Input> inputs)
    {
        var unique = placements.DistinctBy(placement => placement.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var placement in unique)
        {
            string extracted = Path.Combine(folder, placement.Name);
            if (!File.Exists(extracted) || Hash(extracted) != inputs[placement.Input].Sha256)
                throw Refusal(recipe, $"The Windows extractor did not reproduce the expected bytes of {placement.Name}.");
        }
        if (Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Count() != unique.Length)
            throw Refusal(recipe, "The Windows extractor wrote an unexpected number of files.");
    }

    private static object Pin(Recipe recipe, string path, Cabinet cabinet, CabFixtureRecipes.Placement[] placements,
        Dictionary<string, Input> inputs)
    {
        if (new FileInfo(path).Length != cabinet.Header.CabinetLength)
            throw Refusal(recipe, "The physical and declared cabinet lengths differ.");
        var inputByEntry = recipe.IsSet ? placements.ToDictionary(placement => placement.Name, placement => inputs[placement.Input]) : null;
        return new
        {
            Recipe = recipe.Id, Name = Path.GetFileName(path), Length = cabinet.Header.CabinetLength, Sha256 = Hash(path),
            cabinet.Header, cabinet.TablesBytes,
            Folders = cabinet.Folders.Select(folder => new
            {
                folder.Start, TypeCompress = folder.Method, BlockCount = folder.Blocks.Length,
                PlainBytes = folder.Blocks.Sum(block => block.Plain), DataBytes = folder.Blocks.Sum(block => block.TotalBytes),
                PayloadBytes = folder.Blocks.Sum(block => block.Packed), ZeroChecksums = folder.Blocks.Count(block => block.Checksum == 0),
            }).ToArray(),
            Files = cabinet.Entries.Select((entry, index) => new
            {
                NameBytes = Convert.ToHexStringLower(entry.Name), entry.Length, entry.Offset, entry.Folder, entry.Date,
                entry.Time, entry.Attributes, (inputByEntry is null ? inputs[placements[index].Input] : inputByEntry[entry.TextName]).Sha256,
            }).ToArray(),
        };
    }

    private static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }

    private static InvalidDataException Refusal(Recipe recipe, string message) => new($"M:{recipe.Id} {message}");

    private static void Run(string work, string tool, params string[] args)
    {
        var start = new ProcessStartInfo(tool)
        {
            WorkingDirectory = work, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in args) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException($"Could not start {Path.GetFileName(tool)}.");
        process.StandardInput.Close();
        var errors = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        string error = errors.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
            throw new IOException($"{Path.GetFileName(tool)} exited with code {process.ExitCode}.\n{output}{error}");
    }
}
