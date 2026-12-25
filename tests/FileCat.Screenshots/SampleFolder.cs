using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Screenshots;

/// <summary>
/// The folder that a sweep shows (docs/design/localization/TESTS.md §5.1): the same names, sizes and times in every
/// language and on every machine, which is what makes two reports comparable.
/// </summary>
internal static class SampleFolder
{
    private const long SparseFrom = 1 << 20;

    public static readonly DateTime FolderTime = new(2026, 3, 1, 9, 30, 0, DateTimeKind.Local);

    public static IReadOnlyList<string> Folders { get; } = ["Archive", "Documents", "Проекты", "מסמכים", "文档"];

    /// <summary>The files in the order that their times follow.</summary>
    public static IReadOnlyList<(string Name, long Size)> Files { get; } =
    [
        ("alpha.txt", 0), ("bravo.md", 1), ("charlie.cs", 512), ("delta.json", 1_023), ("echo.xml", 1_024), ("foxtrot.log", 1_025),
        ("golf.csv", 65_536), ("hotel.bin", 999_999), ("india.dat", 1_000_000), ("juliett.iso", 1_048_576), ("kilo.7z", 10_485_760),
        ("lima.tar", 104_857_600), ("mike.img", 1_073_741_824), ("november.vhd", 3_221_225_472), ("oscar", 42), (".papa", 7),
        ("QUEBEC.TXT", 2_048), ("romeo and juliet.txt", 300), ("sierra-" + new string('x', 189) + ".txt", 100), ("tango (1).txt", 100),
        ("отчёт.txt", 1_234), ("Проект план.docx", 23_456), ("їжак.md", 10), ("דוח.txt", 1_500), ("קובץ ארוך מאוד.pdf", 120_000),
        ("报告.txt", 2_345), ("文件 夹.zip", 4_096), ("café.txt", 99), ("naïve façade.md", 77), ("emoji 🙂.txt", 5),
    ];

    /// <summary>The modified time of a file, by its number from 1.</summary>
    public static DateTime TimeOf(int number) => new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Local).AddDays(number).AddMinutes(number);

    /// <summary>Makes the sample in a folder that does not exist yet.</summary>
    public static void Create(string folder)
    {
        if (Path.Exists(folder)) throw new IOException(folder + " exists already.");
        Directory.CreateDirectory(folder);
        for (int i = 0; i < Files.Count; i++)
        {
            string file = Path.Combine(folder, Files[i].Name);
            using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                // Without the mark a file of 3 GiB would take 3 GiB of the disk; other systems need none.
                if (Files[i].Size >= SparseFrom && OperatingSystem.IsWindows()) MarkSparse(stream.SafeFileHandle);
                stream.SetLength(Files[i].Size);
            }
            File.SetLastWriteTime(file, TimeOf(i + 1));
        }
        foreach (string name in Folders) Directory.SetLastWriteTime(Directory.CreateDirectory(Path.Combine(folder, name)).FullName, FolderTime);
    }

    /// <summary>Whether the folder still holds the sample and nothing else.</summary>
    public static bool IsWhole(string folder)
    {
        var found = new DirectoryInfo(folder);
        if (!found.Exists || found.GetFileSystemInfos().Length != Folders.Count + Files.Count) return false;
        for (int i = 0; i < Files.Count; i++)
        {
            var file = new FileInfo(Path.Combine(folder, Files[i].Name));
            if (!file.Exists || file.Length != Files[i].Size || file.LastWriteTime != TimeOf(i + 1)) return false;
        }
        return Folders.All(name => new DirectoryInfo(Path.Combine(folder, name)) is { Exists: true } inside &&
            inside.LastWriteTime == FolderTime && !inside.EnumerateFileSystemInfos().Any());
    }

    private static void MarkSparse(SafeFileHandle file)
    {
        const uint setSparse = 0x000900C4;
        if (!DeviceIoControl(file, setSparse, 0, 0, 0, 0, out _, 0)) throw new IOException("The file cannot be marked sparse.", Marshal.GetHRForLastWin32Error());
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, nint input, uint inputSize, nint output, uint outputSize, out uint returned, nint overlapped);
}
