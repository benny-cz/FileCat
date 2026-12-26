using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Content;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.App.Tests;

/// <summary>FCUX-008: explicit immutable scope, complete selectable results and user-owned clipboard.</summary>
public sealed class ViewerChecksumScopeTests
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string ClipboardSentinel = "clipboard content the user is keeping";

    [AvaloniaTheory]
    [InlineData(480)]
    [InlineData(980)]
    public async Task One_byte_selection_hashes_one_byte_and_complete_results_remain_selectable_until_explicit_copy(int width)
    {
        byte[] bytes = [0x00, 0x10, 0x2a, 0x80, 0xff];
        using var f = await Fixture.Create(bytes, width: width);
        f.Hex.GoTo(2, select: true, length: 1);
        f.Show();
        Assert.Equal(1, f.Scope.SelectedIndex);
        Assert.Contains("1 byte at 0x2", Assert.IsType<string>(f.Scope.SelectedItem));
        Assert.DoesNotContain("SHA-256:", f.Result);
        Assert.Equal(ClipboardSentinel, await f.ClipboardText());
        await f.Compute();
        Assert.Contains("selected range 0x2–0x2, 1 of 1 byte read", f.Result);
        Assert.Contains("SHA-256: " + Hash([bytes[2]]), f.Result);
        Assert.Contains($"CRC-32: {Crc32.Append(0, [bytes[2]]):x8}", f.Result);
        Assert.Equal(ClipboardSentinel, await f.ClipboardText());
        var box = Field<TextBox>(f.Viewer, "_checksumResult");
        f.Viewer.UpdateLayout();
        Assert.Equal(width, f.Viewer.Bounds.Width);
        var origin = box.TranslatePoint(default, f.Viewer)!.Value;
        Assert.InRange(box.Bounds.Width, 100, width);
        Assert.InRange(box.Bounds.Height, 80, 190);
        Assert.InRange(origin.X, 0, f.Viewer.Bounds.Width - box.Bounds.Width);
        Assert.InRange(origin.Y, 0, f.Viewer.Bounds.Height - box.Bounds.Height);
        Assert.True(box.IsReadOnly);
        Assert.Equal("Checksum results", AutomationProperties.GetName(box));
        if (OperatingSystem.IsLinux())
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(f.Result, AutomationProperties.GetHelpText(box));
        }
        box.SelectAll();
        Assert.Equal(f.Result, box.SelectedText);
        string result = f.Result;
        f.Hex.GoTo(4);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(result, f.Result);
        Assert.True(Field<Border>(f.Viewer, "_checksumPanel").IsVisible);
        await (Task)Invoke(f.Viewer, "CopyChecksumAsync")!;
        Assert.Equal(result, await f.ClipboardText());
    }

    [AvaloniaTheory]
    [InlineData(720, 300)]
    [InlineData(720, 500)]
    [InlineData(480, 300)]
    [InlineData(480, 500)]
    public async Task Narrow_checksum_result_stays_inside_viewer_and_grows_when_window_expands(int width, int height)
    {
        using var f = await Fixture.Create([0, 1, 2, 3, 4], width: width, height: height);
        f.Show();
        await f.Compute();
        var result = Field<TextBox>(f.Viewer, "_checksumResult");
        var copyButton = Field<Button>(f.Viewer, "_copyChecksum");
        Assert.Contains("SHA-256:", f.Result);
        Assert.Contains("content.bin", AutomationProperties.GetHelpText(f.Scope));
        if (width == 480 && height == 300)
        {
            Assert.False(Field<TextBlock>(f.Viewer, "_checksumHeading").IsVisible);
            Assert.False(Field<TextBlock>(f.Viewer, "_checksumSourceName").IsVisible);
        }

        void InsideViewer(Control control)
        {
            Dispatcher.UIThread.RunJobs();
            f.Viewer.CaptureRenderedFrame()?.Dispose();
            f.Viewer.UpdateLayout();
            var origin = control.TranslatePoint(default, f.Viewer)!.Value;
            Assert.InRange(origin.X, 0, f.Viewer.Bounds.Width - control.Bounds.Width);
            Assert.InRange(origin.Y, 0, f.Viewer.Bounds.Height - control.Bounds.Height);
        }

        InsideViewer(result);
        InsideViewer(copyButton);
        double narrowMaxHeight = result.MaxHeight;
        f.Viewer.Height = 850;
        InsideViewer(result);
        Assert.True(result.MaxHeight > narrowMaxHeight,
            $"Result max height stayed {result.MaxHeight} after viewer grew to {f.Viewer.Bounds.Height}");
        f.Viewer.Height = height;
        InsideViewer(result);
        Assert.Equal(narrowMaxHeight, result.MaxHeight);
        result.SelectAll();
        Assert.Equal(f.Result, result.SelectedText);
    }

    [AvaloniaFact]
    public async Task Whole_file_is_an_explicit_scope_and_opening_the_panel_does_not_compute_or_replace_clipboard()
    {
        byte[] bytes = [1, 2, 3, 4, 5];
        using var f = await Fixture.Create(bytes);
        Assert.Equal(0, f.Hex.Selection.Length);
        f.Show();
        Assert.Single(f.Scope.Items);
        Assert.Equal(0, f.Scope.SelectedIndex);
        Assert.Contains("Whole file", Assert.IsType<string>(f.Scope.SelectedItem));
        Assert.DoesNotContain("SHA-256:", f.Result);
        Assert.Null(typeof(ViewerWindow).GetField("_checksumCts", Fields)!.GetValue(f.Viewer));
        Assert.Equal(ClipboardSentinel, await f.ClipboardText());
        await f.Compute();
        Assert.Contains("whole file, 5 of 5 bytes read", f.Result);
        Assert.Contains("SHA-256: " + Hash(bytes), f.Result);
        f.Hex.GoTo(1, select: true, length: 1);
        f.Show();
        Assert.Equal(1, f.Scope.SelectedIndex);
        f.Scope.SelectedIndex = 0;
        await f.Compute();
        Assert.Contains("whole file, 5 of 5 bytes read", f.Result);
        Assert.Contains("SHA-256: " + Hash(bytes), f.Result);
        Assert.Equal(ClipboardSentinel, await f.ClipboardText());
    }

    [AvaloniaFact]
    public async Task Scope_review_captures_range_before_caret_movement()
    {
        byte[] bytes = [1, 2, 3, 4, 5];
        using var f = await Fixture.Create(bytes);
        f.Hex.GoTo(1, select: true, length: 2);
        f.Show();
        f.Hex.GoTo(4, select: true, length: 1);
        await f.Compute();
        Assert.Contains("selected range 0x1–0x2, 2 of 2 bytes read", f.Result);
        Assert.Contains("SHA-256: " + Hash(bytes[1..3]), f.Result);
    }

    [AvaloniaFact]
    public async Task An_early_end_is_visible_with_actual_count_and_full_partial_hash_without_clipboard_access()
    {
        byte[] bytes = [1, 2, 3, 4, 5];
        using var f = await Fixture.Create(bytes, new TestSource(bytes, reportedLength: 100));
        f.Show();
        await f.Compute();
        Assert.Contains("INCOMPLETE", f.Result);
        Assert.Contains("5 of 100 bytes read", f.Result);
        Assert.Contains("SHA-256: " + Hash(bytes), f.Result);
        Assert.Contains("incomplete", Field<TextBlock>(f.Viewer, "_status").Text);
        Assert.Equal(ClipboardSentinel, await f.ClipboardText());
    }

    [AvaloniaTheory]
    [InlineData("stop")]
    [InlineData("escape_from_results")]
    [InlineData("source_changed")]
    [InlineData("read_error")]
    [InlineData("scope_moved")]
    public async Task Delayed_checksum_retains_scope_and_handles_cancellation_revision_and_read_failure(string action)
    {
        byte[] bytes = Enumerable.Range(0, 4 * PagedReader.PageSize).Select(i => (byte)(i % 251)).ToArray();
        var source = new TestSource(bytes);
        using var f = await Fixture.Create(bytes, source);
        // Navigation commits a current accessible row and can request its page before painting.
        // Arm before that legitimate demand, so both it and checksum work share the held read.
        source.Arm();
        if (action == "scope_moved") f.Hex.GoTo(TestSource.HeldOffset, select: true, length: 4096);
        f.Show();
        var work = f.Compute();
        try
        {
            await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(work.IsCompleted);
            var stop = Field<Button>(f.Viewer, "_stopChecksum");
            Assert.True(stop.IsVisible);
            if (action == "stop") stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else if (action == "escape_from_results")
            {
                Field<TextBox>(f.Viewer, "_checksumResult").Focus();
                var key = new KeyEventArgs { Key = Key.Escape, RoutedEvent = InputElement.KeyDownEvent };
                f.Viewer.RaiseEvent(key);
                Assert.True(key.Handled);
                Assert.True(f.Viewer.IsVisible);
            }
            else if (action == "source_changed") source.Revision++;
            else if (action == "read_error") source.FailRead = true;
            else f.Hex.GoTo(0, select: true, length: 8);
            source.Release.Set();
            await work;
            Assert.False(stop.IsVisible);
            Assert.Null(typeof(ViewerWindow).GetField("_checksumCts", Fields)!.GetValue(f.Viewer));
            if (action is "stop" or "escape_from_results")
            {
                Assert.Contains("Checksum canceled", f.Result);
                Assert.DoesNotContain("SHA-256:", f.Result);
                Assert.False(Field<Button>(f.Viewer, "_copyChecksum").IsEnabled);
            }
            else if (action == "source_changed")
            {
                Assert.Contains("source changed while computing", f.Result);
                Assert.DoesNotContain("SHA-256:", f.Result);
            }
            else if (action == "read_error")
            {
                Assert.Contains("READ ERROR: The operation failed. System message: “deterministic source failure” (IOException).", f.Result);
                Assert.Contains("INCOMPLETE", f.Result);
                Assert.Contains($"{TestSource.HeldOffset:N0} of {bytes.Length:N0} bytes read", f.Result);
            }
            else
            {
                Assert.Contains("selected range 0x20000–0x20FFF", f.Result);
                Assert.Contains("SHA-256: " + Hash(bytes[(int)TestSource.HeldOffset..((int)TestSource.HeldOffset + 4096)]), f.Result);
            }
            Assert.Equal(ClipboardSentinel, await f.ClipboardText());
        }
        finally
        {
            source.Release.Set();
            await work;
        }
    }

    [AvaloniaTheory]
    [InlineData("computing", "same")]
    [InlineData("computing", "changed")]
    [InlineData("computed", "same")]
    [InlineData("computed", "changed")]
    [InlineData("computed", "of the same length")]
    [InlineData("computed", "of the same length, as far as known")]
    [InlineData("computed", "of another length, as far as known")]
    [InlineData("reviewed", "changed")]
    public async Task A_refresh_stops_a_checksum_and_keeps_only_one_of_the_same_content(string checksum, string content)
    {
        // The panel said "Computing…" for good after a refresh, or showed the old content's checksum beside the new content.
        const string reopen = " Open Checksum again to review the current scope before computing.";
        byte[] bytes = Enumerable.Range(0, 4 * PagedReader.PageSize).Select(i => (byte)(i % 251)).ToArray(), other = [.. bytes];
        if (content != "same") other[7]++;
        if (content.StartsWith("of another length", StringComparison.Ordinal)) other = other[..^1];
        // Some ZIPs say no more than the length of what they hold, and a CAB does not promise even that.
        bool known = !content.EndsWith("as far as known", StringComparison.Ordinal);
        var source = new TestSource(bytes) { Revision = content == "of the same length" ? 0 : 1, RevisionKnown = known };
        using var f = await Fixture.Create(bytes, source);
        var stop = Field<Button>(f.Viewer, "_stopChecksum");
        var copy = Field<Button>(f.Viewer, "_copyChecksum");
        f.Show();
        Task work = Task.CompletedTask;
        if (checksum == "computing")
        {
            source.Arm();
            work = f.Compute();
            await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(stop.IsVisible);
        }
        else if (checksum == "computed") await f.Compute();
        string before = f.Result;
        Assert.Equal(checksum == "computed", copy.IsEnabled);

        await f.Refresh(new TestSource(other) { Revision = content == "changed" ? 2 : source.Revision, RevisionKnown = known });
        string expected = (checksum, content) switch
        {
            ("computed", "same") => before,
            (_, "same") => "The refresh stopped the checksum. Choose Compute to start it again.",
            (_, "changed" or "of another length, as far as known") => "The file changed." + reopen,
            _ => "The file may have changed." + reopen,
        };
        Assert.Equal((expected, false, expected == before), (f.Result, stop.IsVisible, copy.IsEnabled));
        source.Release.Set();
        await work;
        Assert.Equal((expected, false), (f.Result, stop.IsVisible));

        await f.Compute();
        if (content != "same")
        {
            Assert.Equal(expected, f.Result);
            f.Show();
            await f.Compute();
        }
        Assert.Contains("SHA-256: " + Hash(other), f.Result);
        Assert.True(copy.IsEnabled);
    }

    [AvaloniaFact]
    public async Task The_checksums_name_the_picture_that_the_viewer_has_gone_on_to()
    {
        using var f = await Fixture.Create([1, 2, 3]);
        f.Show();
        await f.Compute();
        // Two files can have the same length and time.
        string next = Path.Join(f.Root, "next.bin");
        await f.Refresh(new TestSource([4, 5, 6]) { Revision = File.GetLastWriteTimeUtc(Path.Join(f.Root, "content.bin")).Ticks }, next);
        for (int asked = 0; asked < 2; asked++)
        {
            Assert.StartsWith("Another file is shown now. Open Checksum again", f.Result);
            Assert.False(Field<Button>(f.Viewer, "_copyChecksum").IsEnabled);
            await f.Compute();
        }
        f.Show();
        var name = Field<TextBlock>(f.Viewer, "_checksumSourceName");
        Assert.Equal((next, next, "Source: " + next), (name.Text, ToolTip.GetTip(name), AutomationProperties.GetHelpText(f.Scope)));
        await f.Compute();
        Assert.StartsWith("Source: " + next, f.Result);
        Assert.Contains("SHA-256: " + Hash([4, 5, 6]), f.Result);
    }

    [AvaloniaTheory]
    [InlineData("the panel is closed")]
    [InlineData("another scope is chosen")]
    [InlineData("the checksums are opened again")]
    [InlineData("the file changes")]
    public async Task The_status_line_does_not_go_on_computing_once(string end)
    {
        var bytes = new byte[4 * PagedReader.PageSize];
        var source = new TestSource(bytes);
        using var f = await Fixture.Create(bytes, source);
        f.Hex.GoTo(1, select: true, length: 1);
        f.Show();
        f.Scope.SelectedIndex = 0;
        source.Arm();
        var work = f.Compute();
        await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var status = Field<TextBlock>(f.Viewer, "_status");
        Assert.Equal("Computing checksums…", status.Text);
        if (end == "the panel is closed")
            Assert.IsType<WrapPanel>(f.Scope.Parent).Children.OfType<Button>().Single(button => button.Content is "Close checksums")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        else if (end == "another scope is chosen") f.Scope.SelectedIndex = 1;
        else if (end == "the checksums are opened again") f.Show();
        else
        {
            source.Revision++;
            await ((Task)Invoke(f.Viewer, "CheckForChanges")!).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
        string expected = (end == "the file changes" ? "The file changed on disk; showing its current content. " : "") + "Checksum canceled.";
        Assert.Equal(expected, status.Text);
        source.Release.Set();
        await work;
        Assert.Equal(expected, status.Text);
        f.Show();
        Assert.StartsWith("Choose the scope, then Compute.", f.Result);
    }

    [AvaloniaFact]
    public async Task A_checksum_stopped_as_it_ends_says_so()
    {
        // Stop came after the last byte was read, but before its result was shown: "Computing…" stayed for good.
        byte[] bytes = [1, 2, 3];
        var source = new TestSource(bytes);
        using var f = await Fixture.Create(bytes, source);
        f.Show();
        int looks = source.RevisionLooks;
        var work = f.Compute();
        // This is the thread that shows the result, so it cannot do that meanwhile.
        Assert.True(SpinWait.SpinUntil(() => source.RevisionLooks == looks + 2, TimeSpan.FromSeconds(10)));
        Thread.Sleep(50);
        Field<Button>(f.Viewer, "_stopChecksum").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await work;
        Assert.Contains("Checksum canceled", f.Result);
        Assert.Equal("Checksum canceled.", Field<TextBlock>(f.Viewer, "_status").Text);
        Assert.False(Field<Button>(f.Viewer, "_copyChecksum").IsEnabled);
    }

    [AvaloniaFact]
    public async Task A_source_without_revision_evidence_does_not_claim_verified_current_content()
    {
        byte[] bytes = [1, 2, 3];
        using var f = await Fixture.Create(bytes, new TestSource(bytes) { RevisionKnown = false });
        f.Show();
        await f.Compute();
        Assert.Contains("SHA-256: " + Hash(bytes), f.Result);
        Assert.Contains("Revision unavailable: source consistency could not be verified", f.Result);
        Assert.Equal(ClipboardSentinel, await f.ClipboardText());
    }

    [AvaloniaFact]
    public async Task A_length_only_revision_is_qualified_in_the_selectable_result()
    {
        byte[] bytes = [1, 2, 3];
        using var f = await Fixture.Create(bytes, new TestSource(bytes) { Revision = 0 },
            width: 480, height: 300);
        f.Show();
        await f.Compute();
        Assert.Contains("SHA-256: " + Hash(bytes), f.Result);
        Assert.Contains("only file length was compared; source consistency could not be verified", f.Result);
        Assert.DoesNotContain("Revision evidence unchanged during read", f.Result);
        Assert.Equal(ClipboardSentinel, await f.ClipboardText());
    }

    [AvaloniaFact]
    public async Task A_failed_explicit_copy_keeps_the_selectable_result_and_explains_the_failure()
    {
        using var f = await Fixture.Create([1, 2, 3]);
        f.Show();
        await f.Compute();
        string result = f.Result;
        var clipboard = DispatchProxy.Create<IClipboard, FailedClipboard>();
        await f.Viewer.CopyChecksumToAsync(clipboard);
        Assert.Equal(result, f.Result);
        Assert.Contains("Checksum results could not be copied: The operation failed. System message: “clipboard busy” (IOException).",
            Field<TextBlock>(f.Viewer, "_status").Text);
        Assert.Equal(ClipboardSentinel, await f.ClipboardText());
    }

    [AvaloniaFact]
    public async Task Unknown_source_length_cannot_be_reported_as_a_complete_empty_file_checksum()
    {
        using var f = await Fixture.Create([1, 2, 3], new TestSource([1, 2, 3], reportedLength: -1) { RevisionKnown = false });
        f.Show();
        await f.Compute();
        Assert.Contains("source length is unavailable", f.Result);
        Assert.DoesNotContain("SHA-256:", f.Result);
        Assert.Equal(ClipboardSentinel, await f.ClipboardText());
    }

    public class FailedClipboard : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name == nameof(IClipboard.SetDataAsync)
            ? Task.FromException(new IOException("clipboard busy")) : throw new NotSupportedException(method?.Name);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static object? Invoke(object owner, string name, params object?[] args) => owner.GetType().GetMethod(name, Fields)!.Invoke(owner, args);
    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Fields)!.GetValue(owner)!;
    private static async Task Until(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Checksum checkpoint was not reached.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private sealed class Fixture : IDisposable
    {
        public required string Root;
        public required AppServices Services;
        public required ViewerWindow Viewer;
        public HexView Hex => Field<HexView>(Viewer, "_hex");
        public ComboBox Scope => Field<ComboBox>(Viewer, "_checksumScope");
        public string Result => Viewer.ChecksumResultText;
        public static async Task<Fixture> Create(byte[] bytes, IContentSource? source = null, int width = 980, int? height = null)
        {
            string root = Path.Join(Path.GetTempPath(), "filecat-checksum-scope-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string path = Path.Join(root, "content.bin");
            File.WriteAllBytes(path, bytes);
            var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: Path.Join(root, "state")));
            var viewer = new ViewerWindow(services, source ?? new FileContentSource(path), path, hex: true) { Width = width };
            if (height is not null) viewer.Height = height.Value;
            viewer.Show();
            await Until(() => Field<DispatcherTimer>(viewer, "_changeTimer").IsEnabled);
            Field<DispatcherTimer>(viewer, "_changeTimer").Stop();
            await Until(() => (int)typeof(PagedReader).GetProperty("PendingLoads", Fields)!.GetValue(Field<PagedReader>(viewer, "_reader"))! == 0);
            await ClipboardExtensions.SetTextAsync(viewer.Clipboard!, ClipboardSentinel);
            return new Fixture { Root = root, Services = services, Viewer = viewer };
        }
        public void Show() => Invoke(Viewer, "ShowChecksum");
        public Task Compute() => ((Task)Invoke(Viewer, "ChecksumAsync")!).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        public async Task Refresh(IContentSource next, string? name = null)
        {
            await Until(() => Viewer.ReadyForRefresh);
            await Viewer.RefreshAsync(_ => Task.FromResult<IContentSource?>(next), name)
                .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Same(next, Field<PagedReader>(Viewer, "_reader").Source); // It did not fail.
        }
        public Task<string?> ClipboardText() => ClipboardExtensions.TryGetTextAsync(Viewer.Clipboard!);
        public void Dispose()
        {
            Viewer.Close();
            Services.Dispose();
            Directory.Delete(Root, recursive: true);
        }
    }

    private sealed class TestSource(byte[] bytes, long? reportedLength = null) : IContentSource
    {
        public const long HeldOffset = 2 * PagedReader.PageSize;
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ManualResetEventSlim Release = new();
        private int _armed, _revisionLooks;
        public int RevisionLooks => Volatile.Read(ref _revisionLooks);
        public long Revision = 1;
        public bool RevisionKnown = true, FailRead;
        public string DisplayName => "controlled checksum source";
        public long Length => reportedLength ?? bytes.LongLength;
        public bool CanSeek => true;
        public string? LocalPath => null;
        public ContentRevision? GetRevision()
        {
            Interlocked.Increment(ref _revisionLooks);
            return RevisionKnown ? new(Length, Interlocked.Read(ref Revision)) : null;
        }
        public void Arm() => Interlocked.Exchange(ref _armed, 1);
        public int Read(long offset, Span<byte> buffer)
        {
            if (offset == HeldOffset && Interlocked.Exchange(ref _armed, 0) != 0)
            {
                Entered.TrySetResult();
                if (!Release.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("Checksum test did not release its source.");
            }
            if (FailRead && offset >= HeldOffset) throw new IOException("deterministic source failure");
            if (offset >= bytes.Length) return 0;
            int count = (int)Math.Min(buffer.Length, bytes.Length - offset);
            bytes.AsSpan((int)offset, count).CopyTo(buffer);
            return count;
        }
        public void Dispose() => Release.Set();
    }
}
