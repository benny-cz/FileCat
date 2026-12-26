using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using FileCat.Core.Archives.Cab;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Shell;
using FileCat.Tests;

namespace FileCat.Platform.Windows.Tests;

public sealed partial class CabinetTrustVerifierTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "filecat-cab-verifier-tests", Guid.NewGuid().ToString("N"));

    public CabinetTrustVerifierTests() => Directory.CreateDirectory(_folder);

    [Fact]
    public void The_time_limit_is_10_seconds_plus_1_per_50_MiB_at_most_120()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), CabinetTrustVerifier.TimeLimit(0));
        Assert.Equal(TimeSpan.FromSeconds(11), CabinetTrustVerifier.TimeLimit(50L * 1024 * 1024));
        Assert.Equal(TimeSpan.FromSeconds(12), CabinetTrustVerifier.TimeLimit(100L * 1024 * 1024));
        Assert.Equal(TimeSpan.FromSeconds(120), CabinetTrustVerifier.TimeLimit(5500L * 1024 * 1024));
        Assert.Equal(TimeSpan.FromSeconds(120), CabinetTrustVerifier.TimeLimit(1L << 40));
    }

    [Fact]
    public void A_checked_answer_gives_both_results()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string helper = ShellHostClient.FindExecutable() ?? throw new FileNotFoundException("Shell helper is missing.");
        string path = Path.Combine(_folder, "unsigned.cab");
        File.Copy(Path.Combine(CabUiText.RepositoryRoot, "tests", "FileCat.Core.Tests", "TestData", "Archives", "FileCat.Cab.Stored.cab"), path);
        using var source = new FileContentSource(path);
        var verifier = new CabinetTrustVerifier(helper);
        using var lease = verifier.TryAcquire(source, TestContext.Current.CancellationToken, out var failure);
        Assert.NotNull(lease);
        Assert.Equal(SignatureTrustOutcome.Checked, failure);
        var result = lease.Verify(ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken);
        Assert.Equal(SignatureTrustOutcome.Checked, result.Outcome);
        Assert.Equal(unchecked((int)0x800B0100), result.Embedded);
        Assert.Null(result.Catalog);
    }

    [Fact]
    public void A_checked_answer_gives_embedded_catalog_and_notcab_results()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        using var source = Unsigned();
        foreach (var (answer, outcome, embedded, catalog) in new[]
        {
            (Answer(source, 0), SignatureTrustOutcome.Checked, 0, (int?)null),
            (Answer(source, unchecked((int)0x800B0100), 0), SignatureTrustOutcome.Checked,
                unchecked((int)0x800B0100), (int?)0),
            (Answer(source, 0) with { NotACabinet = true }, SignatureTrustOutcome.NotACabinet, 0, (int?)null),
        })
        {
            using var fake = new ScriptedTrustHelper(SignatureTrustAnswer.Format(answer));
            using var lease = new CabinetTrustVerifier("stand-in", (_, argument) =>
            {
                Assert.Equal(ShellHostProtocol.TrustArgument, argument);
                return fake;
            }).TryAcquire(source, TestContext.Current.CancellationToken, out _);
            var result = lease!.Verify(ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken);
            Assert.Equal(outcome, result.Outcome);
            Assert.Equal(embedded, result.Embedded);
            Assert.Equal(catalog, result.Catalog);
        }
    }

    [Fact]
    public void A_helper_that_cannot_start_ends_early_or_answers_a_malformed_line_is_unavailable()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        using var source = Unsigned();
        using (var lease = new CabinetTrustVerifier("stand-in", (_, _) => throw new IOException("start failed"))
            .TryAcquire(source, TestContext.Current.CancellationToken, out _))
            Assert.Equal(SignatureTrustOutcome.Unavailable, lease!.Verify(ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken).Outcome);
        string valid = SignatureTrustAnswer.Format(Answer(source, 0));
        // The stand-in ends right after its ready message, or answers a line that TryParse refuses: v2, 81 characters, a
        // result that is not hexadecimal, an empty line, a line without its catalog field and one without its version.
        foreach (string? line in new string?[] { null, "v2;00000000;none;0000000000000000:00000000000000000000000000000000",
            new string('x', 81), "v1;nothex;none;0000000000000000:00000000000000000000000000000000", "",
            valid.Replace(";none;", ";", StringComparison.Ordinal), valid["v1;".Length..] })
        {
            using var fake = new ScriptedTrustHelper(line);
            using var lease = new CabinetTrustVerifier("stand-in", (_, _) => fake)
                .TryAcquire(source, TestContext.Current.CancellationToken, out _);
            Assert.Equal(SignatureTrustOutcome.Unavailable, lease!.Verify(ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken).Outcome);
            Assert.True(fake.Killed);
        }
        // The stand-in ends before its ready message.
        using (var early = new ScriptedTrustHelper(line: null, ready: false))
        using (var lease = new CabinetTrustVerifier("stand-in", (_, _) => early).TryAcquire(source, TestContext.Current.CancellationToken, out _))
        {
            Assert.Equal(SignatureTrustOutcome.Unavailable, lease!.Verify(ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken).Outcome);
            Assert.True(early.Killed);
        }
        Assert.True(SignatureTrustAnswer.TryParse(valid, out _));
    }

    [Fact]
    public void An_answer_about_another_file_is_FileChanged()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        using var source = Unsigned();
        var other = Answer(source, unchecked((int)0x800B0100)) with { FileId = 1 };
        using var fake = new ScriptedTrustHelper(SignatureTrustAnswer.Format(other));
        using var lease = new CabinetTrustVerifier("stand-in", (_, _) => fake)
            .TryAcquire(source, TestContext.Current.CancellationToken, out _);
        Assert.Equal(SignatureTrustOutcome.FileChanged, lease!.Verify(ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken).Outcome);
    }

    [Fact]
    public async Task A_change_token_that_differs_after_the_answer_is_FileChanged()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        using var source = Unsigned();
        using var fake = new ScriptedTrustHelper(SignatureTrustAnswer.Format(Answer(source, 0)), blockAfterReady: true);
        using var lease = new CabinetTrustVerifier("stand-in", (_, _) => fake)
            .TryAcquire(source, TestContext.Current.CancellationToken, out _);
        Assert.NotNull(lease);
        // The check runs on a thread of its own and the waits only catch a hang: on a loaded runner a pool thread and two
        // seconds were not always enough for Verify to read the answer (CI, 12, 18 and 19 December 2026).
        var task = OwnThread(() => lease.Verify(ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken));
        Assert.True(fake.WaitUntilBlocked(TimeSpan.FromSeconds(30)), "The helper did not finish its answer.");
        File.SetLastWriteTimeUtc(source.LocalPath!, DateTime.UtcNow.AddDays(-1));
        fake.Kill();
        Assert.Equal(SignatureTrustOutcome.FileChanged,
            (await task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).Outcome);
    }

    [Fact]
    public void Extra_output_or_a_nonzero_exit_refuses_a_valid_answer()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        using var source = Unsigned();
        string line = SignatureTrustAnswer.Format(Answer(source, unchecked((int)0x800B0100)));
        foreach (var (trailing, exitCode) in new[] { (new byte[] { 1 }, 0), (Array.Empty<byte>(), 4) })
        {
            using var fake = new ScriptedTrustHelper(line, trailing: trailing, exitCode: exitCode);
            using var lease = new CabinetTrustVerifier("stand-in", (_, _) => fake)
                .TryAcquire(source, TestContext.Current.CancellationToken, out _);
            Assert.Equal(SignatureTrustOutcome.Unavailable,
                lease!.Verify(ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken).Outcome);
            Assert.True(fake.Killed);
        }
    }

    [Fact]
    public void A_second_frame_after_the_answer_is_Unavailable_and_ends_the_helper()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        using var source = Unsigned();
        string line = SignatureTrustAnswer.Format(Answer(source, unchecked((int)0x800B0100)));
        // After a valid answer the helper sends another whole frame: the same answer again, an answer that accepts the
        // file, or an empty "no picture" status. Only the end of its output may follow the one answer.
        foreach (byte[] second in new[]
        {
            Frame(ShellHostProtocol.Status.Text, line),
            Frame(ShellHostProtocol.Status.Text, SignatureTrustAnswer.Format(Answer(source, 0, 0))),
            Frame(ShellHostProtocol.Status.None, ""),
        })
        {
            using var fake = new ScriptedTrustHelper(line, trailing: second);
            using var lease = new CabinetTrustVerifier("stand-in", (_, _) => fake)
                .TryAcquire(source, TestContext.Current.CancellationToken, out _);
            Assert.Equal(new SignatureTrustResult(SignatureTrustOutcome.Unavailable, 0, null),
                lease!.Verify(ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken));
            Assert.True(fake.Killed);
            Assert.Equal(1, fake.Disposals);
        }
    }

    [Fact]
    public void A_helper_that_fails_before_or_after_its_ready_frame_is_Unavailable()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        using var source = Unsigned();
        string canonical = FinalGuidPath(source.HeldFile);
        var broken = new IOException("The pipe has been ended.");
        // Before its ready frame, and in its place after it: the helper ends with a failure code, sends an error status,
        // or its pipe breaks.
        var cases = new (bool AfterReady, Func<ScriptedTrustHelper> Script)[]
        {
            (false, () => new ScriptedTrustHelper(line: null, ready: false, exitCode: 1)),
            (false, () => new ScriptedTrustHelper(line: null, ready: false, trailing: Frame(ShellHostProtocol.Status.Failed, "E_FAIL"), exitCode: 1)),
            (false, () => new ScriptedTrustHelper(line: null, ready: false, failure: broken)),
            (true, () => new ScriptedTrustHelper(line: null, exitCode: 4)),
            (true, () => new ScriptedTrustHelper(line: null, trailing: Frame(ShellHostProtocol.Status.Failed, "E_FAIL"), exitCode: 4)),
            (true, () => new ScriptedTrustHelper(line: null, failure: broken)),
        };
        foreach (var (afterReady, script) in cases)
        {
            using var fake = script();
            using var lease = new CabinetTrustVerifier("stand-in", (_, _) => fake)
                .TryAcquire(source, TestContext.Current.CancellationToken, out _);
            Assert.Equal(new SignatureTrustResult(SignatureTrustOutcome.Unavailable, 0, null),
                lease!.Verify(ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken));
            Assert.True(fake.Killed);
            Assert.Equal(1, fake.Disposals);
            // The path goes to the helper only after its ready frame: one request of kind 6 and size 1 that names the
            // held file by its volume GUID path, and nothing else.
            if (!afterReady)
            {
                Assert.Empty(fake.Written);
                continue;
            }
            using var request = new BinaryReader(new MemoryStream(fake.Written));
            Assert.True(ShellHostProtocol.TryReadRequest(request, out byte kind, out int size, out string path));
            Assert.Equal((ShellHostProtocol.TrustRequest, 1, canonical), (kind, size, path));
            Assert.Equal(request.BaseStream.Length, request.BaseStream.Position);
        }
    }

    [Fact]
    public void A_file_held_open_for_writing_is_FileChanged()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        using var source = Unsigned();
        using var writer = File.OpenHandle(source.LocalPath!, FileMode.Open, FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete);
        using var lease = new CabinetTrustVerifier("stand-in")
            .TryAcquire(source, TestContext.Current.CancellationToken, out var failure);
        Assert.Null(lease);
        Assert.Equal(SignatureTrustOutcome.FileChanged, failure);
    }

    [Fact]
    public async Task An_abandoned_exit_wait_stops_touching_the_process_after_disposal()
    {
        int polls = 0, disposals = 0;
        var exit = new FileCat.Platform.Windows.Shell.GuardedProcessExit(() => { Interlocked.Increment(ref polls); return false; },
            () => throw new InvalidOperationException("No exit code is read."), () => Interlocked.Increment(ref disposals));
        var waiting = Task.Factory.StartNew(() => exit.WaitForExit(TimeSpan.FromSeconds(60), out _), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref polls) > 0, TimeSpan.FromSeconds(10)));
        exit.Dispose();
        // The abandoned wait ends at once, long before its 60 seconds, and never polls the disposed process again.
        Assert.Same(waiting, await Task.WhenAny(waiting, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)));
        Assert.False(await waiting);
        int after = Volatile.Read(ref polls);
        Thread.Sleep(100);
        Assert.Equal(after, Volatile.Read(ref polls));
        exit.Dispose();
        Assert.Equal(1, Volatile.Read(ref disposals));
        Assert.False(exit.WaitForExit(TimeSpan.FromSeconds(60), out int code));
        Assert.Equal(-1, code);
    }

    [Fact]
    public void A_lease_leaves_other_programs_free_to_rename_into_the_folders_of_its_path()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        using var source = Unsigned();
        string folder = _folder, outside = Path.Combine(_folder + "-outside");
        Directory.CreateDirectory(outside);
        try
        {
            using var lease = new CabinetTrustVerifier("stand-in").TryAcquire(source, TestContext.Current.CancellationToken, out var outcome);
            Assert.NotNull(lease);
            Assert.Equal(SignatureTrustOutcome.Checked, outcome);
            var results = new List<string>();
            void Try(string what, Action action)
            {
                try { action(); results.Add(what + ": ok"); }
                catch (Exception error) { results.Add(what + ": " + error.GetType().Name + " 0x" + error.HResult.ToString("X8")); }
            }
            // A browser renaming a finished download and an editor's atomic save: renames within the cabinet's folder.
            File.WriteAllText(Path.Combine(folder, "download.part"), "x");
            Try("rename within the folder", () => File.Move(Path.Combine(folder, "download.part"), Path.Combine(folder, "download.txt")));
            File.WriteAllText(Path.Combine(folder, "save.tmp"), "y");
            Try("replace within the folder", () => File.Move(Path.Combine(folder, "save.tmp"), Path.Combine(folder, "download.txt"), overwrite: true));
            // A move into the folder from elsewhere, and a new file created in it.
            File.WriteAllText(Path.Combine(outside, "moved.txt"), "z");
            Try("move into the folder", () => File.Move(Path.Combine(outside, "moved.txt"), Path.Combine(folder, "moved.txt")));
            Try("create in the folder", () => File.WriteAllText(Path.Combine(folder, "created.txt"), "w"));
            // The cabinet and its folder stay pinned.
            Try("rename the cabinet", () => File.Move(source.LocalPath!, Path.Combine(folder, "renamed.cab")));
            Try("rename the folder", () => Directory.Move(folder, folder + "-renamed"));
            TestContext.Current.TestOutputHelper?.WriteLine(string.Join(Environment.NewLine, results));
            Assert.Equal(["rename within the folder: ok", "replace within the folder: ok", "move into the folder: ok", "create in the folder: ok"],
                results.Take(4));
            Assert.DoesNotContain(": ok", results[4]);
            Assert.DoesNotContain(": ok", results[5]);
        }
        finally { Directory.Delete(outside, recursive: true); }
    }

    [Fact]
    public void A_sharing_conflict_on_a_folder_of_the_path_is_FileChanged()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        using var source = Unsigned();
        // Another program holds the cabinet's folder with delete access, as a move or a copy tool can: the guard,
        // which shares reading and writing but never deletion, cannot open it (S-02, CABS Q-1).
        using (var folder = CreateFile(Path.GetDirectoryName(source.LocalPath!)!, 0x00010000 /* DELETE */, 7, 0, 3 /* OPEN_EXISTING */,
                   0x02000000 /* backup semantics */, 0))
        {
            Assert.False(folder.IsInvalid);
            using var lease = new CabinetTrustVerifier("stand-in").TryAcquire(source, TestContext.Current.CancellationToken, out var failure);
            Assert.Null(lease);
            Assert.Equal(SignatureTrustOutcome.FileChanged, failure);
        }
        using var later = new CabinetTrustVerifier("stand-in").TryAcquire(source, TestContext.Current.CancellationToken, out var outcome);
        Assert.NotNull(later);
        Assert.Equal(SignatureTrustOutcome.Checked, outcome);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = System.Runtime.InteropServices.CharSet.Unicode,
        SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);

    [Fact]
    public void A_signature_area_other_than_the_one_the_inspector_read_is_FileChanged_and_no_helper_starts()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        using var source = Unsigned();
        int starts = 0;
        using var lease = new CabinetTrustVerifier("stand-in", (_, _) => { starts++; throw new Exception(); })
            .TryAcquire(source, TestContext.Current.CancellationToken, out _);
        Assert.Equal(SignatureTrustOutcome.FileChanged,
            lease!.Verify(new byte[32], TestContext.Current.CancellationToken).Outcome);
        Assert.Equal(0, starts);

        string path = Path.Combine(_folder, "signed.cab");
        File.WriteAllBytes(path, new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([1, 2, 3]))
            .AddFile("signed.txt", 0, 0, 3).Sign(CabSignedFixture.Build).Build());
        using var signed = new FileContentSource(path);
        using var signedLease = new CabinetTrustVerifier("stand-in", (_, _) => { starts++; throw new Exception(); })
            .TryAcquire(signed, TestContext.Current.CancellationToken, out _);
        Assert.NotNull(signedLease);
        Assert.Equal(SignatureTrustOutcome.FileChanged,
            signedLease.Verify(new byte[32], TestContext.Current.CancellationToken).Outcome);
        Assert.Equal(0, starts);
    }

    [Fact]
    public void No_writer_can_open_the_file_while_the_check_runs()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        using var source = Unsigned();
        string moved = source.LocalPath! + ".moved";
        using (var lease = new CabinetTrustVerifier("stand-in").TryAcquire(source, TestContext.Current.CancellationToken, out _))
        {
            Assert.NotNull(lease);
            Assert.ThrowsAny<IOException>(() => File.OpenHandle(source.LocalPath!, FileMode.Open, FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete));
            using var reader = File.OpenHandle(source.LocalPath!, FileMode.Open, FileAccess.Read, FileShare.Read);
            Assert.ThrowsAny<IOException>(() => File.Move(source.LocalPath!, moved));
        }
        File.Move(source.LocalPath!, moved);
        File.Move(moved, source.LocalPath!);
    }

    [Fact]
    public async Task Cancellation_ends_the_helper_process()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        using var source = Unsigned();
        using var fake = new ScriptedTrustHelper(line: null, blockAfterReady: true);
        using var lease = new CabinetTrustVerifier("stand-in", (_, _) => fake)
            .TryAcquire(source, TestContext.Current.CancellationToken, out _);
        using var cancel = new CancellationTokenSource();
        var task = OwnThread(() => lease!.Verify(ReadOnlyMemory<byte>.Empty, cancel.Token));
        // Cancel once Verify waits for the helper, not after a guessed delay that a late-starting check could outlast.
        Assert.True(fake.WaitUntilBlocked(TimeSpan.FromSeconds(30)), "Verify did not wait for the helper.");
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.True(fake.Killed);
    }

    [Fact]
    public async Task Cancellation_while_waiting_for_EOF_ends_the_helper_process()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        using var source = Unsigned();
        using var fake = new ScriptedTrustHelper(SignatureTrustAnswer.Format(Answer(source, 0)), blockAfterReady: true);
        using var lease = new CabinetTrustVerifier("stand-in", (_, _) => fake)
            .TryAcquire(source, TestContext.Current.CancellationToken, out _);
        using var cancel = new CancellationTokenSource();
        var task = OwnThread(() => lease!.Verify(ReadOnlyMemory<byte>.Empty, cancel.Token));
        // Cancel once Verify waits for the end of the helper's output: after a guessed 100 ms a check that a loaded runner
        // started late was cancelled before it began, so no helper was there to end (CI, 18 December 2026).
        Assert.True(fake.WaitUntilBlocked(TimeSpan.FromSeconds(30)), "Verify did not wait for the end of the helper's output.");
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.True(fake.Killed);
    }

    [Fact]
    public void A_helper_that_does_not_answer_is_ended_at_the_limit()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        using var source = Unsigned();
        using var fake = new ScriptedTrustHelper(line: null, blockAfterReady: true);
        using var lease = new CabinetTrustVerifier("stand-in", (_, _) => fake)
            .TryAcquire(source, TestContext.Current.CancellationToken, out _);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(SignatureTrustOutcome.TimedOut,
            lease!.Verify(ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken).Outcome);
        // The wall clock includes timer delivery and cleanup on a busy runner. Allow the same
        // 30-second ceiling as the other timeout checks while still guarding against an early timeout.
        Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(30));
        Assert.True(fake.Killed);
    }

    [Fact]
    public async Task The_helper_is_ended_and_released_after_a_check_a_time_out_and_a_cancellation()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        var ct = TestContext.Current.CancellationToken;

        // A check: the helper answered and ended by itself, and it is released before Verify returns.
        using (var source = Unsigned())
        {
            using var fake = new ScriptedTrustHelper(SignatureTrustAnswer.Format(Answer(source, unchecked((int)0x800B0100))));
            using var lease = new CabinetTrustVerifier("stand-in", (_, _) => fake).TryAcquire(source, ct, out _);
            Assert.Equal(SignatureTrustOutcome.Checked, lease!.Verify(ReadOnlyMemory<byte>.Empty, ct).Outcome);
            Assert.Equal(1, fake.Disposals);
        }

        // Two time-outs side by side: a helper that never answers, and a start that returns only after the limit, whose
        // helper is ended and released as soon as it exists.
        using var silentSource = Unsigned();
        using var lateSource = Unsigned();
        using var silent = new ScriptedTrustHelper(line: null, blockAfterReady: true);
        using var late = new ScriptedTrustHelper(line: null, blockAfterReady: true);
        using var lateStart = new ManualResetEventSlim(false);
        try
        {
            using var silentLease = new CabinetTrustVerifier("stand-in", (_, _) => silent).TryAcquire(silentSource, ct, out _);
            using var lateLease = new CabinetTrustVerifier("stand-in", (_, _) => { lateStart.Wait(); return late; })
                .TryAcquire(lateSource, ct, out _);
            var silentCheck = OwnThread(() => silentLease!.Verify(ReadOnlyMemory<byte>.Empty, ct));
            var lateCheck = OwnThread(() => lateLease!.Verify(ReadOnlyMemory<byte>.Empty, ct));
            Assert.Equal(SignatureTrustOutcome.TimedOut, (await silentCheck.WaitAsync(TimeSpan.FromSeconds(30), ct)).Outcome);
            Assert.True(silent.Killed);
            Assert.Equal(1, silent.Disposals);
            Assert.Equal(SignatureTrustOutcome.TimedOut, (await lateCheck.WaitAsync(TimeSpan.FromSeconds(30), ct)).Outcome);
            Assert.Equal(0, late.Disposals);
        }
        finally { lateStart.Set(); }
        Assert.True(SpinWait.SpinUntil(() => late.Killed && late.Disposals == 1, TimeSpan.FromSeconds(10)),
            "The helper that started after the limit was not ended and released.");

        // Cancellation while the helper holds back the end of its output after a valid answer (Verify waits for EOF), and
        // cancellation before the start returned.
        using (var source = Unsigned())
        {
            using var fake = new ScriptedTrustHelper(SignatureTrustAnswer.Format(Answer(source, 0)), blockAfterReady: true);
            using var lease = new CabinetTrustVerifier("stand-in", (_, _) => fake).TryAcquire(source, ct, out _);
            using var cancel = new CancellationTokenSource();
            var check = OwnThread(() => lease!.Verify(ReadOnlyMemory<byte>.Empty, cancel.Token));
            Assert.True(fake.WaitUntilBlocked(TimeSpan.FromSeconds(10)), "Verify did not wait for the end of the helper's output.");
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check.WaitAsync(TimeSpan.FromSeconds(30), ct));
            Assert.True(fake.Killed);
            Assert.Equal(1, fake.Disposals);
        }
        using (var source = Unsigned())
        using (var fake = new ScriptedTrustHelper(line: null, blockAfterReady: true))
        using (var entered = new ManualResetEventSlim(false))
        using (var startMayReturn = new ManualResetEventSlim(false))
        {
            try
            {
                using var lease = new CabinetTrustVerifier("stand-in", (_, _) => { entered.Set(); startMayReturn.Wait(); return fake; })
                    .TryAcquire(source, ct, out _);
                using var cancel = new CancellationTokenSource();
                var check = OwnThread(() => lease!.Verify(ReadOnlyMemory<byte>.Empty, cancel.Token));
                Assert.True(entered.Wait(TimeSpan.FromSeconds(10), ct));
                cancel.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check.WaitAsync(TimeSpan.FromSeconds(30), ct));
                Assert.Equal(0, fake.Disposals);
            }
            finally { startMayReturn.Set(); }
            Assert.True(SpinWait.SpinUntil(() => fake.Killed && fake.Disposals == 1, TimeSpan.FromSeconds(10)),
                "The helper whose start returned after the cancellation was not ended and released.");
        }
    }

    [Fact]
    public void A_check_leaves_the_picture_helper_untouched()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string helper = ShellHostClient.FindExecutable() ?? throw new FileNotFoundException("Shell helper is missing.");
        using var pictures = new ShellHostClient(helper, testFaults: true);
        Assert.Equal("low", pictures.AskTest(ShellHostProtocol.IntegrityRequest, string.Empty, TimeSpan.FromSeconds(2)));
        int starts = pictures.Starts;
        string? disabled = pictures.DisabledReason;
        bool? integrity = pictures.RunsAtLowIntegrity;
        using var source = Unsigned();
        using var fake = new ScriptedTrustHelper(line: null, blockAfterReady: true);
        using var lease = new CabinetTrustVerifier("stand-in", (_, _) => fake)
            .TryAcquire(source, TestContext.Current.CancellationToken, out _);
        Assert.Equal(SignatureTrustOutcome.TimedOut,
            lease!.Verify(ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken).Outcome);
        Assert.Equal(starts, pictures.Starts);
        Assert.Equal(disabled, pictures.DisabledReason);
        Assert.Equal(integrity, pictures.RunsAtLowIntegrity);
        Assert.Equal("low", pictures.AskTest(ShellHostProtocol.IntegrityRequest, string.Empty, TimeSpan.FromSeconds(2)));
        Assert.Equal(starts, pictures.Starts);
    }

    [Fact]
    public void A_cabinet_put_at_the_viewer_s_path_after_the_lease_is_never_the_one_checked()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        var ct = TestContext.Current.CancellationToken;
        string helper = ShellHostClient.FindExecutable() ?? throw new FileNotFoundException("Shell helper is missing.");
        byte[] original = SignedCabinet();
        // The same signature area over another payload: the hash of the area, which Verify compares, is the original's.
        byte[] otherPayload = (byte[])original.Clone();
        otherPayload[otherPayload.AsSpan().IndexOf(new byte[] { 1, 2, 3 })] ^= 1;
        foreach (var (replacement, ownState) in new[] { (File.ReadAllBytes(StoredCabinet), "CAB-S-04"), (otherPayload, "CAB-S-05") })
        {
            string root = Directory.CreateDirectory(Path.Combine(_folder, Guid.NewGuid().ToString("N")[..8])).FullName;
            string held = Directory.CreateDirectory(Path.Combine(root, "held")).FullName;
            string other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
            File.WriteAllBytes(Path.Combine(held, "x.cab"), original);
            File.WriteAllBytes(Path.Combine(other, "x.cab"), replacement);
            // The viewer opened the cabinet through a folder link: the one part of its path that the lease does not hold.
            string link = Path.Combine(root, "view"), viewerPath = Path.Combine(link, "x.cab");
            InspectionReport InspectWhileThePathIsReplaced(ISignatureTrustVerifier verifier)
            {
                if (Directory.Exists(link)) Directory.Delete(link);
                Junction(link, held);
                using var source = new FileContentSource(viewerPath);
                return CabInspector.Inspect(source, ct, verifierOverride: new AfterAcquisition(verifier, () =>
                {
                    // Writing another cabinet over the held one is a sharing violation, and renaming one onto its name is
                    // refused because the held one is open (access denied, or a sharing violation)...
                    var copy = Record.Exception(() => File.Copy(Path.Combine(other, "x.cab"), viewerPath, overwrite: true));
                    Assert.Equal(unchecked((int)0x80070020), Assert.IsType<IOException>(copy).HResult);
                    var rename = Record.Exception(() => File.Move(Path.Combine(other, "x.cab"), viewerPath, overwrite: true));
                    Assert.True(rename is UnauthorizedAccessException { HResult: unchecked((int)0x80070005) } ||
                        rename is IOException { HResult: unchecked((int)0x80070020) }, rename?.ToString() ?? "The rename succeeded.");
                    Assert.Equal(original, File.ReadAllBytes(viewerPath));
                    // ...but the link can be pointed elsewhere, and the viewer's path then names the other cabinet.
                    Directory.Delete(link);
                    Junction(link, other);
                    Assert.Equal(replacement, File.ReadAllBytes(viewerPath));
                })) ?? throw new InvalidDataException("The cabinet has no report.");
            }
            try
            {
                // Windows, asked through FileCat's own helper, answered about the held cabinet: an untrusted root (CAB-S-06).
                var report = InspectWhileThePathIsReplaced(new CabinetTrustVerifier(helper));
                Assert.Equal(CabUiText.Text("CAB-S-06"), Field(report, "Status"));
                // The cabinet now at the viewer's path has a state of its own, so the state above is not about it.
                using (var now = new FileContentSource(viewerPath))
                    Assert.Equal(CabUiText.Text(ownState), Field(CabInspector.Inspect(now, ct, verifierOverride: new CabinetTrustVerifier(helper))!, "Status"));
                // A helper that answered about the cabinet now at the viewer's path, and accepted it, is not believed.
                report = InspectWhileThePathIsReplaced(new CabinetTrustVerifier("stand-in", (_, _) =>
                    new ScriptedTrustHelper(SignatureTrustAnswer.Format(AnswerAbout(viewerPath, embedded: 0, catalog: 0)))));
                Assert.Equal(Unchecked("CAB-S-31", FileChangedReason), Field(report, "Status"));
            }
            finally
            {
                if (Directory.Exists(link)) Directory.Delete(link);
            }
        }
    }

    [Fact]
    public void A_cabinet_reached_through_a_link_to_a_network_folder_is_not_local()
    {
        string? remote = Environment.GetEnvironmentVariable("FILECAT_TEST_REMOTE_FOLDER");
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(remote))
        {
            Assert.Skip(@"Set FILECAT_TEST_REMOTE_FOLDER to a writable folder on a network share (\\server\share\folder).");
            return;
        }
        var ct = TestContext.Current.CancellationToken;
        string folder = Directory.CreateDirectory(Path.Combine(remote, "filecat-trust-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        string link = Path.Combine(_folder, "remote");
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "signed.cab"), SignedCabinet());
            File.Copy(StoredCabinet, Path.Combine(folder, "unsigned.cab"));
            try { Directory.CreateSymbolicLink(link, folder); }
            catch (IOException error) when (error.HResult == unchecked((int)0x80070522)) // ERROR_PRIVILEGE_NOT_HELD
            {
                Assert.Skip("A symbolic link needs Developer Mode or the privilege to create symbolic links.");
            }
            foreach (var (name, state) in new[] { ("signed.cab", "CAB-S-33"), ("unsigned.cab", "CAB-S-34") })
            {
                // The path names no server and no network drive: only the lease can see that the file is remote.
                string path = Path.Combine(link, name);
                Assert.False(PathUtil.IsOnNetwork(path));
                using var source = new FileContentSource(path);
                int starts = 0;
                var verifier = new CabinetTrustVerifier("stand-in", (_, _) =>
                {
                    Interlocked.Increment(ref starts);
                    throw new IOException("No helper is started for a file on no local volume.");
                });
                using (var lease = verifier.TryAcquire(source, ct, out var outcome))
                {
                    Assert.Null(lease);
                    Assert.Equal(SignatureTrustOutcome.NotLocal, outcome);
                }
                Assert.Equal(CabUiText.Text(state), Field(CabInspector.Inspect(source, ct, verifierOverride: verifier)!, "Status"));
                Assert.Equal(0, starts);
            }
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link);
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_folder_of_the_path_that_cannot_be_guarded_gives_no_lease_and_no_check()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        var ct = TestContext.Current.CancellationToken;
        string folder = Directory.CreateDirectory(Path.Combine(_folder, "unguarded")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "signed.cab"), SignedCabinet());
        File.Copy(StoredCabinet, Path.Combine(folder, "unsigned.cab"));
        // The user may not traverse the cabinet's folder as an object of its own. Files below it still open by their full
        // path (bypass traverse checking), so the viewer has the cabinet, but the lease cannot hold the folder.
        var directory = new DirectoryInfo(folder);
        var denyTraverse = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.Traverse, AccessControlType.Deny);
        var security = directory.GetAccessControl();
        security.AddAccessRule(denyTraverse);
        directory.SetAccessControl(security);
        try
        {
            foreach (var (name, state) in new[] { ("signed.cab", "CAB-S-31"), ("unsigned.cab", "CAB-S-37") })
            {
                using var source = new FileContentSource(Path.Combine(folder, name));
                int starts = 0;
                var verifier = new CabinetTrustVerifier("stand-in", (_, _) =>
                {
                    Interlocked.Increment(ref starts);
                    throw new IOException("No helper is started without a lease.");
                });
                using (var lease = verifier.TryAcquire(source, ct, out var outcome))
                {
                    Assert.Null(lease);
                    Assert.Equal(SignatureTrustOutcome.Unavailable, outcome);
                }
                Assert.Equal(Unchecked(state, UnavailableReason), Field(CabInspector.Inspect(source, ct, verifierOverride: verifier)!, "Status"));
                Assert.Equal(0, starts);
            }
        }
        finally
        {
            security.RemoveAccessRule(denyTraverse);
            directory.SetAccessControl(security);
        }
    }

    [Fact]
    public void The_helper_runs_at_low_integrity_or_not_at_all()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        var ct = TestContext.Current.CancellationToken;
        string helper = ShellHostClient.FindExecutable() ?? throw new FileNotFoundException("Shell helper is missing.");
        // What the verifier's own start runs is at low integrity...
        using (var started = ObservedStart.Default(helper, ShellHostProtocol.TrustArgument))
        {
            var process = ObservedStart.Process(started);
            Assert.True(process.LowIntegrity);
            Assert.Equal("S-1-16-4096", IntegrityOf(process.ProcessId));
        }
        // ...and where no low-integrity process can be made, no process with an ordinary token is started in its place.
        string missing = Path.Combine(_folder, "no-helper.exe");
        var refused = Assert.Throws<Win32Exception>(() => ObservedStart.Default(missing, ShellHostProtocol.TrustArgument));
        Assert.Equal("The trust helper could not start at low integrity. No ordinary-token fallback was started.", refused.Message);
        // The check then accepts nothing: Unavailable, which is CAB-S-31, or CAB-S-37 without a signature.
        foreach (var (bytes, state) in new[] { (SignedCabinet(), "CAB-S-31"), (File.ReadAllBytes(StoredCabinet), "CAB-S-37") })
        {
            string path = Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".cab");
            File.WriteAllBytes(path, bytes);
            using var source = new FileContentSource(path);
            var verifier = new CabinetTrustVerifier(missing);
            using (var lease = verifier.TryAcquire(source, ct, out var acquired))
            {
                Assert.Equal(SignatureTrustOutcome.Checked, acquired);
                Assert.Equal(new SignatureTrustResult(SignatureTrustOutcome.Unavailable, 0, null), lease!.Verify(AreaHash(bytes), ct));
            }
            Assert.Equal(Unchecked(state, UnavailableReason), Field(CabInspector.Inspect(source, ct, verifierOverride: verifier)!, "Status"));
        }
    }

    private const string FileChangedReason = "the file changed during the check, or another program was writing it.";
    private const string UnavailableReason = "FileCat's helper for this check is not available.";

    private static string StoredCabinet => Path.Combine(CabUiText.RepositoryRoot, "tests", "FileCat.Core.Tests", "TestData", "Archives", "FileCat.Cab.Stored.cab");

    private static byte[] SignedCabinet() => new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([1, 2, 3]))
        .AddFile("signed.txt", 0, 0, 3).Sign(CabSignedFixture.Build).Build();

    /// <summary>The SHA-256 of a cabinet's signature area, as the inspector passes it to <c>Verify</c>; empty without one.</summary>
    private static byte[] AreaHash(byte[] cabinet)
    {
        var header = CabHeader.Read(new CabBytes(cabinet), 0, cabinet.Length, CancellationToken.None);
        var area = CabSignatureLocator.Find(header, cabinet.Length, out bool broken);
        Assert.False(broken);
        return area is null ? [] : SHA256.HashData(cabinet.AsSpan(checked((int)area.Offset), area.Length));
    }

    private sealed class CabBytes(byte[] data) : ICabSource
    {
        public long Length => data.Length;
        public void ReadExactly(long offset, Span<byte> buffer) => data.AsSpan(checked((int)offset), buffer.Length).CopyTo(buffer);
    }

    /// <summary>CAB-S-31 or CAB-S-37 with the reason of an outcome (`UI_TEXT.md` §5).</summary>
    private static string Unchecked(string id, string reason) => CabUiText.Fill(id, [KeyValuePair.Create<string, object>("reason", reason)]);

    private static string Field(InspectionReport report, string name) =>
        report.Sections.Single(section => section.Title == "Signature").Fields.Single(field => field.Name == name).Value;

    /// <summary>Runs time-limited work on a thread of its own, never on the shared pool that it might starve.</summary>
    private static Task<T> OwnThread<T>(Func<T> work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static byte[] Frame(ShellHostProtocol.Status status, string text)
    {
        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(bytes, System.Text.Encoding.UTF8, leaveOpen: true))
            ShellHostProtocol.WriteStatus(writer, status, text);
        return bytes.ToArray();
    }

    /// <summary>A directory junction, which any user may make.</summary>
    private static void Junction(string link, string target)
    {
        var start = new ProcessStartInfo(Path.Join(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string argument in new[] { "/d", "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("cmd.exe did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(10_000)) { process.Kill(entireProcessTree: true); process.WaitForExit(); }
        Assert.True(process.ExitCode == 0, output.GetAwaiter().GetResult() + errors.GetAwaiter().GetResult());
    }

    /// <summary>A verifier whose lease, once acquired, is followed by <paramref name="then"/>, before the report is read.</summary>
    private sealed class AfterAcquisition(ISignatureTrustVerifier inner, Action then) : ISignatureTrustVerifier
    {
        public ICabTrustLease? TryAcquire(FileContentSource source, CancellationToken ct, out SignatureTrustOutcome failure)
        {
            var lease = inner.TryAcquire(source, ct, out failure);
            try { then(); }
            catch
            {
                lease?.Dispose();
                throw;
            }
            return lease;
        }
    }

    private FileContentSource Unsigned()
    {
        string path = Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".cab");
        File.Copy(Path.Combine(CabUiText.RepositoryRoot, "tests", "FileCat.Core.Tests", "TestData", "Archives", "FileCat.Cab.Stored.cab"), path);
        return new FileContentSource(path);
    }

    private static SignatureTrustAnswer Answer(FileContentSource source, int embedded, int? catalog = null)
    {
        var native = ProtectedHexFile.Identity(source.HeldFile);
        return new(false, embedded, catalog, native.VolumeSerial,
            BinaryPrimitives.ReadUInt128LittleEndian(Convert.FromHexString(native.FileId)));
    }

    /// <summary>An answer about the file that <paramref name="path"/> names now.</summary>
    private static SignatureTrustAnswer AnswerAbout(string path, int embedded, int? catalog)
    {
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var native = ProtectedHexFile.Identity(file);
        return new(false, embedded, catalog, native.VolumeSerial,
            BinaryPrimitives.ReadUInt128LittleEndian(Convert.FromHexString(native.FileId)));
    }

    /// <summary>
    /// A scripted helper: its output is the ready frame (unless <c>ready</c> is false), the answer line and
    /// <c>trailing</c>; after that it ends, waits until it is ended (<c>blockAfterReady</c>), or its pipe breaks with
    /// <c>failure</c>. It records whether it was ended, how often it was released, and what it was sent.
    /// </summary>
    private sealed class ScriptedTrustHelper : ITrustHelper
    {
        private readonly ManualResetEventSlim _unblock = new(false);
        private readonly ManualResetEventSlim _blocked = new(false);
        private readonly MemoryStream _input = new();
        private int _disposals;
        public Stream Input => _input;
        public Stream Output { get; }
        public bool Killed { get; private set; }
        public int Disposals => Volatile.Read(ref _disposals);
        /// <summary>The bytes the verifier wrote to the helper's input (readable after release too).</summary>
        public byte[] Written => _input.ToArray();

        private readonly int _exitCode;

        public ScriptedTrustHelper(string? line, bool blockAfterReady = false, byte[]? trailing = null, int exitCode = 0,
            bool ready = true, Exception? failure = null)
        {
            _exitCode = exitCode;
            var bytes = new MemoryStream();
            using (var writer = new BinaryWriter(bytes, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                if (ready) ShellHostProtocol.WriteStatus(writer, ShellHostProtocol.Status.Text, ShellHostProtocol.ReadyMessage);
                if (line is not null) ShellHostProtocol.WriteStatus(writer, ShellHostProtocol.Status.Text, line);
                if (trailing is not null) writer.Write(trailing);
            }
            bytes.Position = 0;
            Output = blockAfterReady || failure is not null ? new ScriptedTail(bytes, _unblock, _blocked, failure) : bytes;
        }

        public bool WaitUntilBlocked(TimeSpan limit) => _blocked.Wait(limit);
        public void Kill() { Killed = true; _unblock.Set(); }
        public bool WaitForExit(TimeSpan remaining, out int exitCode) { exitCode = _exitCode; return true; }
        public void Dispose()
        {
            if (Interlocked.Increment(ref _disposals) != 1) return;
            _unblock.Set();
            Input.Dispose();
            Output.Dispose();
        }

        /// <summary>The scripted bytes, then a wait until the helper is ended, or a broken pipe.</summary>
        private sealed class ScriptedTail(MemoryStream prefix, ManualResetEventSlim unblock,
            ManualResetEventSlim blocked, Exception? failure) : Stream
        {
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
            public override int Read(Span<byte> buffer)
            {
                int read = prefix.Read(buffer);
                if (read != 0) return read;
                if (failure is not null) throw failure;
                blocked.Set();
                unblock.Wait();
                return 0;
            }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
