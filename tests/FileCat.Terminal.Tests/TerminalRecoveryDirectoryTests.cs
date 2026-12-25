using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Terminal.Tests;

public sealed class TerminalRecoveryDirectoryTests
{
    [Fact]
    public void Interrupted_copy_shows_the_current_state_of_a_recorded_destination_folder()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Created-folder recovery inspection requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("copy-folder-recovery");
        string source = Path.Join(fixture.Source, "a.bin");
        File.WriteAllBytes(source, [0x41]);
        string created = Directory.CreateDirectory(Path.Join(fixture.Destination, "one")).FullName;
        string identity = Assert.IsType<UnixStat>(UnixFiles.Stat(created)).Identity.ToString();
        fixture.Start();
        var files = new PortableFileOperations();
        var request = new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
            Destination = Location.FileSystem(fixture.Destination),
            ExpectedDestinationPath = DestinationPathReview.Capture(fixture.Destination, files, () => { }),
        };
        using (var journal = JobJournal.Create(fixture.Paths!.Journals,
            new Job(request, LocalizedText.Rendered("Interrupted folder copy"), "device", [source], [Path.Join(created, "a.bin")])))
            journal.CopyDestinationDirectoryCreated(created, identity);
        fixture.Key("F12"); fixture.Key("I");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(80, 40).Contains(
            "recorded folder observed (read-only)", StringComparison.Ordinal), TimeSpan.FromSeconds(10)),
            fixture.Frame(80, 40));

        Directory.Move(created, created + "-original");
        Directory.CreateDirectory(created);
        fixture.Key("Escape"); fixture.Key("I");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(80, 40).Contains(
            "a different folder occupies that path", StringComparison.Ordinal), TimeSpan.FromSeconds(10)),
            fixture.Frame(80, 40));
        Assert.Empty(Directory.GetFileSystemEntries(created));
        Assert.Equal(new byte[] { 0x41 }, File.ReadAllBytes(source));
    }
}
