using System.Diagnostics;
using System.Runtime.Versioning;
using FileCat.Core.State;
using FileCat.Tests;

namespace FileCat.Core.Tests;

[SupportedOSPlatform("linux")]
public sealed class LinuxLegacyProcessCensusTests
{
    public enum Image
    {
        /// <summary>A copy of the system's sleep.</summary>
        Sleep,

        /// <summary>A program that holds the binding where a published apphost does: in its writable data.</summary>
        AppHost,

        /// <summary>
        /// A copy of sleep with the binding after its segments: where an AppImage keeps its payload, in which compression
        /// can leave FileCat's own name.
        /// </summary>
        Trailing,
    }

    [Theory]
    [InlineData(Image.Sleep, false)]
    [InlineData(Image.AppHost, true)]
    [InlineData(Image.Trailing, false)]
    public void Renamed_running_image_uses_the_shared_binding_even_when_its_process_name_is_unrelated(Image kind, bool fileCat)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux /proc image census."); return; }
        string root = Directory.CreateTempSubdirectory("filecat-census-").FullName;
        string image = Path.Join(root, "unrelated-sleeper");
        try
        {
            if (kind == Image.AppHost) ElfTestImage.WriteSleeper(image, ElfTestImage.AppHostData("FileCat.dll"));
            else
            {
                File.Copy("/bin/sleep", image);
                if (kind == Image.Trailing)
                {
                    using var output = new FileStream(image, FileMode.Append, FileAccess.Write);
                    output.Write("\0FileCat.dll\0"u8);
                }
                File.SetUnixFileMode(image, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            using var child = Process.Start(new ProcessStartInfo(image, "30") { UseShellExecute = false })
                ?? throw new IOException("The disposable process did not start.");
            try
            {
                Assert.False(child.HasExited);
                Assert.Equal(fileCat, LinuxLegacyProcessCensus.OtherFileCatRunning(
                    () => [Process.GetProcessById(child.Id)], () => null, null));
                if (!fileCat)
                    Assert.Null(LinuxLegacyProcessCensus.OtherFileCatRunning(
                        () => [Process.GetProcessById(child.Id)], () => "hidden processes", null));
                Assert.False(child.HasExited); // A process gone before the census would have been skipped instead.
            }
            finally
            {
                if (!child.HasExited) { child.Kill(entireProcessTree: true); child.WaitForExit(10_000); }
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
