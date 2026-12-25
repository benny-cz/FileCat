using System.Runtime.InteropServices;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Platform.Windows.Archives;
using FileCat.Platform.Windows.Elevation;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows.Tests;

/// <summary>
/// Problems that code tells apart by a value and not by the words of a message
/// (<c>docs/design/localization/CONVERSION_RULES.md</c> §5).
/// </summary>
public sealed class TypedProblemTests
{
    /// <summary>The reason why there is no administrator helper is worded for what the helper is wanted for.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void T26_Producer_decides_by_the_value(string language)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The administrator helper is part of FileCat for Windows.");
        using var scope = Loc.UseForTest(language);
        foreach (bool portable in new[] { true, false })
        {
            Assert.Null(ElevationBroker.Locate(portable, out var operations));
            Assert.Null(ElevationBroker.Locate(portable, out var drives, BrokerPurpose.DirectDriveReading));
            // The words that differ. The helper beside the tests is not the installed one, which has one reason for both.
            Assert.Equal(operations!.ToEnglish().Replace("run operations as administrator", "read drives directly").Replace("administrator retry", "reading drives directly"),
                drives!.ToEnglish());
            if (portable) Assert.NotEqual(operations, drives);
        }
    }

    /// <summary>A link that stands where the archive should be is told apart from a file that cannot be opened.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void Archive_that_is_no_regular_file_is_known_by_the_value(string language)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Windows archive writer.");
        if (WindowsTokenAuthority.IsHighIntegrity) Assert.Skip("The writer refuses an elevated process; run unelevated.");
        using var scope = Loc.UseForTest(language);
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "filecat-regular-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            if (new DriveInfo(Path.GetPathRoot(root)!).DriveFormat != "NTFS") Assert.Skip("The temporary folder is not on NTFS.");
            string link = Path.Combine(root, "link.zip"), folder = Directory.CreateDirectory(Path.Combine(root, "folder.zip")).FullName;
            // A link as WSL makes it: any account may, and Windows itself does not follow it.
            byte[] target = [0x1D, 0, 0, 0xA0, 10, 0, 0, 0, 2, 0, 0, 0, .. "target"u8];
            using (var file = File.OpenHandle(link, FileMode.CreateNew, FileAccess.ReadWrite))
                Assert.True(DeviceIoControl(file, 0x000900A4 /* FSCTL_SET_REPARSE_POINT */, target, target.Length, 0, 0, out _, 0),
                    $"FSCTL_SET_REPARSE_POINT: error {Marshal.GetLastPInvokeError()}");
            if ((File.GetAttributes(link) & FileAttributes.ReparsePoint) == 0) Assert.Skip("This Windows does not show the reparse point that was set.");
            Assert.Equal(WindowsArchiveJobBackend.LinkedArchive, WindowsArchiveJobBackend.TargetProblem(link));
            Assert.Equal(WindowsArchiveJobBackend.NotOpenable, WindowsArchiveJobBackend.TargetProblem(folder));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>The comment in an exported file names the view in English in every language, because an import reads it.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void Registry_view_of_an_exported_file_is_a_token(string language)
    {
        using var scope = Loc.UseForTest(language);
        Assert.Equal(["32-bit", "64-bit", "default view"], new[] { "32", "64", null }.Select(RegistryImport.ViewToken));
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputLength, nint output, int outputLength,
        out int returned, nint overlapped);
}
