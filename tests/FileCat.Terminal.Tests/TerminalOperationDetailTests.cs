using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Terminal.Tests;

public sealed class TerminalOperationDetailTests
{
    [Fact]
    public void Operations_focuses_a_new_job_then_preserves_a_manual_selection()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("operation-focus");
        string first = Path.Join(fixture.Source, "a.bin"), second = Path.Join(fixture.Source, "b.bin");
        File.WriteAllText(first, "first");
        File.WriteAllText(second, "second");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal) &&
            frame.Contains("b.bin", StringComparison.Ordinal)), fixture.Frame());

        fixture.Key("End"); // b.bin
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "b.bin"))), fixture.Frame());
        fixture.Key("F12"); fixture.Key("D");
        Assert.Contains("Source \"" + second + "\"", fixture.Frame(120, 40), StringComparison.Ordinal);
        fixture.Key("Escape"); fixture.Key("Escape");

        fixture.Key("Up"); // a.bin
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "a.bin"))), fixture.Frame());
        fixture.Key("F12"); fixture.Key("D");
        Assert.Contains("Source \"" + first + "\"", fixture.Frame(120, 40), StringComparison.Ordinal);
        fixture.Key("Escape"); fixture.Key("Home"); fixture.Key("D");
        Assert.Contains("Source \"" + second + "\"", fixture.Frame(120, 40), StringComparison.Ordinal);
        fixture.Key("Escape"); fixture.Key("Escape");
        fixture.Key("F12"); fixture.Key("D");
        Assert.Contains("Source \"" + second + "\"", fixture.Frame(120, 40), StringComparison.Ordinal);
        Assert.Equal("first", File.ReadAllText(Path.Join(fixture.Destination, "a.bin")));
        Assert.Equal("second", File.ReadAllText(Path.Join(fixture.Destination, "b.bin")));
    }

    [Fact]
    public void Finished_multi_root_job_reads_anonymous_names_beyond_the_journal_sample_and_sparse_index()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        string root = Path.Join("/tmp", "filecat-terminal-outcome-many-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string source = Path.Join(root, "src"), destination = Path.Join(root, "dst");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            for (int i = 0; i < 140; i++) File.WriteAllText(Path.Join(source, $"item-{i:D3}.bin"), i.ToString(CultureInfo.InvariantCulture));
            string scratch;
            using (var paths = PrototypePaths.Open(root))
            {
                scratch = paths.Scratch;
                var pending = new ConcurrentQueue<Action>();
                var owner = new OwnerDispatcher(action => pending.Enqueue(action));
                using (var session = new LocalTerminalSession(paths, owner))
                {
                    void Drain() { while (pending.TryDequeue(out var action)) action(); }
                    string Frame() { Drain(); return session.Render(80, 24).AsMonospaceText(); }
                    bool WaitFor(Func<string, bool> condition) =>
                        SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));
                    void Key(string name, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(name, mods), null);

                    Assert.True(WaitFor(frame => frame.Contains("item-000.bin", StringComparison.Ordinal)));
                    Key("A", KeyMods.Ctrl);
                    Assert.Contains("140 marked", Frame(), StringComparison.Ordinal);
                    Key("F5");
                    Assert.True(SpinWait.SpinUntil(() => Frame().Contains("F8 Start", StringComparison.Ordinal), TimeSpan.FromSeconds(20)));
                    Key("F8");
                    Assert.True(SpinWait.SpinUntil(() => { Drain(); return !session.HasActiveWork &&
                        File.Exists(Path.Join(destination, "item-139.bin")); }, TimeSpan.FromSeconds(20)));
                    Key("F12");
                    Key("D");
                    Key("End");
                    Assert.True(WaitFor(frame => frame.Contains("Committed", StringComparison.Ordinal) &&
                        frame.Contains("item-139.bin", StringComparison.Ordinal)));
                    Assert.Equal("139", File.ReadAllText(Path.Join(destination, "item-139.bin")));
                    Assert.Equal("139", File.ReadAllText(Path.Join(source, "item-139.bin")));
                    Assert.Empty(Directory.EnumerateFiles(paths.Scratch)); // The receipt has no named scratch artifact.
                }
                owner.Stop();
            }
            Assert.False(Directory.Exists(scratch)); // The retained selection and listing spill were released.
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Cancel_from_operations_leaves_source_bytes_and_reports_the_canceled_journal()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        string root = Path.Join("/tmp", "filecat-terminal-outcome-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string source = Path.Join(root, "src"), destination = Path.Join(root, "dst");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            string from = Path.Join(source, "large.bin"), to = Path.Join(destination, "large.bin");
            byte[] content = new byte[4 * 1024 * 1024];
            new Random(92).NextBytes(content);
            File.WriteAllBytes(from, content);
            using var paths = PrototypePaths.Open(root);
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            string Frame() { Drain(); return session.Render(80, 24).AsMonospaceText(); }
            bool WaitFor(Func<string, bool> condition) =>
                SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));
            void Key(string name) => session.OnKey(new KeyChord(name, KeyMods.None), null);

            Assert.True(WaitFor(frame => frame.Contains("large.bin", StringComparison.Ordinal)));
            Key("End");
            Key("F5");
            // The capturing page takes no key but Esc: F7 waits for the review.
            Assert.True(WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)));
            Key("F7"); // Slow the copy enough to cancel after it starts.
            Assert.True(WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal) &&
                frame.Contains("1 MiB/s", StringComparison.Ordinal)));
            Key("F8");
            Key("F12");
            Assert.True(WaitFor(frame =>
            {
                var match = Regex.Match(frame, @"\bBytes ([\d,]+)");
                return frame.Contains("Running", StringComparison.Ordinal) && match.Success &&
                    long.Parse(match.Groups[1].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture) > 0;
            }));
            Key("C");
            Assert.True(WaitFor(_ => !session.HasActiveWork));
            Key("D");
            Assert.Contains("Canceled", Frame(), StringComparison.Ordinal);
            Assert.Equal(content, File.ReadAllBytes(from));
            Assert.False(File.Exists(to));
            string journal = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(paths.Journals, "job-*.fcj")));
            Assert.Contains("\"state\":\"Canceled\"", journal, StringComparison.Ordinal);
            owner.Stop();
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Details_show_each_reviewed_root_and_conflict_issue_against_the_committed_files()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        string root = Path.Join("/tmp", "filecat-terminal-outcomes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string source = Path.Join(root, "src"), destination = Path.Join(root, "dst");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            string from = Path.Join(source, "a.bin"), to = Path.Join(destination, "a.bin");
            byte[] content = "source\0bytes"u8.ToArray();
            File.WriteAllBytes(from, content);
            using var paths = PrototypePaths.Open(root);
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            string Frame() { Drain(); return session.Render(80, 24).AsMonospaceText(); }
            bool WaitFor(Func<string, bool> condition) =>
                SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));
            void Key(string name) => session.OnKey(new KeyChord(name, KeyMods.None), null);

            Assert.True(WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)));
            Key("End");
            Key("F5");
            Assert.True(WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)));
            Key("F8");
            Assert.True(WaitFor(_ => !session.HasActiveWork && File.Exists(to)));
            Assert.Equal(content, File.ReadAllBytes(to));
            Key("F12");
            Key("D");
            Assert.Contains("Committed", Frame(), StringComparison.Ordinal);
            Assert.Contains(from, Frame().Replace("\n", "", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.Contains(to, Frame().Replace("\n", "", StringComparison.Ordinal), StringComparison.Ordinal);
            Key("I");
            Assert.Contains("No retained issue details", Frame(), StringComparison.Ordinal);
            Key("Escape");
            Key("Escape");

            Key("F5");
            Assert.True(WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)));
            Key("F8");
            Key("F12");
            Key("End");
            Assert.True(WaitFor(frame => frame.Contains("Waiting for your decision", StringComparison.Ordinal)));
            Key("Enter");
            Assert.Contains("Skip", Frame(), StringComparison.Ordinal);
            Key("Enter"); // The exact bound conflict defaults to Skip.
            Assert.True(WaitFor(_ => !session.HasActiveWork));
            Key("D");
            Assert.Contains("Completed with issues", Frame(), StringComparison.Ordinal);
            Assert.Contains("Failed / skipped", Frame(), StringComparison.Ordinal);
            Key("I");
            Assert.Contains("Skipped", Frame(), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("a.bin", Frame(), StringComparison.Ordinal);
            Assert.Equal(content, File.ReadAllBytes(from));
            Assert.Equal(content, File.ReadAllBytes(to));
            var journals = Directory.EnumerateFiles(paths.Journals, "job-*.fcj")
                .Select(File.ReadAllText).ToArray();
            Assert.Equal(2, journals.Length);
            Assert.Contains(journals, journal => journal.Contains("\"state\":\"Completed\"", StringComparison.Ordinal));
            Assert.Contains(journals, journal => journal.Contains("\"state\":\"CompletedWithIssues\"", StringComparison.Ordinal));
            owner.Stop();
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Large_counts_keep_the_failed_and_skipped_numbers_at_60_and_80_columns()
    {
        // Operation details keep the failed and skipped counts whole at 60x18 and 80x24, with large counts (M-64).
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("operation-detail-counts");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), fixture.Frame());
        string source = Path.Join(fixture.Source, "a.bin");
        var request = new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
            Destination = Location.FileSystem(fixture.Destination),
        };
        var job = new Job(request, LocalizedText.Rendered("Copy with many items"), "device", [source], [Path.Join(fixture.Destination, "a.bin")]);
        for (int i = 0; i < 123_456; i++) job.ItemDone();
        for (int i = 0; i < 3_210; i++) job.ItemSkipped();
        for (int i = 0; i < 12_345; i++) job.ItemFailed();
        session.ShowOperationDetailForTests(job);
        foreach (var (width, height) in new[] { (60, 18), (80, 24) })
        {
            string frame = fixture.Frame(width, height);
            Assert.Contains("Items 12,345 failed, 3,210 skipped, 123,456 done", frame, StringComparison.Ordinal);
            Assert.Contains("Verified 0 / 0", frame, StringComparison.Ordinal);
            Assert.Contains("Roots 0 failed/skipped, 0 committed of 1", frame, StringComparison.Ordinal);
            Assert.Contains("> Roots 1", frame, StringComparison.Ordinal);
        }
    }
}
