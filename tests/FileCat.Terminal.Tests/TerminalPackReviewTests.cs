using System.IO.Compression;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;

namespace FileCat.Terminal.Tests;

public sealed class TerminalPackReviewTests
{
    [Fact]
    public void Pack_full_source_and_archive_paths_are_inspectable_at_sixty_columns_without_submitting()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("pack-detail-long-paths");
        string source = Path.Join(fixture.Source, "a.bin");
        string target = Path.Join(fixture.Destination, "a.zip");
        File.WriteAllBytes(source, [0x41, 0x00, 0x61]);
        fixture.Start();
        Assert.True(fixture.WaitListed("a.bin"), fixture.Frame());
        fixture.Frame(60, 18);
        fixture.Key("End");
        fixture.Key("F5", KeyMods.Alt);
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(60, 18).Contains("F3 Paths", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), fixture.Frame(60, 18));

        fixture.Key("F3");
        string detail = fixture.Frame(60, 18);
        Assert.Contains("Exact source and archive target. Enter/F3/Esc returns.", detail, StringComparison.Ordinal);
        Assert.Contains("SOURCE", detail, StringComparison.Ordinal);
        Assert.Contains("DESTINATION", detail, StringComparison.Ordinal);
        string withoutCellPadding = string.Concat(detail.Where(c => !char.IsWhiteSpace(c)));
        Assert.Contains(source, withoutCellPadding, StringComparison.Ordinal);
        Assert.Contains(target, withoutCellPadding, StringComparison.Ordinal);
        Assert.Contains("F3/Esc Review", detail, StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Contains("PACK / NEW ARCHIVE", fixture.Frame(60, 18), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        // Esc in the details goes back one level (M-56): to the review, with the name typed; a second Esc closes it.
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("kept.zip");
        fixture.Key("F3");
        Assert.Contains("F3/Esc Review", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("Escape");
        string back = fixture.Frame(60, 18);
        Assert.Contains("PACK / NEW ARCHIVE", back, StringComparison.Ordinal);
        Assert.Contains("Name > kept.zip", back, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.DoesNotContain("PACK / NEW ARCHIVE", fixture.Frame(60, 18), StringComparison.Ordinal);
        Assert.False(File.Exists(target));
        Assert.False(File.Exists(Path.Join(fixture.Destination, "kept.zip")));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Pack_rejects_multiple_roots_for_a_standalone_stream_before_any_job()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("pack-gzip-multiple");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "alpha");
        File.WriteAllText(Path.Join(fixture.Source, "b.txt"), "beta");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal) &&
            frame.Contains("b.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl); fixture.Key("F5", KeyMods.Alt);
        for (int i = 0; i < 7; i++) fixture.Key("F2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Format  gzip file", StringComparison.Ordinal) &&
            frame.Contains("holds exactly one ordinary file", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Empty(fixture.Journals()); Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
    }

    [Fact]
    public void Pack_one_file_as_gzip_binds_the_reviewed_source_and_publishes_verified_bytes()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("pack-gzip");
        string source = Path.Join(fixture.Source, "a.txt"), output = Path.Join(fixture.Destination, "a.txt.gz");
        File.WriteAllText(source, "before review");
        fixture.Start((files, providers) =>
        {
            var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Gzip,
                (nonce, _) => TerminalArchiveEditTests.ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => TerminalArchiveEditTests.ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => TerminalArchiveEditTests.ProbeChild.Start(nonce, "archive-verify-v2"));
            return new JobManager(files, providers, fixture.Paths!.Journals, new([backend]), new NoStorageTransforms(),
                mutationCoordinator: fixture.Paths.MutationOwner);
        });
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("F5", KeyMods.Alt);
        for (int i = 0; i < 7; i++) fixture.Key("F2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Format  gzip file", StringComparison.Ordinal) &&
            frame.Contains("a.txt.gz", StringComparison.Ordinal) && frame.Contains("ready", StringComparison.OrdinalIgnoreCase) &&
            frame.Contains("Enter Pack", StringComparison.Ordinal)),
            fixture.Frame());
        File.WriteAllText(source, "changed after review"); fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.False(File.Exists(output));
        Assert.Contains("\"state\":\"Failed\"", File.ReadAllText(Assert.Single(fixture.Journals())));

        fixture.Key("R", KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(_ => fixture.Session!.ActiveListingReady), fixture.Frame());
        fixture.Key("F5", KeyMods.Alt);
        for (int i = 0; i < 7; i++) fixture.Key("F2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Format  gzip file", StringComparison.Ordinal) &&
            frame.Contains("a.txt.gz", StringComparison.Ordinal) && frame.Contains("ready", StringComparison.OrdinalIgnoreCase)),
            fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 2 && File.Exists(output)), fixture.Frame());
        using var input = File.OpenRead(output);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var decoded = new StreamReader(gzip);
        Assert.Equal("changed after review", decoded.ReadToEnd());
        Assert.Equal("changed after review", File.ReadAllText(source));
        Assert.Contains(fixture.Journals(), path =>
            File.ReadAllText(path).Contains("\"state\":\"Completed\"", StringComparison.Ordinal));
    }

    [Fact]
    public void Pack_reviews_the_exact_roots_target_and_format_then_refuses_an_unqualified_worker_without_writes()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("pack-refusal");
        File.WriteAllBytes(Path.Join(fixture.Source, "a.bin"), [0x41, 0x00, 0x61]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)));

        fixture.Key("End");
        fixture.Key("F5", KeyMods.Alt);
        Assert.True(fixture.WaitFor(frame => frame.Contains("PACK / NEW ARCHIVE", StringComparison.Ordinal) &&
            frame.Contains("Into", StringComparison.Ordinal) && frame.Contains("/dst", StringComparison.Ordinal) &&
            frame.Contains("a.zip", StringComparison.Ordinal)), fixture.Frame());
        Assert.True(fixture.WaitFor(frame => frame.Contains("not available", StringComparison.OrdinalIgnoreCase) ||
            frame.Contains("not qualified", StringComparison.OrdinalIgnoreCase)));
        // The review comes before anything is written: it gives the system's reason, not a refusal's "not changed" (O21).
        string shown = System.Text.RegularExpressions.Regex.Replace(fixture.Frame(), @"\s+", " ");
        Assert.Contains(FileCat.Core.Archives.ArchiveWriteRoutes.Reason(FileCat.Core.Archives.ArchiveWriteRouteRefusal.RuntimeNotQualified),
            shown, StringComparison.Ordinal);
        Assert.DoesNotContain("The archive was not changed.", shown, StringComparison.Ordinal);
        Assert.Contains("Pack unavailable", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Contains("not available", fixture.Frame(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(fixture.Journals());
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));

        fixture.Key("F2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Format  TAR", StringComparison.Ordinal) &&
            frame.Contains("a.tar", StringComparison.Ordinal)));
        fixture.Key("Escape");
        Assert.DoesNotContain("PACK / NEW ARCHIVE", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
    }

    [Fact]
    public void Pack_shows_an_existing_target_before_any_job_is_submitted()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("pack-existing");
        File.WriteAllBytes(Path.Join(fixture.Source, "a.bin"), [0x41, 0x00, 0x61]);
        byte[] old = [0x4F, 0x4C, 0x44];
        File.WriteAllBytes(Path.Join(fixture.Destination, "a.zip"), old);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)));

        fixture.Key("End");
        fixture.Key("F5", KeyMods.Alt);
        Assert.True(fixture.WaitFor(frame => frame.Contains("already exists", StringComparison.OrdinalIgnoreCase)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Empty(fixture.Journals());
        Assert.Equal(old, File.ReadAllBytes(Path.Join(fixture.Destination, "a.zip")));
    }
}
