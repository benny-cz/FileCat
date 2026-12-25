using FileCat.Core.Commands;
using FileCat.Core.Jobs;

namespace FileCat.Terminal.Tests;

public sealed class TerminalAdmissionRollbackTests
{
    [Fact]
    public void Rejected_F5_admission_releases_terminal_origin_and_allows_a_fresh_copy()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("admission-rollback");
        byte[] content = "A\0a"u8.ToArray();
        string source = Path.Join(fixture.Source, "a.bin");
        string destination = Path.Join(fixture.Destination, "a.bin");
        File.WriteAllBytes(source, content);
        JobManager? manager = null;
        Action<Job> reject = _ => throw new IOException("injected admission observer failure");
        var session = fixture.Start((files, providers) =>
        {
            manager = new JobManager(files, providers, fixture.Paths!.Journals) { MaxConcurrent = 1 };
            manager.JobAdded += reject;
            return manager;
        });
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)));
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("injected admission observer failure", StringComparison.Ordinal)));
        Assert.False(session.HasActiveWork);
        Assert.Empty(manager!.Jobs);
        Assert.Empty(fixture.Journals());
        Assert.Equal(content, File.ReadAllBytes(source));
        Assert.False(File.Exists(destination));

        manager.JobAdded -= reject;
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)));
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => File.Exists(destination)));
        Assert.Equal(content, File.ReadAllBytes(destination));
        Assert.Equal(content, File.ReadAllBytes(source));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())), StringComparison.Ordinal);
    }
}
