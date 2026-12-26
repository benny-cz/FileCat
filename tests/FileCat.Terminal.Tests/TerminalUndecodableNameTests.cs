using System.Runtime.InteropServices;
using System.Text;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Names that are not valid UTF-8 (the second terminal UX review's H4): one such name made the whole folder unlistable.
/// They are now left out, the panel says how many, and every other item lists and works.
/// </summary>
public sealed class TerminalUndecodableNameTests
{
    [Fact]
    public void A_folder_with_undecodable_names_lists_the_rest_and_says_what_it_left_out()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("undecodable");
        var raw = new List<byte[]>();
        try
        {
            foreach (byte[] name in new[] { Encoding.ASCII.GetBytes("bad").Append((byte)0xFF).Concat(Encoding.ASCII.GetBytes("name.txt")).ToArray(),
                         Encoding.ASCII.GetBytes("latin1-caf").Append((byte)0xE9).Concat(Encoding.ASCII.GetBytes(".txt")).ToArray() })
            {
                byte[] path = Encoding.UTF8.GetBytes(fixture.Source + "/").Concat(name).Append((byte)0).ToArray();
                int fd = Open(path, 0xC1 /* O_CREAT|O_EXCL|O_WRONLY */, 0x180 /* 0600 */);
                Assert.True(fd >= 0, $"open failed: errno {Marshal.GetLastPInvokeError()}");
                raw.Add(path);
                Assert.Equal(0, Close(fd));
            }
            File.WriteAllText(Path.Join(fixture.Source, "good.txt"), "good");
            fixture.Start();
            Assert.True(fixture.WaitFor(frame => frame.Contains("good.txt", StringComparison.Ordinal) &&
                frame.Contains("! 2 names not listed", StringComparison.Ordinal)), fixture.Frame());
            Assert.DoesNotContain("Cannot list this folder", fixture.Frame(), StringComparison.Ordinal);
        }
        finally
        {
            // A managed path cannot address these names either; the fixture's own cleanup needs them gone.
            foreach (byte[] path in raw) _ = Unlink(path);
        }
    }

    [DllImport("libc", EntryPoint = "unlink", SetLastError = true)]
    private static extern int Unlink(byte[] path);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open(byte[] path, int flags, uint mode);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int Close(int fd);
}
