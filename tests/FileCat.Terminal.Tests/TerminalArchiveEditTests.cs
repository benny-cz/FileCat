using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;

namespace FileCat.Terminal.Tests;

public sealed class TerminalArchiveEditTests
{
    [Fact]
    public void F5_replaces_one_reviewed_gzip_payload_only_after_explicit_consent_and_native_verification()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-standalone-replace");
        string source = Path.Join(fixture.Source, "new.txt"), archive = Path.Join(fixture.Destination, "payload.txt.gz");
        File.WriteAllText(source, "new payload");
        using (var output = File.Create(archive))
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest)) gzip.Write("old payload"u8);
        byte[] before = File.ReadAllBytes(archive);
        Func<IFileSystemOperations, ProviderRegistry, JobManager> createJobs = (files, providers) =>
        {
            var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Gzip,
                (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"));
            return new JobManager(files, providers, fixture.Paths!.Journals, new([backend]), new NoStorageTransforms(),
                mutationCoordinator: fixture.Paths.MutationOwner);
        };
        fixture.Start(createJobs);
        Assert.True(fixture.WaitFor(frame => frame.Contains("new.txt", StringComparison.Ordinal) &&
            frame.Contains("payload.txt.gz", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab"); fixture.Key("End"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("payload.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        Assert.Contains("F5 Replace", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("End"); fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REPLACE COMPRESSED PAYLOAD", StringComparison.Ordinal) &&
            frame.Contains("One local file and the complete compressed stream are reviewed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Contains("Type replace, then press Enter", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals()); Assert.Equal(before, File.ReadAllBytes(archive));
        fixture.Type("REPLACE"); File.WriteAllText(source, "changed after review"); fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.Equal(before, File.ReadAllBytes(archive));
        Assert.Contains("\"state\":\"Failed\"", File.ReadAllText(Assert.Single(fixture.Journals())));
        Assert.Equal("changed after review", File.ReadAllText(source));

        fixture.Key("R", FileCat.Core.Commands.KeyMods.Ctrl);
        Assert.True(fixture.WaitIdle(() => true), fixture.Frame());
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REPLACE COMPRESSED PAYLOAD", StringComparison.Ordinal) &&
            frame.Contains("One local file and the complete compressed stream are reviewed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("REPLACE");
        using (var output = File.Create(archive))
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest)) gzip.Write("external payload"u8);
        byte[] external = File.ReadAllBytes(archive);
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 2), fixture.Frame());
        Assert.Equal(external, File.ReadAllBytes(archive));
        Assert.Equal("changed after review", File.ReadAllText(source));
        Assert.Equal(2, fixture.Journals().Count(path =>
            File.ReadAllText(path).Contains("\"state\":\"Failed\"", StringComparison.Ordinal)));

        fixture.Key("Tab"); fixture.Key("R", FileCat.Core.Commands.KeyMods.Ctrl);
        Assert.True(fixture.WaitIdle(() => true), fixture.Frame());
        fixture.Key("Tab"); fixture.Key("R", FileCat.Core.Commands.KeyMods.Ctrl);
        Assert.True(fixture.WaitIdle(() => true), fixture.Frame());
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REPLACE COMPRESSED PAYLOAD", StringComparison.Ordinal) &&
            frame.Contains("One local file and the complete compressed stream are reviewed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("REPLACE"); fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 3 && !external.SequenceEqual(File.ReadAllBytes(archive))), fixture.Frame());
        using (var input = File.OpenRead(archive))
        using (var gzip = new GZipStream(input, CompressionMode.Decompress))
        using (var decoded = new StreamReader(gzip)) Assert.Equal("changed after review", decoded.ReadToEnd());
        Assert.Equal("changed after review", File.ReadAllText(source));
        Assert.Contains(fixture.Journals(), path =>
            File.ReadAllText(path).Contains("\"state\":\"Completed\"", StringComparison.Ordinal));

        byte[] replaced = File.ReadAllBytes(archive);
        Assert.True(fixture.WaitListed("new.txt"), fixture.Frame());
        fixture.Key("F6");
        Assert.Contains("Moving into a compressed stream is unavailable", fixture.Frame(), StringComparison.Ordinal);
        File.WriteAllText(Path.Join(fixture.Source, "other.txt"), "other payload");
        fixture.Key("R", FileCat.Core.Commands.KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(frame => frame.Contains("other.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("A", FileCat.Core.Commands.KeyMods.Ctrl); fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REPLACE COMPRESSED PAYLOAD", StringComparison.Ordinal) &&
            frame.Contains("holds exactly one file", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("REPLACE"); fixture.Key("Enter");
        Assert.Equal(3, fixture.Journals().Length); Assert.Equal(replaced, File.ReadAllBytes(archive));
    }

    [Fact]
    public void Esc_in_the_archive_add_details_returns_to_the_review_with_its_typed_word()
    {
        // Esc goes back one level (M-56): from the details to the review, which keeps the reviewed addition and the word
        // typed so far; from the review, out, with the archive unchanged.
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-add-details-esc");
        string source = Path.Join(fixture.Source, "new.txt"), archive = Path.Join(fixture.Destination, "payload.txt.gz");
        File.WriteAllText(source, "new payload");
        using (var output = File.Create(archive))
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest)) gzip.Write("old payload"u8);
        byte[] before = File.ReadAllBytes(archive);
        Func<IFileSystemOperations, ProviderRegistry, JobManager> createJobs = (files, providers) =>
        {
            var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Gzip,
                (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"));
            return new JobManager(files, providers, fixture.Paths!.Journals, new([backend]), new NoStorageTransforms(),
                mutationCoordinator: fixture.Paths.MutationOwner);
        };
        fixture.Start(createJobs);
        Assert.True(fixture.WaitFor(frame => frame.Contains("new.txt", StringComparison.Ordinal) &&
            frame.Contains("payload.txt.gz", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab"); fixture.Key("End"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("payload.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End"); fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REPLACE COMPRESSED PAYLOAD", StringComparison.Ordinal) &&
            frame.Contains("One local file and the complete compressed stream are reviewed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("rep");
        fixture.Key("F3");
        Assert.Contains("F3/Esc Review", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("Escape");
        string back = fixture.Frame();
        Assert.Contains("REPLACE COMPRESSED PAYLOAD", back, StringComparison.Ordinal);
        Assert.Contains("Type replace > rep", back, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.DoesNotContain("REPLACE COMPRESSED PAYLOAD", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        Assert.Equal(before, File.ReadAllBytes(archive));
        Assert.Equal("new payload", File.ReadAllText(source));
    }

    [Fact]
    public void F6_skip_keeps_a_conflicting_original_and_removes_only_the_verified_new_root()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-move-skip");
        string conflict = Path.Join(fixture.Source, "notes.txt"), fresh = Path.Join(fixture.Source, "fresh.txt");
        File.WriteAllText(conflict, "local conflict");
        File.WriteAllText(fresh, "fresh bytes");
        string archive = Path.Join(fixture.Destination, "notes.tar");
        WriteTar(archive, extra: false);
        Func<IFileSystemOperations, ProviderRegistry, JobManager> createJobs = (files, providers) =>
        {
            var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"));
            return new JobManager(files, providers, fixture.Paths!.Journals, new([backend]), new NoStorageTransforms(),
                mutationCoordinator: fixture.Paths.MutationOwner);
        };
        fixture.Start(createJobs);
        Assert.True(fixture.WaitFor(frame => frame.Contains("fresh.txt", StringComparison.Ordinal) &&
            frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("A", FileCat.Core.Commands.KeyMods.Ctrl);
        fixture.Key("F6");
        Assert.True(fixture.WaitFor(frame => frame.Contains("MOVE INTO ARCHIVE", StringComparison.Ordinal) &&
            frame.Contains("ROOTS 2 of 2", StringComparison.Ordinal) &&
            frame.Contains("Local roots and the complete archive are reviewed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("CONFLICTS  SKIP", StringComparison.Ordinal) &&
            frame.Contains("Source roots reviewed again", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("MOVE");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 && !File.Exists(fresh)), fixture.Frame());
        Assert.Equal("local conflict", File.ReadAllText(conflict));
        using var input = File.OpenRead(archive);
        using var reader = new TarReader(input);
        var old = reader.GetNextEntry();
        Assert.Equal("notes.txt", old?.Name);
        using var oldText = new StreamReader(old!.DataStream!);
        Assert.Equal("original member", oldText.ReadToEnd());
        var added = reader.GetNextEntry();
        Assert.Equal("fresh.txt", added?.Name);
        using var addedText = new StreamReader(added!.DataStream!);
        Assert.Equal("fresh bytes", addedText.ReadToEnd());
        Assert.Null(reader.GetNextEntry());
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains("\"state\":\"CompletedWithIssues\"", journal, StringComparison.Ordinal);
    }

    [Fact]
    public void A_move_word_typed_before_help_is_cleared_when_help_closes_and_asked_again()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-move-word");
        string source = Path.Join(fixture.Source, "move.txt");
        File.WriteAllText(source, "move original");
        string archive = Path.Join(fixture.Destination, "notes.tar");
        WriteTar(archive, extra: false);
        byte[] before = File.ReadAllBytes(archive);
        fixture.Start((files, providers) => new JobManager(files, providers, fixture.Paths!.Journals,
            new([UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"))]), new NoStorageTransforms(),
            mutationCoordinator: fixture.Paths.MutationOwner));
        Assert.True(fixture.WaitFor(frame => frame.Contains("move.txt", StringComparison.Ordinal) &&
            frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("F6");
        Assert.True(fixture.WaitFor(frame => frame.Contains("MOVE INTO ARCHIVE", StringComparison.Ordinal) &&
            frame.Contains("Local roots and the complete archive are reviewed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("move");
        Assert.Contains("Type move > move", fixture.Frame(), StringComparison.Ordinal);
        // Help closes onto the review: the key that closed it may still repeat, so the word typed before never counts
        // (C-01), and Enter asks for it again instead of opening a question.
        fixture.Key("F1");
        fixture.Key("Escape");
        Assert.DoesNotContain("Type move > move", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Null(fixture.Session!.OpenQuestionForTests);
        Assert.Contains("Type move, then press Enter", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        Assert.Equal(before, File.ReadAllBytes(archive));
        Assert.True(File.Exists(source));
    }

    [Fact]
    public void The_add_review_keeps_its_INSIDE_label_for_a_deep_folder_in_the_archive()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-add-inside");
        File.WriteAllText(Path.Join(fixture.Source, "add.txt"), "add");
        string tree = Path.Join(fixture.Root, "tree");
        string[] folders = ["a-rather-long-folder-name", "another-rather-long-folder", "and-a-third-long-folder-name"];
        string deep = Path.Join([tree, .. folders]);
        Directory.CreateDirectory(deep);
        File.WriteAllText(Path.Join(deep, "inner.txt"), "inner");
        System.Formats.Tar.TarFile.CreateFromDirectory(tree, Path.Join(fixture.Destination, "deep.tar"), includeBaseDirectory: false);
        fixture.Start((files, providers) => new JobManager(files, providers, fixture.Paths!.Journals,
            new([UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"))]), new NoStorageTransforms(),
            mutationCoordinator: fixture.Paths.MutationOwner));
        Assert.True(fixture.WaitFor(frame => frame.Contains("add.txt", StringComparison.Ordinal) &&
            frame.Contains("deep.tar", StringComparison.Ordinal)), fixture.Frame());
        // TARGET three folders deep inside the TAR.
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("Enter");
        foreach (string folder in folders)
        {
            Assert.True(fixture.WaitFor(frame => frame.Contains(folder[..9], StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("Home");
            fixture.Key("Down");
            fixture.Key("Enter");
        }
        Assert.True(fixture.WaitFor(frame => frame.Contains("inner.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("ADD TO ARCHIVE", StringComparison.Ordinal)), fixture.Frame());
        // The labels stay whole, INSIDE's too: the member path is cut in its middle (review round 3, L11).
        foreach (var (width, height) in new[] { (80, 24), (60, 18) })
        {
            string[] rows = fixture.Frame(width, height).Split('\n');
            Assert.StartsWith("FROM     ", rows[2], StringComparison.Ordinal);
            Assert.StartsWith("ARCHIVE  ", rows[3], StringComparison.Ordinal);
            Assert.StartsWith("INSIDE   ", rows[4], StringComparison.Ordinal);
        }
        fixture.Key("Escape");
    }

    [Fact]
    public void The_add_and_move_reviews_name_the_word_their_rule_needs_in_their_keys_and_message()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-add-words");
        File.WriteAllText(Path.Join(fixture.Source, "move.txt"), "move original");
        WriteTar(Path.Join(fixture.Destination, "notes.tar"), extra: false);
        fixture.Start((files, providers) => new JobManager(files, providers, fixture.Paths!.Journals,
            new([UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"))]), new NoStorageTransforms(),
            mutationCoordinator: fixture.Paths.MutationOwner));
        Assert.True(fixture.WaitFor(frame => frame.Contains("move.txt", StringComparison.Ordinal) &&
            frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        // F2 twice: Ask, then Skip, then Replace, which asks for a word (M-54) that the keys and the message name (M-44).
        void ToReplace()
        {
            fixture.Key("F2");
            Assert.True(fixture.WaitFor(frame => frame.Contains("CONFLICTS  SKIP", StringComparison.Ordinal) &&
                frame.Contains("Source roots reviewed again", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("F2");
            Assert.True(fixture.WaitFor(frame => frame.Contains("CONFLICTS  REPLACE", StringComparison.Ordinal) &&
                frame.Contains("Source roots reviewed again", StringComparison.Ordinal)), fixture.Frame());
        }
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("ADD TO ARCHIVE", StringComparison.Ordinal) &&
            frame.Contains("Local roots and the complete archive are reviewed", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("Enter Add   F9 Queue   F2 Conflicts", fixture.Frame(120, 24), StringComparison.Ordinal);
        ToReplace();
        string add = fixture.Frame(120, 24);
        Assert.Contains("Type replace, then Enter   F9 Queue   F2 Conflicts", add, StringComparison.Ordinal);
        Assert.Contains("Type replace, then Enter starts or F9 queues this exact selection.", add, StringComparison.Ordinal);
        Assert.Contains("Type replace, Enter  F9 Queue  F2 Rule", fixture.Frame(60, 18), StringComparison.Ordinal);
        // At 80 columns F9 is named with the rest (review round 2, #7).
        Assert.Contains("Type replace, Enter  F9 Queue  F2 Rule  F3 Paths  F4 Hidden  Esc Keep", fixture.Frame(80, 24), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => !frame.Contains("ADD TO ARCHIVE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F6");
        Assert.True(fixture.WaitFor(frame => frame.Contains("MOVE INTO ARCHIVE", StringComparison.Ordinal) &&
            frame.Contains("Local roots and the complete archive are reviewed", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("Type move, then Enter   F9 Queue   F2 Conflicts", fixture.Frame(120, 24), StringComparison.Ordinal);
        string move = fixture.Frame(80, 24);
        Assert.Contains("Type move, Enter  F9 Queue  F2 Rule  F3 Paths  F4 Hidden  Esc Keep", move, StringComparison.Ordinal);
        // The labels stay whole on a review that can remove local originals; a long path is cut in its middle (#8).
        string[] rows = move.Split('\n');
        Assert.StartsWith("FROM     ", rows[2], StringComparison.Ordinal);
        Assert.StartsWith("ARCHIVE  ", rows[3], StringComparison.Ordinal);
        ToReplace();
        Assert.Contains("Type move and replace, then Enter   F9 Queue   F2 Conflicts", fixture.Frame(120, 24), StringComparison.Ordinal);
        Assert.Contains("Type move and replace, Enter  F9 Queue  F2 Rule  F3 Paths  F4 Hidden  Esc Keep", fixture.Frame(80, 24),
            StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void F6_moves_a_reviewed_local_file_only_after_verified_archive_publication()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-move");
        string source = Path.Join(fixture.Source, "move.txt");
        File.WriteAllText(source, "move original");
        string archive = Path.Join(fixture.Destination, "notes.tar");
        WriteTar(archive, extra: false);
        byte[] before = File.ReadAllBytes(archive);
        Func<IFileSystemOperations, ProviderRegistry, JobManager> createJobs = (files, providers) =>
        {
            var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"));
            return new JobManager(files, providers, fixture.Paths!.Journals, new([backend]), new NoStorageTransforms(),
                mutationCoordinator: fixture.Paths.MutationOwner);
        };
        fixture.Start(createJobs);
        Assert.True(fixture.WaitFor(frame => frame.Contains("move.txt", StringComparison.Ordinal) &&
            frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("F6");
        Assert.True(fixture.WaitFor(frame => frame.Contains("MOVE INTO ARCHIVE", StringComparison.Ordinal) &&
            frame.Contains("Local roots and the complete archive are reviewed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Contains("Type move, then press Enter", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(archive));
        Assert.Equal("move original", File.ReadAllText(source));
        Assert.Empty(fixture.Journals());
        fixture.Type("MOVE");
        File.WriteAllText(source, "changed after review");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.Equal(before, File.ReadAllBytes(archive));
        Assert.Equal("changed after review", File.ReadAllText(source));
        Assert.Contains("\"state\":\"Failed\"", File.ReadAllText(Assert.Single(fixture.Journals())));

        fixture.Key("R", FileCat.Core.Commands.KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(frame => frame.Contains("move.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F6");
        Assert.True(fixture.WaitFor(frame => frame.Contains("MOVE INTO ARCHIVE", StringComparison.Ordinal) &&
            frame.Contains("Local roots and the complete archive are reviewed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("MOVE");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 2 && !File.Exists(source)), fixture.Frame());
        using var input = File.OpenRead(archive);
        using var reader = new TarReader(input);
        var old = reader.GetNextEntry();
        Assert.Equal("notes.txt", old?.Name);
        using var oldText = new StreamReader(old!.DataStream!);
        Assert.Equal("original member", oldText.ReadToEnd());
        var moved = reader.GetNextEntry();
        Assert.Equal("move.txt", moved?.Name);
        using var movedText = new StreamReader(moved!.DataStream!);
        Assert.Equal("changed after review", movedText.ReadToEnd());
        Assert.Null(reader.GetNextEntry());
        Assert.Contains(fixture.Journals(), path =>
            File.ReadAllText(path).Contains("\"state\":\"Completed\"", StringComparison.Ordinal));
    }

    [Fact]
    public void F5_excludes_hidden_local_marks_and_refuses_a_target_changed_after_native_review()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-add-hidden");
        string one = Path.Join(fixture.Source, "one.txt"), two = Path.Join(fixture.Source, "two.txt");
        File.WriteAllText(one, "one byte set");
        File.WriteAllText(two, "two byte set");
        string archive = Path.Join(fixture.Destination, "notes.tar");
        WriteTar(archive, extra: false);
        Func<IFileSystemOperations, ProviderRegistry, JobManager> createJobs = (files, providers) =>
        {
            var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"));
            return new JobManager(files, providers, fixture.Paths!.Journals, new([backend]), new NoStorageTransforms(),
                mutationCoordinator: fixture.Paths.MutationOwner);
        };
        fixture.Start(createJobs);
        Assert.True(fixture.WaitFor(frame => frame.Contains("one.txt", StringComparison.Ordinal) &&
            frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("A", FileCat.Core.Commands.KeyMods.Ctrl);
        fixture.Type("/");
        fixture.Type("one");
        fixture.Key("Enter");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("ROOTS 1 of 2", StringComparison.Ordinal) &&
            frame.Contains("Local roots and the complete archive are reviewed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("ROOTS 2 of 2", StringComparison.Ordinal) &&
            frame.Contains("Source roots reviewed again", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("ROOTS 1 of 2", StringComparison.Ordinal) &&
            frame.Contains("Source roots reviewed again", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        fixture.Key("F9");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        using (var input = File.OpenRead(archive))
        using (var reader = new TarReader(input))
        {
            Assert.Equal("notes.txt", reader.GetNextEntry()?.Name);
            var added = reader.GetNextEntry();
            Assert.Equal("one.txt", added?.Name);
            using var text = new StreamReader(added!.DataStream!);
            Assert.Equal("one byte set", text.ReadToEnd());
            Assert.Null(reader.GetNextEntry());
        }
        Assert.Equal("two byte set", File.ReadAllText(two));

        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Local roots and the complete archive are reviewed", StringComparison.Ordinal)), fixture.Frame());
        WriteTar(archive, extra: true);
        byte[] changed = File.ReadAllBytes(archive);
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 2), fixture.Frame());
        Assert.Equal(changed, File.ReadAllBytes(archive));
        Assert.Equal("one byte set", File.ReadAllText(one));
        Assert.Equal("two byte set", File.ReadAllText(two));
        Assert.Contains(fixture.Journals(), path =>
            File.ReadAllText(path).Contains("\"state\":\"Failed\"", StringComparison.Ordinal));
    }

    [Fact]
    public void F5_adds_a_reviewed_local_root_to_tar_and_refuses_a_later_changed_source()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-add");
        string source = Path.Join(fixture.Source, "added.txt");
        File.WriteAllText(source, "incoming bytes");
        string archive = Path.Join(fixture.Destination, "notes.tar");
        WriteTar(archive, extra: false);
        byte[] before = File.ReadAllBytes(archive);
        Func<IFileSystemOperations, ProviderRegistry, JobManager> createJobs = (files, providers) =>
        {
            var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"));
            return new JobManager(files, providers, fixture.Paths!.Journals, new([backend]), new NoStorageTransforms(),
                mutationCoordinator: fixture.Paths.MutationOwner);
        };
        fixture.Start(createJobs);
        Assert.True(fixture.WaitFor(frame => frame.Contains("added.txt", StringComparison.Ordinal) &&
            frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("ADD TO ARCHIVE", StringComparison.Ordinal) &&
            frame.Contains("Local roots and the complete archive are reviewed", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(before, File.ReadAllBytes(archive));
        Assert.Empty(fixture.Journals());
        Assert.Contains("F3 Paths", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("F3");
        string paths = fixture.Frame(60, 18);
        Assert.Contains("ADD TO ARCHIVE / ROOT", paths, StringComparison.Ordinal);
        string exact = string.Concat(paths.Split('\n').Select(line => line.Trim()));
        Assert.Contains(source, exact, StringComparison.Ordinal);
        Assert.Contains(archive, exact, StringComparison.Ordinal);
        Assert.Contains("MEMBER", paths, StringComparison.Ordinal);
        fixture.Key("F2");
        Assert.Contains("ADD TO ARCHIVE / ROOT", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Contains("CONFLICTS  ASK", fixture.Frame(60, 18), StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(archive));
        Assert.Empty(fixture.Journals());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 && !before.SequenceEqual(File.ReadAllBytes(archive))), fixture.Frame());
        byte[] saved = File.ReadAllBytes(archive);
        Assert.Equal("incoming bytes", File.ReadAllText(source));
        using (var input = File.OpenRead(archive))
        using (var reader = new TarReader(input))
        {
            var original = reader.GetNextEntry();
            Assert.Equal("notes.txt", original?.Name);
            using var oldText = new StreamReader(original!.DataStream!);
            Assert.Equal("original member", oldText.ReadToEnd());
            var added = reader.GetNextEntry();
            Assert.Equal("added.txt", added?.Name);
            using var addedText = new StreamReader(added!.DataStream!);
            Assert.Equal("incoming bytes", addedText.ReadToEnd());
        }
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())));

        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Local roots and the complete archive are reviewed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("CONFLICTS  SKIP", StringComparison.Ordinal) &&
            frame.Contains("Source roots reviewed again", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => true), fixture.Frame());
        Assert.Equal(2, fixture.Journals().Length);
        Assert.Contains(fixture.Journals(), path =>
            File.ReadAllText(path).Contains("\"state\":\"CompletedWithIssues\"", StringComparison.Ordinal));
        Assert.Equal(saved, File.ReadAllBytes(archive));
        Assert.Equal("incoming bytes", File.ReadAllText(source));

        File.WriteAllText(source, "approved replacement");
        fixture.Key("R", FileCat.Core.Commands.KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(frame => fixture.Session!.ActiveListingReady &&
            frame.Contains("added.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Local roots and the complete archive are reviewed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("CONFLICTS  SKIP", StringComparison.Ordinal) &&
            frame.Contains("Source roots reviewed again", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("CONFLICTS  REPLACE", StringComparison.Ordinal) &&
            frame.Contains("Source roots reviewed again", StringComparison.Ordinal)), fixture.Frame());
        // REPLACE asks for its word, then replaces without a question (M-54).
        fixture.Key("Enter");
        Assert.Contains("Type replace, then press Enter", fixture.Frame(160, 24), StringComparison.Ordinal);
        Assert.Equal(saved, File.ReadAllBytes(archive));
        fixture.Type("replace");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 3 && !saved.SequenceEqual(File.ReadAllBytes(archive))), fixture.Frame());
        Assert.DoesNotContain(fixture.Session!.Jobs, job => job.Decision is { Task.IsCompleted: false });
        saved = File.ReadAllBytes(archive);
        using (var input = File.OpenRead(archive))
        using (var reader = new TarReader(input))
        {
            _ = reader.GetNextEntry();
            var replaced = reader.GetNextEntry();
            Assert.Equal("added.txt", replaced?.Name);
            using var text = new StreamReader(replaced!.DataStream!);
            Assert.Equal("approved replacement", text.ReadToEnd());
        }
        Assert.Equal("approved replacement", File.ReadAllText(source));

        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Local roots and the complete archive are reviewed", StringComparison.Ordinal)), fixture.Frame());
        File.WriteAllText(source, "changed after review");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 4), fixture.Frame());
        Assert.Equal(saved, File.ReadAllBytes(archive));
        Assert.Equal("changed after review", File.ReadAllText(source));
        Assert.Contains(fixture.Journals(), path =>
            File.ReadAllText(path).Contains("\"state\":\"Failed\"", StringComparison.Ordinal));
    }

    [Fact]
    public void An_ask_conflict_question_shows_its_own_lines_and_skip_keeps_the_member()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-add-conflict-lines");
        File.WriteAllText(Path.Join(fixture.Source, "notes.txt"), "incoming bytes");
        string archive = Path.Join(fixture.Destination, "notes.tar");
        WriteTar(archive, extra: false);
        byte[] before = File.ReadAllBytes(archive);
        Func<IFileSystemOperations, ProviderRegistry, JobManager> createJobs = (files, providers) =>
        {
            var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"));
            return new JobManager(files, providers, fixture.Paths!.Journals, new([backend]), new NoStorageTransforms(),
                mutationCoordinator: fixture.Paths.MutationOwner);
        };
        fixture.Start(createJobs);
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => fixture.Session!.ActiveListingReady &&
            frame.Split('\n')[1].Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Local roots and the complete archive are reviewed", StringComparison.Ordinal) &&
            frame.Contains("CONFLICTS  ASK", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        fixture.Key("F12");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Waiting for your decision", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        string decision = fixture.Frame(100, 30);
        Assert.Contains("Names already in the archive", decision, StringComparison.Ordinal);
        // The message's own line breaks start lines: the sample name has a line of its own, and no \u{A} shows (M-61).
        Assert.DoesNotContain(@"\u{A}", decision, StringComparison.Ordinal);
        var lines = decision.Split('\n').Select(line => line.Trim()).ToArray();
        Assert.Contains(lines, line => line.EndsWith("Choose Skip to keep all existing members.", StringComparison.Ordinal));
        Assert.Contains("\"notes.txt\"", lines);
        // Enter takes the safe default, Skip: the member stays.
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.Equal(before, File.ReadAllBytes(archive));
    }

    [Fact]
    public void F8_removes_a_complete_folder_scope_and_refuses_a_later_changed_archive()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-folder-remove");
        string archive = Path.Join(fixture.Source, "notes.tar");
        WriteFolderTar(archive);
        Func<IFileSystemOperations, ProviderRegistry, JobManager> createJobs = (files, providers) =>
        {
            var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"));
            return new JobManager(files, providers, fixture.Paths!.Journals, new([backend]), new NoStorageTransforms(),
                mutationCoordinator: fixture.Paths.MutationOwner);
        };
        fixture.Start(createJobs);
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("docs/", StringComparison.Ordinal) &&
            frame.Contains("other.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXACT SCOPE  2 stored entries", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        fixture.Type("DELETE");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())));
        using (var input = File.OpenRead(archive))
        using (var reader = new TarReader(input))
        {
            var sibling = reader.GetNextEntry();
            Assert.Equal("other.txt", sibling?.Name);
            using var text = new StreamReader(sibling!.DataStream!);
            Assert.Equal("beside", text.ReadToEnd());
            Assert.Null(reader.GetNextEntry());
        }
        Assert.True(fixture.WaitFor(frame => frame.Contains("other.txt", StringComparison.Ordinal) &&
            !frame.Contains("docs/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXACT SCOPE  1 stored", StringComparison.Ordinal)), fixture.Frame());
        WriteTar(archive, extra: true);
        byte[] changed = File.ReadAllBytes(archive);
        fixture.Type("DELETE");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 2), fixture.Frame());
        Assert.Equal(changed, File.ReadAllBytes(archive));
        Assert.Contains(fixture.Journals(), path =>
            File.ReadAllText(path).Contains("\"state\":\"Failed\"", StringComparison.Ordinal));
    }

    [Fact]
    public void F8_removes_only_visible_marked_members_after_exact_typed_consent()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-remove");
        string archive = Path.Join(fixture.Source, "notes.tar");
        WriteTar(archive, extra: true);
        byte[] before = File.ReadAllBytes(archive);
        Func<IFileSystemOperations, ProviderRegistry, JobManager> createJobs = (files, providers) =>
        {
            var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"));
            return new JobManager(files, providers, fixture.Paths!.Journals, new([backend]), new NoStorageTransforms(),
                mutationCoordinator: fixture.Paths.MutationOwner);
        };
        fixture.Start(createJobs);
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal) &&
            frame.Contains("other.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("A", FileCat.Core.Commands.KeyMods.Ctrl);
        fixture.Type("/");
        fixture.Type("notes");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal) &&
            !frame.Contains("other.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("ROOTS 1 of 2", StringComparison.Ordinal) &&
            frame.Contains("EXACT SCOPE  1 stored", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(before, File.ReadAllBytes(archive));
        Assert.Empty(fixture.Journals());
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("ROOTS 2 of 2", StringComparison.Ordinal) &&
            frame.Contains("EXACT SCOPE  2 stored", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("ROOTS 1 of 2", StringComparison.Ordinal) &&
            frame.Contains("EXACT SCOPE  1 stored", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Contains("Type delete, then press Enter", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(archive));
        Assert.Empty(fixture.Journals());
        fixture.Type("DELETE");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 && !before.SequenceEqual(File.ReadAllBytes(archive))), fixture.Frame());
        using var input = File.OpenRead(archive);
        using var reader = new TarReader(input);
        var saved = Assert.IsType<UstarTarEntry>(reader.GetNextEntry());
        Assert.Equal("other.txt", saved.Name);
        using var body = new StreamReader(saved.DataStream!);
        Assert.Equal("someone else's member", body.ReadToEnd());
        Assert.Null(reader.GetNextEntry());
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())));
    }

    [Fact]
    public void F2_renames_a_reviewed_archive_folder_with_its_descendants_and_keeps_siblings()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-folder-rename");
        string archive = Path.Join(fixture.Source, "notes.tar");
        WriteFolderTar(archive);
        Func<IFileSystemOperations, ProviderRegistry, JobManager> createJobs = (files, providers) =>
        {
            var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"));
            return new JobManager(files, providers, fixture.Paths!.Journals, new([backend]), new NoStorageTransforms(),
                mutationCoordinator: fixture.Paths.MutationOwner);
        };
        fixture.Start(createJobs);
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("docs/", StringComparison.Ordinal) &&
            frame.Contains("other.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("F2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready to review this exact rename", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", FileCat.Core.Commands.KeyMods.Ctrl);
        fixture.Type("manuals");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())));
        using var input = File.OpenRead(archive);
        using var reader = new TarReader(input);
        var saved = new Dictionary<string, string>(StringComparer.Ordinal);
        TarEntry? entry;
        while ((entry = reader.GetNextEntry()) is not null)
        {
            using var body = entry.DataStream is null ? null : new StreamReader(entry.DataStream);
            saved.Add(entry.Name, body?.ReadToEnd() ?? "");
        }
        Assert.Equal(3, saved.Count);
        Assert.Equal("", saved["manuals/"]);
        Assert.Equal("inside", saved["manuals/readme.txt"]);
        Assert.Equal("beside", saved["other.txt"]);
    }

    [Fact]
    public void F2_renames_one_reviewed_member_and_refuses_an_occupied_archive_name()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-rename");
        string archive = Path.Join(fixture.Source, "notes.tar");
        WriteTar(archive, extra: true);
        byte[] before = File.ReadAllBytes(archive);
        Func<IFileSystemOperations, ProviderRegistry, JobManager> createJobs = (files, providers) =>
        {
            var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"));
            return new JobManager(files, providers, fixture.Paths!.Journals, new([backend]), new NoStorageTransforms(),
                mutationCoordinator: fixture.Paths.MutationOwner);
        };
        fixture.Start(createJobs);
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal) &&
            frame.Contains("other.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("F2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready to review this exact rename", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(before, File.ReadAllBytes(archive));
        Assert.Empty(fixture.Journals());
        fixture.Key("U", FileCat.Core.Commands.KeyMods.Ctrl);
        fixture.Type("renamed.txt");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 && !before.SequenceEqual(File.ReadAllBytes(archive))), fixture.Frame());
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())));
        using (var input = File.OpenRead(archive))
        using (var reader = new TarReader(input))
        {
            var renamed = reader.GetNextEntry();
            Assert.Equal("renamed.txt", renamed?.Name);
            using var renamedText = new StreamReader(renamed!.DataStream!);
            Assert.Equal("original member", renamedText.ReadToEnd());
            var other = reader.GetNextEntry();
            Assert.Equal("other.txt", other?.Name);
            using var otherText = new StreamReader(other!.DataStream!);
            Assert.Equal("someone else's member", otherText.ReadToEnd());
        }
        Assert.True(fixture.WaitFor(frame => frame.Contains("renamed.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready to review this exact rename", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", FileCat.Core.Commands.KeyMods.Ctrl);
        fixture.Type("other.txt");
        byte[] saved = File.ReadAllBytes(archive);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("A member or folder already has that name", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(saved, File.ReadAllBytes(archive));
        Assert.Single(fixture.Journals());

        fixture.Key("Escape");
        fixture.Key("End");
        WriteTar(archive, extra: true);
        byte[] changed = File.ReadAllBytes(archive);
        fixture.Key("F2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Cannot rename this member", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(changed, File.ReadAllBytes(archive));
        Assert.Single(fixture.Journals());
    }

    [Fact]
    public void A_page_s_whole_message_says_Esc_goes_back_without_naming_a_review()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-folder-message");
        WriteTar(Path.Join(fixture.Source, "notes.tar"), extra: false);
        fixture.Start((files, providers) => new JobManager(files, providers, fixture.Paths!.Journals,
            new([UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"))]), new NoStorageTransforms(),
            mutationCoordinator: fixture.Paths.MutationOwner));
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F7");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready to review this exact new folder", StringComparison.Ordinal)), fixture.Frame());
        // F3 shows the page's whole message in every stage (M-53), a refusal or a password's among them, which are no
        // reviews: its footer says Esc goes back, and names no review.
        fixture.Key("F3");
        string[] rows = fixture.Frame(60, 18).Split('\n');
        Assert.Contains("FULL MESSAGE", rows[0], StringComparison.Ordinal);
        Assert.Equal("Up/Down PgUp/PgDn Scroll   Esc Back", rows[^1].TrimEnd());
        fixture.Key("Escape");
        Assert.Contains("Ready to review this exact new folder", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
    }

    [Fact]
    public void F7_creates_one_reviewed_folder_entry_and_preserves_existing_tar_members()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-folder");
        string archive = Path.Join(fixture.Source, "notes.tar");
        WriteTar(archive, extra: false);
        byte[] before = File.ReadAllBytes(archive);
        Func<IFileSystemOperations, ProviderRegistry, JobManager> createJobs = (files, providers) =>
        {
            var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"));
            return new JobManager(files, providers, fixture.Paths!.Journals, new([backend]), new NoStorageTransforms(),
                mutationCoordinator: fixture.Paths.MutationOwner);
        };
        fixture.Start(createJobs);
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F7");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready to review this exact new folder", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(before, File.ReadAllBytes(archive));
        Assert.Empty(fixture.Journals());
        fixture.Type("docs");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 && !before.SequenceEqual(File.ReadAllBytes(archive))), fixture.Frame());
        using (var input = File.OpenRead(archive))
        using (var reader = new TarReader(input))
        {
            var original = reader.GetNextEntry();
            Assert.Equal("notes.txt", original?.Name);
            using var text = new StreamReader(original!.DataStream!);
            Assert.Equal("original member", text.ReadToEnd());
            var created = reader.GetNextEntry();
            Assert.Equal("docs/", created?.Name);
            Assert.Equal(TarEntryType.Directory, created?.EntryType);
            Assert.Null(reader.GetNextEntry());
        }
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())));
        Assert.True(fixture.WaitFor(frame => frame.Contains("docs/", StringComparison.Ordinal)), fixture.Frame());

        fixture.Key("F7");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready to review this exact new folder", StringComparison.Ordinal)), fixture.Frame());
        byte[] saved = File.ReadAllBytes(archive);
        fixture.Type("docs");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("A member or folder already has that name", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(saved, File.ReadAllBytes(archive));
        Assert.Single(fixture.Journals());

        fixture.Key("Escape");
        fixture.Key("F7");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready to review this exact new folder", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("late");
        WriteTar(archive, extra: true);
        byte[] changed = File.ReadAllBytes(archive);
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 2), fixture.Frame());
        Assert.Equal(changed, File.ReadAllBytes(archive));
        Assert.Contains(fixture.Journals(), path =>
            File.ReadAllText(path).Contains("\"state\":\"Failed\"", StringComparison.Ordinal));
    }

    [Fact]
    public void An_archive_edit_discard_finished_under_help_returns_to_the_archive_with_its_outcome()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-edit-discard-help");
        string archive = Path.Join(fixture.Source, "notes.tar");
        WriteTar(archive, extra: false);
        byte[] before = File.ReadAllBytes(archive);
        TerminalHandoff.EnvironmentForTest.Value = name => name == "VISUAL" ? "/bin/true" : null;
        try
        {
            Func<IFileSystemOperations, ProviderRegistry, JobManager> createJobs = (files, providers) =>
            {
                var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                    (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                    (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                    (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"));
                return new JobManager(files, providers, fixture.Paths!.Journals, new([backend]), new NoStorageTransforms(),
                    mutationCoordinator: fixture.Paths.MutationOwner);
            };
            var session = fixture.Start(createJobs);
            Assert.True(fixture.WaitFor(frame => frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("End");
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal) &&
                session.ActiveListingReady), fixture.Frame());
            fixture.Key("End");
            fixture.Key("F4");
            Assert.True(fixture.WaitFor(frame => frame.Contains("private copy is retained", StringComparison.OrdinalIgnoreCase)), fixture.Frame());
            // H-09: the discard finishes while Help is open; Help stays, and Esc shows its outcome, never a blank page.
            fixture.Key("F8");
            session.OnPaste("discard");
            fixture.Key("Enter");
            fixture.Key("F1");
            Assert.True(fixture.WaitUnder(frame => frame.Contains("Discarded the private edit", StringComparison.Ordinal),
                frame => frame.Contains("KEY ATLAS", StringComparison.Ordinal)), session.RenderWorkingPageForTests(80, 24));
            fixture.Key("Escape");
            string after = fixture.Frame();
            Assert.Contains("Discarded the private edit", after, StringComparison.Ordinal);
            Assert.Contains("notes.txt", after, StringComparison.Ordinal);
            Assert.Equal("Panels", fixture.Stack);
            Assert.Equal(before, File.ReadAllBytes(archive));
        }
        finally { TerminalHandoff.EnvironmentForTest.Value = null; }
    }

    [Fact]
    public void A_cut_archive_message_ends_in_a_mark_and_F3_shows_its_advice_at_60_by_18()
    {
        // A refused direct edit's reason is cut at 60x18 with a mark that names F3, and F3 shows the whole message with its
        // advice, in the Failed stage too (M-53).
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-edit-refused-message");
        string archive = Path.Join(fixture.Source, "notes.tar");
        WriteTar(archive, extra: false);
        byte[] before = File.ReadAllBytes(archive);
        Func<IFileSystemOperations, ProviderRegistry, JobManager> createJobs = (files, providers) =>
        {
            var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"));
            return new JobManager(files, providers, fixture.Paths!.Journals, new([backend]), new NoStorageTransforms(),
                mutationCoordinator: fixture.Paths.MutationOwner);
        };
        var session = fixture.Start(createJobs);
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal) &&
            session.ActiveListingReady), fixture.Frame());
        // The direct edit's preparation meets an access error naming the archive, as .NET words one: a long reason.
        session.ArchiveEditFailureForTests = () => new UnauthorizedAccessException($"Access to the path '{archive}' is denied.");
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Direct edit was refused", StringComparison.Ordinal)), fixture.Frame());
        string narrow = fixture.Frame(60, 18);
        Assert.True(narrow.Contains(TerminalText.CutMark + " F3 shows all", StringComparison.Ordinal), narrow);
        Assert.DoesNotContain("separate copy", narrow, StringComparison.Ordinal);
        fixture.Key("F3");
        string full = string.Join(" ", fixture.Frame(60, 18).Split('\n').Select(row => row.Trim()));
        Assert.Contains("NOTICE", full, StringComparison.Ordinal);
        Assert.Contains("Extract with F5 to edit a separate copy.", full, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("Direct edit was refused", fixture.Frame(60, 18), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        Assert.Equal(before, File.ReadAllBytes(archive));
    }

    [Fact]
    public void An_unchanged_archive_commit_takes_no_paste_and_its_enter_commits()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-edit-paste");
        string archive = Path.Join(fixture.Source, "notes.tar");
        WriteTar(archive, extra: false);
        byte[] before = File.ReadAllBytes(archive);
        TerminalHandoff.EnvironmentForTest.Value = name => name == "VISUAL" ? "/bin/true" : null;
        try
        {
            var session = fixture.Start((files, providers) => new JobManager(files, providers, fixture.Paths!.Journals,
                new([UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                    (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                    (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                    (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"))]), new NoStorageTransforms(),
                mutationCoordinator: fixture.Paths.MutationOwner));
            Assert.True(fixture.WaitFor(frame => frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("End");
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal) &&
                session.ActiveListingReady), fixture.Frame());
            fixture.Key("End");
            fixture.Key("F4");
            Assert.True(fixture.WaitFor(frame => frame.Contains("private copy is retained", StringComparison.OrdinalIgnoreCase)), fixture.Frame());
            fixture.Key("Enter");
            var handoff = Assert.IsType<TerminalHandoff>(session.TakeHandoff());
            File.WriteAllText(Assert.IsType<string>(handoff.EditedPath), "edited member");
            session.HandoffFinished(handoff, 0);
            Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(frame => frame.Contains("archive and member match the baseline", StringComparison.Ordinal)), fixture.Frame());
            // The archive is unchanged, so no word is asked and no field shows: a paste goes nowhere, as typing does, and
            // Enter, after the question of C-01 (the Enter that began the review may repeat), commits: the archive twin of
            // M-73.
            session.OnPaste("x");
            fixture.Type("y");
            Assert.DoesNotContain("rebase", fixture.Frame(), StringComparison.Ordinal);
            fixture.Key("Enter");
            Assert.Equal("Commit the edit to the archive? Y commits it, Esc goes back.", session.OpenQuestionForTests);
            fixture.Key("Y");
            Assert.True(fixture.WaitIdle(() => !before.SequenceEqual(File.ReadAllBytes(archive)) && fixture.Journals().Length == 1),
                fixture.Frame());
            Assert.True(fixture.WaitFor(frame => frame.Contains("Committed and verified", StringComparison.Ordinal)), fixture.Frame());
        }
        finally { TerminalHandoff.EnvironmentForTest.Value = null; }
    }

    [Fact]
    public void F4_keeps_a_private_member_until_explicit_commit_then_verifies_the_saved_tar()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-edit");
        string archive = Path.Join(fixture.Source, "notes.tar");
        WriteTar(archive, extra: false);
        byte[] before = File.ReadAllBytes(archive);
        TerminalHandoff.EnvironmentForTest.Value = name => name == "VISUAL" ? "/bin/true" : null;
        try
        {
            Func<IFileSystemOperations, ProviderRegistry, JobManager> createJobs = (files, providers) =>
            {
                var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                    (nonce, _) => ProbeChild.Start(nonce, "archive-assess-v2"),
                    (nonce, _) => ProbeChild.Start(nonce, "archive-transform-v2"),
                    (nonce, _) => ProbeChild.Start(nonce, "archive-verify-v2"));
                return new JobManager(files, providers, fixture.Paths!.Journals, new([backend]), new NoStorageTransforms(),
                    mutationCoordinator: fixture.Paths.MutationOwner);
            };
            var session = fixture.Start(createJobs);
            Assert.True(fixture.WaitFor(frame => frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("End");
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal) &&
                session.ActiveListingReady), fixture.Frame());
            fixture.Key("End");
            fixture.Key("F4");
            Assert.True(fixture.WaitFor(frame => frame.Contains("private copy is retained", StringComparison.OrdinalIgnoreCase)), fixture.Frame());
            Assert.Contains("F3 Paths", fixture.Frame(60, 18), StringComparison.Ordinal);
            fixture.Key("F3");
            string pathEvidence = fixture.Frame(60, 18);
            Assert.Contains("PRIVATE ARCHIVE / PATHS", pathEvidence, StringComparison.Ordinal);
            Assert.Contains("Enter cannot commit", pathEvidence, StringComparison.Ordinal);
            Assert.Contains(archive, pathEvidence.Replace("\n", "", StringComparison.Ordinal), StringComparison.Ordinal);
            fixture.Key("Enter");
            Assert.Contains("PRIVATE ARCHIVE / PATHS", fixture.Frame(60, 18), StringComparison.Ordinal);
            fixture.Key("End");
            Assert.Contains("BASE MEMBER SHA-256", fixture.Frame(60, 18), StringComparison.Ordinal);
            fixture.Key("Escape");
            Assert.Equal(before, File.ReadAllBytes(archive));
            Assert.Empty(fixture.Journals());

            fixture.Key("Enter");
            var handoff = Assert.IsType<TerminalHandoff>(session.TakeHandoff());
            string privatePath = Assert.IsType<string>(handoff.EditedPath);
            Assert.NotEqual(archive, privatePath);
            File.WriteAllText(privatePath, "edited member");
            session.HandoffFinished(handoff, 0);
            Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
            Assert.Equal(before, File.ReadAllBytes(archive));

            fixture.Key("Escape");
            session = fixture.Restart(createJobs);
            fixture.Key("E");
            Assert.True(fixture.WaitFor(frame => frame.Contains("RETAINED EDITS", StringComparison.Ordinal) &&
                frame.Contains("notes.txt", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(frame => frame.Contains("PRIVATE ARCHIVE EDIT", StringComparison.Ordinal) &&
                frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
            Assert.Equal("edited member", File.ReadAllText(privatePath));
            Assert.Equal(before, File.ReadAllBytes(archive));

            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(frame => frame.Contains("archive and member match the baseline", StringComparison.Ordinal)), fixture.Frame());
            Assert.Contains("Enter commits the sealed private copy.",
                fixture.Frame(60, 18).Replace('\n', ' '), StringComparison.Ordinal);
            fixture.Key("F3");
            Assert.Contains("PRIVATE ARCHIVE / PATHS", fixture.Frame(60, 18), StringComparison.Ordinal);
            fixture.Key("End");
            Assert.Contains("REVIEWED ARCHIVE SHA-256", fixture.Frame(60, 18), StringComparison.Ordinal);
            fixture.Key("Enter");
            Assert.Equal(before, File.ReadAllBytes(archive));
            Assert.Empty(fixture.Journals());
            fixture.Key("Escape");
            Assert.Equal(before, File.ReadAllBytes(archive));
            fixture.Key("Escape");
            WriteTar(archive, extra: true);
            byte[] changed = File.ReadAllBytes(archive);
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(frame => frame.Contains("Type rebase", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("Enter");
            Assert.Contains("Type rebase, then press Enter", fixture.Frame(), StringComparison.Ordinal);
            Assert.Equal(changed, File.ReadAllBytes(archive));
            Assert.Empty(fixture.Journals());
            fixture.Type("REBASE");
            fixture.Key("Enter");
            Assert.True(fixture.WaitIdle(() => !changed.SequenceEqual(File.ReadAllBytes(archive)) && fixture.Journals().Length == 1), fixture.Frame());
            Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Unchanged", StringComparison.Ordinal)), fixture.Frame());
            Assert.Contains("Committed and verified", fixture.Frame(), StringComparison.Ordinal);
            Assert.Equal("edited member", File.ReadAllText(privatePath));
            using var input = File.OpenRead(archive);
            using var reader = new TarReader(input);
            using var saved = reader.GetNextEntry()?.DataStream;
            Assert.NotNull(saved);
            using var text = new StreamReader(saved);
            Assert.Equal("edited member", text.ReadToEnd());
            using var other = reader.GetNextEntry()?.DataStream;
            Assert.NotNull(other);
            using var otherText = new StreamReader(other);
            Assert.Equal("someone else's member", otherText.ReadToEnd());
            Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())));

            // TARGET and the new name are checked off the loop (review round 2, #3).
            fixture.Key("F5");
            Assert.True(fixture.WaitFor(frame => frame.Contains("New local path", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("Enter");
            string saveCopy = Path.Join(fixture.Destination, "notes.txt");
            Assert.True(fixture.WaitFor(frame => File.Exists(saveCopy) && frame.Contains("Saved a separate copy", StringComparison.Ordinal)), fixture.Frame());
            Assert.Equal("edited member", File.ReadAllText(saveCopy));
            fixture.Key("F5");
            Assert.True(fixture.WaitFor(frame => frame.Contains("New local path", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(frame => frame.Contains("Choose a new file", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("Escape");
            // F5's TARGET check answers while Help covers the page: the path fills the edit page's own field, never Help's
            // (review round 3, M3).
            using (HeldLane.Check(session.IoForTests, fixture.Destination))
            {
                fixture.Key("F5");
                fixture.Key("F1");
            }
            Assert.False(SpinWait.SpinUntil(() => { fixture.Frame(); return session.FieldTextForTests.Length > 0; },
                TimeSpan.FromSeconds(1)), "Help's field took " + session.FieldTextForTests);
            fixture.Key("Escape");
            Assert.True(fixture.WaitFor(_ => fixture.Frame(200, 24).Contains("New local path > " + saveCopy,
                StringComparison.Ordinal)), fixture.Frame(200, 24));
            fixture.Key("Escape");
            fixture.Key("F8");
            session.OnPaste("DISCARD");
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(frame => frame.Contains("Discarded the private edit", StringComparison.Ordinal)), fixture.Frame());
            Assert.False(File.Exists(privatePath));
            Assert.Equal("edited member", File.ReadAllText(saveCopy));
            Assert.Single(fixture.Journals());
        }
        finally { TerminalHandoff.EnvironmentForTest.Value = null; }
    }

    internal static void WriteTar(string path, bool extra)
    {
        using var output = File.Create(path);
        using var tar = new TarWriter(output, TarEntryFormat.Ustar);
        using (var original = new MemoryStream("original member"u8.ToArray()))
            tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "notes.txt")
            { DataStream = original, ModificationTime = DateTimeOffset.FromUnixTimeSeconds(1700000000) });
        if (extra)
            using (var addition = new MemoryStream("someone else's member"u8.ToArray()))
                tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "other.txt")
                { DataStream = addition, ModificationTime = DateTimeOffset.FromUnixTimeSeconds(1700000000) });
    }

    private static void WriteFolderTar(string path)
    {
        using var output = File.Create(path);
        using var tar = new TarWriter(output, TarEntryFormat.Ustar);
        tar.WriteEntry(new UstarTarEntry(TarEntryType.Directory, "docs/"));
        using var child = new MemoryStream("inside"u8.ToArray());
        tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "docs/readme.txt") { DataStream = child });
        using var sibling = new MemoryStream("beside"u8.ToArray());
        tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "other.txt") { DataStream = sibling });
    }

    internal sealed class ProbeChild(Process process, AnonymousPipeServerStream cancellation) : IArchiveWorkerProcess
    {
        private bool _disposed;
        private uint _exit;
        private TimeSpan _cpu;
        public Stream Input => process.StandardInput.BaseStream;
        public Stream Output => process.StandardOutput.BaseStream;
        public bool HasExited => _disposed || process.HasExited;
        public uint ExitCode => _disposed ? _exit : (uint)process.ExitCode;
        public TimeSpan TotalProcessorTime
        {
            get
            {
                if (_disposed) return _cpu;
                try { return _cpu = process.TotalProcessorTime; }
                catch (Exception error) when ((error is System.ComponentModel.Win32Exception or InvalidOperationException) && process.HasExited)
                { return _cpu; }
            }
        }
        public bool ErrorLimitExceeded => false;
        public void RequestCancellation() => cancellation.Dispose();
        public void Kill() { if (!_disposed && !process.HasExited) process.Kill(entireProcessTree: true); }
        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            Kill();
            await process.WaitForExitAsync(CancellationToken.None);
            _exit = (uint)process.ExitCode;
            cancellation.Dispose(); process.Dispose(); _disposed = true;
        }
        public static ProbeChild Start(Guid nonce, string role)
        {
            var output = new DirectoryInfo(AppContext.BaseDirectory);
            string probe;
            if (output.Parent?.Name == "FileCat.Terminal.Tests" && output.Parent.Parent?.Name == "bin")
            {
                // UseArtifactsOutput places each project's output beside the test project's folder.
                probe = Path.Join(output.Parent.Parent.FullName, "FileCat.WorkerProbe", output.Name,
                    "FileCat.WorkerProbe.dll");
            }
            else
            {
                var checkout = output;
                while (checkout is not null && !File.Exists(Path.Join(checkout.FullName, "FileCat.slnx")))
                    checkout = checkout.Parent;
                if (checkout is null) throw new IOException("The worker test checkout was not found.");
                probe = Path.Join(checkout.FullName, "tests", "FileCat.WorkerProbe", "bin",
                    output.Parent!.Name, "net10.0", "FileCat.WorkerProbe.dll");
            }
            if (!File.Exists(probe)) throw new IOException("The current worker test probe is missing: " + probe);
            string runtime = new DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory()).Parent!.Parent!.Parent!.FullName;
            var start = new ProcessStartInfo(Path.Join(runtime, "dotnet"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true };
            foreach (string value in new[] { probe, role, nonce.ToString() }) start.ArgumentList.Add(value);
            var cancellation = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
            start.ArgumentList.Add(ArchiveWorkerCancellation.Argument);
            start.ArgumentList.Add(cancellation.GetClientHandleAsString());
            try
            {
                var process = Process.Start(start) ?? throw new IOException("Worker test child did not start.");
                cancellation.DisposeLocalCopyOfClientHandle();
                return new ProbeChild(process, cancellation);
            }
            catch { cancellation.Dispose(); throw; }
        }
    }
}
