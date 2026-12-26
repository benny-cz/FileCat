using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>Replace in a copy conflict: the previous version is kept beside the target, said so, and reachable with G.</summary>
public sealed class TerminalReplaceTests
{
    [Fact]
    public void Replace_keeps_the_previous_version_as_a_note_and_G_opens_its_folder()
    {
        LinuxX64Lanes.Require("Replacing an existing file");
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("replace-kept");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "NEW");
        File.WriteAllText(Path.Join(fixture.Destination, "a.txt"), "OLD");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter"); // Enter starts a ready review, as F8 does.
        Assert.True(fixture.WaitFor(frame => frame.Contains("decision pending F12", StringComparison.Ordinal)), fixture.Frame());

        // F12 opens Operations at the job that waits, and its decision says what Replace keeps.
        fixture.Key("F12");
        Assert.True(fixture.WaitFor(frame => frame.Contains("> ", StringComparison.Ordinal) &&
            frame.Contains("Waiting for your decision", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("R Replace", StringComparison.Ordinal) &&
            frame.Contains("moves to the Trash (restorable)", StringComparison.Ordinal)), fixture.Frame(120, 30));
        fixture.Key("R");
        // The guarded replacement frees the target name for a moment between retiring the old file and publishing.
        string Read(string path) { try { return File.ReadAllText(path); } catch (FileNotFoundException) { return ""; } }
        Assert.True(fixture.WaitIdle(() => Read(Path.Join(fixture.Destination, "a.txt")) == "NEW"), fixture.Frame());
        // The previous version is in the Trash, restorable, under the replaced file's own name and recorded as coming
        // from its path (the third review's M5); nothing is left beside the target.
        Assert.True(fixture.WaitIdle(() => Directory.Exists(fixture.Trash.Files) &&
            File.Exists(Path.Join(fixture.Trash.Files, "a.txt"))), fixture.Frame());
        string kept = Path.Join(fixture.Trash.Files, "a.txt");
        Assert.Equal("OLD", File.ReadAllText(kept));
        Assert.Empty(Directory.GetFiles(fixture.Trash.Files, ".filecat-replaced-*"));
        Assert.Contains("Path=" + FileCat.Core.FileSystem.UnixTrash.Escape(Path.Join(fixture.Destination, "a.txt")),
            File.ReadAllText(Path.Join(fixture.Trash.Info!, "a.txt.trashinfo")), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(fixture.Destination, ".filecat-replaced-*"));
        Assert.Equal("NEW", File.ReadAllText(Path.Join(fixture.Source, "a.txt")));

        // The job completed: the kept version is a note, not an issue that marks the job.
        Assert.True(fixture.WaitFor(frame => frame.Contains(" Completed ", StringComparison.Ordinal) &&
            !frame.Contains("Completed with issues", StringComparison.Ordinal)), fixture.Frame());
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
        fixture.Key("D");
        fixture.Key("I");
        // A frame of 80 columns breaks the line inside "as a.txt".
        Assert.True(fixture.WaitFor(_ => fixture.Frame(140, 30).Contains("previous version of the replaced file was moved to the Trash as a.txt",
            StringComparison.Ordinal)), fixture.Frame(140, 30));
    }
}
