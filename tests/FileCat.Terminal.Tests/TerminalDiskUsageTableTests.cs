using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The disk usage table: headings over their columns (L-25); the Files total's unit, the analyzed folder's name for its
/// scope, and the panels' type markers (L-26).
/// </summary>
public sealed class TerminalDiskUsageTableTests
{
    [DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int MkFifo(byte[] path, uint mode);

    private static string Row(string frame, int row) => frame.Split('\n')[row];

    private static string RowWith(string frame, string text) =>
        frame.Split('\n').First(line => line.Contains(text, StringComparison.Ordinal));

    private static void Analyze(TerminalSessionFixture fixture, string shown)
    {
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains(shown, StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal) &&
            frame.Contains("Share", StringComparison.Ordinal)), fixture.Frame());
    }

    [Fact]
    public void The_headings_sit_over_their_columns_at_every_width()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("usage-columns");
        Directory.CreateDirectory(Path.Join(fixture.Source, "folder"));
        File.WriteAllBytes(Path.Join(fixture.Source, "folder", "inside.bin"), new byte[40960]);
        File.WriteAllBytes(Path.Join(fixture.Source, "big.bin"), new byte[204800]);
        Analyze(fixture, "big.bin");
        foreach (int width in new[] { 64, 80, 120 })
        {
            string frame = fixture.Frame(width, 24);
            string header = Row(frame, 3), row = RowWith(frame, "big.bin");
            int percent = row.IndexOf('%', StringComparison.Ordinal);
            // "Size" ends over the value's last cell before its "?" column, "Share" over the "%", and "Name" starts over
            // the names.
            Assert.Equal(row.IndexOf(" KiB", StringComparison.Ordinal) + " KiB".Length - 1,
                header.IndexOf("Size", StringComparison.Ordinal) + "Size".Length - 1);
            Assert.Equal(percent, header.IndexOf("Share", StringComparison.Ordinal) + "Share".Length - 1);
            Assert.Equal(row.IndexOf("big.bin", StringComparison.Ordinal), header.IndexOf("Name", StringComparison.Ordinal));
            if (width < 100) continue;
            // From 100 columns: "Items" ends over the folder's file count, "Modified" over the dates.
            string folder = RowWith(frame, "folder/");
            int folderPercent = folder.IndexOf('%', StringComparison.Ordinal);
            Assert.Equal(percent, folderPercent);
            Assert.Equal('1', folder[folderPercent + 10]);
            Assert.Equal(folderPercent + 10, header.IndexOf("Items", StringComparison.Ordinal) + "Items".Length - 1);
            Assert.True(DateTime.TryParseExact(row.Substring(percent + 12, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _), row);
            Assert.Equal(percent + 21, header.IndexOf("Modified", StringComparison.Ordinal) + "Modified".Length - 1);
        }
    }

    [Fact]
    public void The_top_scope_names_its_folder_the_Files_total_its_unit_and_rows_the_panels_markers()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("usage-names");
        File.WriteAllText(Path.Join(fixture.Source, "one.txt"), "1");
        string tool = Path.Join(fixture.Source, "tool.sh");
        File.WriteAllText(tool, "#!/bin/sh\n");
        File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Assert.Equal(0, MkFifo(Encoding.UTF8.GetBytes(Path.Join(fixture.Source, "pipe") + "\0"), 0x180));
        Analyze(fixture, "one.txt");
        // The top scope is the analyzed folder's own name, not ".".
        string name = Path.GetFileName(fixture.Source);
        Assert.EndsWith("  " + name, Row(fixture.Frame(), 2).TrimEnd());
        Assert.DoesNotContain("  .", Row(fixture.Frame(), 2), StringComparison.Ordinal);
        // The panels' markers, read off the loop: | for the FIFO, * for the executable; a plain file has none.
        Assert.True(fixture.WaitFor(frame => frame.Contains("pipe|", StringComparison.Ordinal) &&
            frame.Contains("tool.sh*", StringComparison.Ordinal)), fixture.Frame());
        Assert.DoesNotContain("one.txt*", fixture.Frame(), StringComparison.Ordinal);
        // The focused row's whole name below the table carries the marker too.
        for (int i = 0; i < 8 && !RowWith(fixture.Frame(), "pipe|").StartsWith("> ", StringComparison.Ordinal); i++) fixture.Key("Down");
        Assert.StartsWith("pipe|", Row(fixture.Frame(), 21), StringComparison.Ordinal);
        // The Files measure's total says what it counts.
        for (int i = 0; i < 3; i++) fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("measure: files", StringComparison.Ordinal) &&
            Regex.IsMatch(Row(frame, 2), @"^\d+ files? ")), fixture.Frame());
        Assert.EndsWith("  " + name, Row(fixture.Frame(), 2).TrimEnd());
    }

    [Fact]
    public void A_scope_below_the_top_keeps_the_analyzed_folders_name_first()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("usage-deeper");
        Directory.CreateDirectory(Path.Join(fixture.Source, "projects"));
        File.WriteAllBytes(Path.Join(fixture.Source, "projects", "code.bin"), new byte[8192]);
        Analyze(fixture, "projects/");
        Assert.True(fixture.WaitFor(frame => RowWith(frame, "projects/").StartsWith("> ", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("code.bin", StringComparison.Ordinal)), fixture.Frame());
        Assert.EndsWith("  " + Path.GetFileName(fixture.Source) + "/projects", Row(fixture.Frame(), 2).TrimEnd());
    }
}
