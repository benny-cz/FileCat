using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using FileCat.Archives.Cab;
using FileCat.Tests;

internal static partial class Program
{
    [SupportedOSPlatform("windows")]
    private static int MakeMsi(string work)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("make-msi requires Windows Installer automation.");
        var checkout = new DirectoryInfo(AppContext.BaseDirectory);
        while (checkout is not null && !File.Exists(Path.Combine(checkout.FullName, "FileCat.slnx"))) checkout = checkout.Parent;
        if (checkout is not null)
        {
            string relative = Path.GetRelativePath(checkout.FullName, work);
            if (!Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new ArgumentException("The fixture work directory must be outside the repository.");
        }
        Directory.CreateDirectory(work);
        if (Directory.EnumerateFileSystemEntries(work).Any())
            throw new ArgumentException("The fixture work directory must be empty.");
        string output = Directory.CreateDirectory(Path.Combine(work, "fixtures")).FullName;
        string package = Path.Combine(output, "FileCat.Cab.Installer.msi");
        string external = Path.Combine(output, "FCEXT1.CAB");
        string sampleInput = Path.Combine(work, "sample.cab");
        File.WriteAllBytes(sampleInput, new CabTestBuilder()
            .AddFolder(0, CabTestBuilder.Block.Stored([1, 2, 3, 4, 5, 6]))
            .AddFile("FileKeyAlpha", 0, 0, 3).AddFile("filekeybeta", 0, 3, 3).Build());
        File.WriteAllBytes(external, new CabTestBuilder()
            .AddFolder(0, CabTestBuilder.Block.Stored([7, 8, 9, 10, 11, 12]))
            .AddFile("FileKeyGamma", 0, 0, 3).AddFile("FileKeyDelta", 0, 3, 3).Build());

        Type type = Type.GetTypeFromProgID("WindowsInstaller.Installer") ??
            throw new InvalidOperationException("Windows Installer automation is unavailable.");
        object installerObject = Activator.CreateInstance(type) ??
            throw new InvalidOperationException("Windows Installer automation did not start.");
        try
        {
            dynamic installer = installerObject;
            dynamic database = installer.OpenDatabase(package, 3);
            try
            {
                Execute(database, "CREATE TABLE `Media` (`DiskId` SHORT NOT NULL, `LastSequence` LONG, `DiskPrompt` CHAR(64), `Cabinet` CHAR(255), `VolumeLabel` CHAR(32), `Source` CHAR(72) PRIMARY KEY `DiskId`)");
                Execute(database, "CREATE TABLE `File` (`File` CHAR(72) NOT NULL, `Component_` CHAR(72), `FileName` CHAR(255), `FileSize` LONG, `Version` CHAR(72), `Language` CHAR(20), `Attributes` SHORT, `Sequence` SHORT PRIMARY KEY `File`)");
                Execute(database, "INSERT INTO `Media` (`DiskId`, `LastSequence`, `Cabinet`) VALUES (1, 2, '#sample.cab')");
                Execute(database, "INSERT INTO `Media` (`DiskId`, `LastSequence`, `Cabinet`) VALUES (2, 3, 'FCEXT1.CAB')");
                Execute(database, "INSERT INTO `File` (`File`, `Component_`, `FileName`, `FileSize`, `Attributes`, `Sequence`) VALUES ('FileKeyAlpha', 'A', 'a.txt', 3, 0, 1)");
                Execute(database, "INSERT INTO `File` (`File`, `Component_`, `FileName`, `FileSize`, `Attributes`, `Sequence`) VALUES ('filekeybeta', 'A', 'b.txt', 3, 0, 2)");
                Execute(database, "INSERT INTO `File` (`File`, `Component_`, `FileName`, `FileSize`, `Attributes`, `Sequence`) VALUES ('FileKeyGamma', 'A', 'c.txt', 3, 0, 3)");
                dynamic view = database.OpenView("INSERT INTO `_Streams` (`Name`, `Data`) VALUES (?, ?)");
                try
                {
                    dynamic record = installer.CreateRecord(2);
                    record.StringData[1] = "sample.cab";
                    record.SetStream(2, sampleInput);
                    view.Execute(record);
                    Marshal.FinalReleaseComObject(record);
                }
                finally { view.Close(); Marshal.FinalReleaseComObject(view); }
                database.Commit();
            }
            finally { Marshal.FinalReleaseComObject(database); }
        }
        catch (COMException error)
        {
            throw new InvalidDataException($"Windows Installer automation failed: {error.Message}", error);
        }
        finally { Marshal.FinalReleaseComObject(installerObject); }

        // Windows Installer stamps the root storage's FILETIME on Commit. The fixture does not
        // use that time, so clear its two directory fields to make the bytes reproducible.
        byte[] packageBytes = File.ReadAllBytes(package);
        int shift = BinaryPrimitives.ReadUInt16LittleEndian(packageBytes.AsSpan(30));
        uint firstDirectory = BinaryPrimitives.ReadUInt32LittleEndian(packageBytes.AsSpan(48));
        long rootAt = ((long)firstDirectory + 1) << shift;
        if (shift is not (9 or 12) || rootAt < 0 || rootAt > packageBytes.Length - 128 ||
            packageBytes[rootAt + 66] != 5)
            throw new InvalidDataException("The generated installer has no root directory entry to normalize.");
        packageBytes.AsSpan(checked((int)rootAt + 100), 16).Clear();
        File.WriteAllBytes(package, packageBytes);

        string[] inventory;
        using (var stream = File.OpenRead(package))
        using (var file = CompoundFileReader.Open(new CabStreamSource(stream),
                   new HostBudget(stream.Length), CancellationToken.None))
        {
            inventory = file.RootStreams.Select(item => MsiCabinetIndex.DecodeStreamName(item.RawName, out _))
                .Order(StringComparer.Ordinal).ToArray();
            string[] expected = ["File", "Media", "_Columns", "_StringData", "_StringPool", "_Tables", "sample.cab"];
            Array.Sort(expected, StringComparer.Ordinal);
            if (!inventory.SequenceEqual(expected))
                throw new InvalidDataException("The installer stream inventory differed: " + string.Join(", ", inventory));
            if (!new[] { "FCEXT1.CAB" }.SequenceEqual(MsiCabinetIndex.ExternalCabinets(file, CancellationToken.None) ?? []))
                throw new InvalidDataException("The installer Media table did not name FCEXT1.CAB.");
        }

        string recordPath = Path.Combine(output, "FileCat.Cab.Installer.json");
        var recordData = new
        {
            Schema = "filecat-cab-installer/1",
            WindowsBuild = WindowsBuild(),
            MsiDll = Tool.Read(Path.Combine(Environment.SystemDirectory, "msi.dll")),
            Streams = inventory,
            Normalization = "Root directory creation and modification FILETIME fields cleared after Commit",
            Files = new[] { package, external }.Select(path => new
            {
                Name = Path.GetFileName(path), Length = new FileInfo(path).Length,
                Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant(),
            }).ToArray(),
            EmbeddedCabinetSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(sampleInput))).ToLowerInvariant(),
        };
        File.WriteAllText(recordPath, JsonSerializer.Serialize(recordData, new JsonSerializerOptions
        {
            WriteIndented = true, NewLine = "\n", PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        }) + "\n");
        Console.WriteLine(recordPath);
        return 0;
    }

    [SupportedOSPlatform("windows")]
    private static void Execute(dynamic database, string sql)
    {
        dynamic view = database.OpenView(sql);
        try { view.Execute(null); }
        finally { view.Close(); Marshal.FinalReleaseComObject(view); }
    }
}
