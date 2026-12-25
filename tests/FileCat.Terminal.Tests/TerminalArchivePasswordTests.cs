using FileCat.Tests;

namespace FileCat.Terminal.Tests;

public sealed class TerminalArchivePasswordTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Passworded_archive_retries_then_extracts_exact_bytes_and_forgets_its_reader_on_exit(bool rar, bool hidden)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-password");
        string archive = Path.Join(fixture.Source, rar ? "protected.rar" : "protected.7z");
        byte[] expected = ArchivePasswordReadFixture.Create(archive, rar, hidden);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains(Path.GetFileName(archive), StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("UNLOCK ARCHIVE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Session!.OnPaste("PUBLIC-WRONG");
        Assert.DoesNotContain("PUBLIC-WRONG", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Try again", StringComparison.Ordinal)), fixture.Frame());
        fixture.Session.OnPaste(ArchivePasswordReadFixture.Password);
        Assert.DoesNotContain(ArchivePasswordReadFixture.Password, fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("folder/", StringComparison.Ordinal) &&
            !frame.Contains("UNLOCK ARCHIVE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("private-界.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXTRACT", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        string output = Path.Join(fixture.Destination, "private-界.bin");
        Assert.True(fixture.WaitIdle(() => File.Exists(output)), fixture.Frame());
        Assert.Equal(expected, File.ReadAllBytes(output));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())), StringComparison.Ordinal);
        fixture.Key("Back");
        fixture.Key("Back");
        Assert.True(fixture.WaitFor(frame => frame.Contains(">  " + Path.GetFileName(archive), StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(0, fixture.Session.RetainedArchiveIndexes);
    }

    [Fact]
    public void Canceling_a_password_question_returns_to_the_source_folder_without_a_job()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-password-cancel");
        string archive = Path.Join(fixture.Source, "protected.7z");
        ArchivePasswordReadFixture.Create(archive, rar: false, hidden: true);
        fixture.Start();
        Assert.True(fixture.WaitListed("protected.7z"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("UNLOCK ARCHIVE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Session!.OnPaste(ArchivePasswordReadFixture.Password);
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains(">  protected.7z", StringComparison.Ordinal) &&
            !frame.Contains("UNLOCK ARCHIVE", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void A_passworded_archive_nested_in_another_keeps_both_read_views_until_their_folders_are_left()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-password-nested");
        string inner = Path.Join(fixture.Root, "inner.7z");
        byte[] expected = ArchivePasswordReadFixture.Create(inner, rar: false, hidden: true);
        string outer = Path.Join(fixture.Source, "outer.rar");
        ArchivePasswordReadFixture.Create(outer, rar: true, hidden: true, payload: File.ReadAllBytes(inner), name: "inner.7z");
        fixture.Start();
        Assert.True(fixture.WaitListed("outer.rar"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("UNLOCK ARCHIVE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Session!.OnPaste(ArchivePasswordReadFixture.Password);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("inner.7z", StringComparison.Ordinal) &&
            !frame.Contains("UNLOCK ARCHIVE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("UNLOCK ARCHIVE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Session.OnPaste(ArchivePasswordReadFixture.Password);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("folder/", StringComparison.Ordinal) &&
            !frame.Contains("UNLOCK ARCHIVE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("private-界.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXTRACT", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        string output = Path.Join(fixture.Destination, "private-界.bin");
        Assert.True(fixture.WaitIdle(() => File.Exists(output)), fixture.Frame());
        Assert.Equal(expected, File.ReadAllBytes(output));
        fixture.Key("Back");
        fixture.Key("Back");
        Assert.True(fixture.WaitFor(frame => frame.Contains("inner.7z", StringComparison.Ordinal) &&
            frame.Contains("outer.rar", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(1, fixture.Session.RetainedArchiveIndexes);
        fixture.Key("Back");
        Assert.True(fixture.WaitFor(frame => frame.Contains(">  outer.rar", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(0, fixture.Session.RetainedArchiveIndexes);
    }
}
