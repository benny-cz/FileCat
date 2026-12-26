using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>Compare directories: what differs, or exists on one side only, is marked in both panels.</summary>
public sealed class TerminalCompareTests
{
    [Fact]
    public void Compare_marks_differences_and_one_sided_items_and_content_reads_equal_sized_files()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("compare");
        var stamp = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
        void Write(string folder, string name, string text)
        {
            string path = Path.Join(folder, name);
            File.WriteAllText(path, text);
            File.SetLastWriteTimeUtc(path, stamp);
        }
        Write(fixture.Source, "same.txt", "same");
        Write(fixture.Destination, "same.txt", "same");
        Write(fixture.Source, "size.txt", "short");
        Write(fixture.Destination, "size.txt", "longer text");
        Write(fixture.Source, "content.txt", "aaaa");
        Write(fixture.Destination, "content.txt", "bbbb");
        Write(fixture.Source, "left-only.txt", "x");
        Write(fixture.Destination, "right-only.txt", "y");
        Directory.CreateDirectory(Path.Join(fixture.Source, "both"));
        Directory.CreateDirectory(Path.Join(fixture.Destination, "both"));
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("left-only.txt", StringComparison.Ordinal) &&
            frame.Contains("right-only.txt", StringComparison.Ordinal)));

        // Size and time: content.txt has the same size and time, so only size.txt and the one-sided items differ.
        fixture.Session!.OnKey(new KeyChord("=", KeyMods.None), "=");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COMPARE DIRECTORIES", StringComparison.Ordinal)));
        fixture.Key("Enter");
        // What happened, first: "Compare finished", never a cancel that did not happen (M-38).
        Assert.True(fixture.WaitFor(frame => frame.Contains("Compare finished: 3 differences marked", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.Contains("Compare finished: 3 differences marked: 1 differ, 1 left only, 1 right only; 3 same (size, time",
            fixture.Frame(200, 30), StringComparison.Ordinal);
        string marked = fixture.Frame(120, 30);
        // The marks row adds up what is marked (M-34).
        Assert.Contains("Left 2 marked, ", marked, StringComparison.Ordinal);
        Assert.Contains("   Right 2 marked, ", marked, StringComparison.Ordinal);

        // With content: content.txt differs as well.
        fixture.Session!.OnKey(new KeyChord("=", KeyMods.None), "=");
        fixture.Key("Down");
        fixture.Key("Down");
        fixture.Session!.OnKey(new KeyChord("Space", KeyMods.None), " ");
        Assert.True(fixture.WaitFor(frame => frame.Contains("[x] Content", StringComparison.Ordinal)));
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Compare finished: 4 differences marked", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("marked: 2 differ", fixture.Frame(200, 30), StringComparison.Ordinal);
        string content = fixture.Frame(120, 30);
        Assert.Contains("Left 3 marked, ", content, StringComparison.Ordinal);
        Assert.Contains("   Right 3 marked, ", content, StringComparison.Ordinal);
        // Plain U unmarks the active panel (Ctrl+Num- seldom survives a terminal).
        // U unmarks both panels and says how many marks it cleared.
        fixture.Key("U");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Left 0 marked   Right 0 marked", StringComparison.Ordinal) &&
            frame.Contains("Unmarked 6 items in both panels.", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        Assert.Equal("aaaa", File.ReadAllText(Path.Join(fixture.Source, "content.txt")));
    }
}
