using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Fixes from the third independent terminal UX review: marking as the classic two-panel managers do, pastes that say why
/// they were not taken, a folder copy that goes on past a name that is not valid UTF-8, and Enter on a FIFO.
/// </summary>
public sealed class TerminalThirdReviewTests
{
    [Fact]
    public void Ins_and_Space_mark_and_move_on_masks_mark_and_unmark_and_star_inverts()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("marking");
        foreach (string name in new[] { "a.txt", "b.txt", "c.md", "d.md" }) File.WriteAllText(Path.Join(fixture.Source, name), name);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("d.md", StringComparison.Ordinal)));
        // Rows: .., a.txt, b.txt, c.md, d.md. Ins Ins marks two items in turn (the review: five presses left one mark).
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("Insert");
        fixture.Key("Insert");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Left 2 marked", StringComparison.Ordinal) &&
            frame.Contains(">  c.md", StringComparison.Ordinal)), fixture.Frame());
        // Shift+Down marks the item it leaves.
        fixture.Key("Down", KeyMods.Shift);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Left 3 marked", StringComparison.Ordinal)), fixture.Frame());
        // - with a mask unmarks the files it matches; + marks them again; * inverts the files' marks.
        fixture.Session!.OnKey(new KeyChord("-", KeyMods.None), "-");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Unmark files > ", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("*.txt");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Unmarked 2 files matching *.txt; 1 marked.", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Session.OnKey(new KeyChord("+", KeyMods.Shift), "+");
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("*.md");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Marked 2 files matching *.md; 2 marked.", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Session.OnKey(new KeyChord("*", KeyMods.Shift), "*");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Inverted the marks of the files: 2 marked.", StringComparison.Ordinal)),
            fixture.Frame());
    }

    [Fact]
    public void Pastes_take_one_line_without_its_ending_and_say_why_when_they_cannot()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("paste");
        string file = Path.Join(fixture.Source, "notes.txt");
        File.WriteAllText(file, "notes");
        string hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("H");
        Assert.True(fixture.WaitFor(frame => frame.Contains("CHECKSUMS", StringComparison.Ordinal) &&
            frame.Contains("Type or paste", StringComparison.Ordinal)), fixture.Frame(100, 30));
        // A copied line brings its ending; a sha256sum line and a BSD tag line are values too.
        foreach (string paste in new[] { hash + "\n", hash + "\r\n", hash + "  notes.txt\n", "SHA256 (notes.txt) = " + hash + "\n" })
        {
            fixture.Key("U", KeyMods.Ctrl);
            fixture.Session!.OnPaste(paste);
            Assert.True(fixture.WaitFor(frame => frame.Contains("MATCH", StringComparison.Ordinal)), fixture.Frame(100, 30));
        }
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste(hash + "\n" + hash + "\n");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Several lines were pasted and this field takes one", StringComparison.Ordinal)),
            fixture.Frame(100, 30));
        fixture.Key("Escape");
        // The same rule in a prompt: F7 says why a two-line paste was not taken.
        fixture.Key("F7");
        Assert.True(fixture.WaitFor(frame => frame.Contains("CREATE / EXACT FOLDER", StringComparison.Ordinal)), fixture.Frame());
        fixture.Session.OnPaste("one\ntwo");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Several lines were pasted", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
    }

    [Fact]
    public void A_folder_copy_goes_on_past_a_name_that_is_not_valid_UTF8_and_names_it()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("copy-undecodable");
        string folder = Path.Join(fixture.Source, "h");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Join(folder, "good.txt"), "good");
        byte[] raw = Encoding.UTF8.GetBytes(folder + "/").Concat(Encoding.ASCII.GetBytes("bad")).Append((byte)0xFF)
            .Concat(Encoding.ASCII.GetBytes(".txt")).Append((byte)0).ToArray();
        int fd = Open(raw, 0xC1 /* O_CREAT|O_EXCL|O_WRONLY */, 0x180);
        Assert.True(fd >= 0, $"open failed: errno {Marshal.GetLastPInvokeError()}");
        Assert.Equal(0, Close(fd));
        try
        {
            fixture.Start();
            Assert.True(fixture.WaitFor(frame => frame.Contains("h/", StringComparison.Ordinal)));
            fixture.Key("Home");
            fixture.Key("Down");
            fixture.Key("F5");
            Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("Enter");
            Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "h", "good.txt"))), fixture.Frame());
            Assert.Equal("good", File.ReadAllText(Path.Join(fixture.Destination, "h", "good.txt")));
            string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
            Assert.Contains("CompletedWithIssues", journal, StringComparison.Ordinal);
            // Operations names the left-out name and why.
            fixture.Key("F12");
            fixture.Key("D");
            fixture.Key("I");
            Assert.True(fixture.WaitFor(frame => frame.Contains("not valid UTF-8", StringComparison.Ordinal)), fixture.Frame(140, 30));
        }
        finally { _ = Unlink(raw); }
    }

    [Fact]
    public void Enter_on_a_FIFO_says_what_it_is_instead_of_offering_F3()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("fifo-hint");
        string fifo = Path.Join(fixture.Source, "pipe");
        Assert.Equal(0, MkFifo(Encoding.UTF8.GetBytes(fifo + "\0"), 0x180));
        fixture.Start();
        Assert.True(fixture.WaitListed("pipe|"), fixture.Frame());
        fixture.Key("End");
        Assert.True(fixture.WaitFor(frame => frame.Contains("prw", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("This is a FIFO (named pipe)", StringComparison.Ordinal)), fixture.Frame());
    }

    [DllImport("libc", EntryPoint = "unlink", SetLastError = true)]
    private static extern int Unlink(byte[] path);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open(byte[] path, int flags, uint mode);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int Close(int fd);

    [DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int MkFifo(byte[] path, uint mode);
}
