using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

public sealed class TerminalPauseTests
{
    [Fact]
    public void Operations_pause_holds_a_paced_copy_then_resume_finishes_the_reviewed_bytes()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("The private terminal fixture requires Linux.");
            return;
        }
        string root = Path.Join("/tmp", "filecat-terminal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string source = Path.Join(root, "src"), destination = Path.Join(root, "dst");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            byte[] content = new byte[4 * 1024 * 1024];
            new Random(74).NextBytes(content);
            File.WriteAllBytes(Path.Join(source, "large.bin"), content);
            using var paths = PrototypePaths.Open(root);
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            string Frame() { Drain(); return session.Render(80, 24).AsMonospaceText(); }
            bool WaitFor(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));
            void Key(string name) => session.OnKey(new KeyChord(name, KeyMods.None), null);
            static long Bytes(string frame)
            {
                var match = Regex.Match(frame, @"\bBytes ([\d,]+)");
                return match.Success ? long.Parse(match.Groups[1].Value, NumberStyles.AllowThousands,
                    CultureInfo.InvariantCulture) : 0;
            }

            Assert.True(WaitFor(frame => frame.Contains("large.bin")));
            Key("End");
            Key("F5");
            Assert.True(WaitFor(frame => frame.Contains("F8 Start"))); // Capturing takes no key but Esc: F7 waits.
            Key("F7"); // A 1 MiB/s reviewed limit makes the pause boundary observable.
            Assert.True(WaitFor(frame => frame.Contains("F8 Start") && frame.Contains("1 MiB/s")));
            Key("F8");
            Key("F12");
            Assert.True(WaitFor(frame => frame.Contains("Running") && Bytes(frame) > 0 &&
                frame.Contains("Accounted") && frame.Contains("Current  large.bin")));
            Assert.True(WaitFor(frame => frame.Contains("MiB/s") || frame.Contains("KiB/s")));
            Key("P");
            Assert.True(WaitFor(frame => frame.Contains("Paused")));
            long held = Bytes(Frame());
            Thread.Sleep(350);
            Assert.Equal(held, Bytes(Frame()));
            Assert.False(File.Exists(Path.Join(destination, "large.bin")));
            Key("P");
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Drain();
                return !session.HasActiveWork && File.Exists(Path.Join(destination, "large.bin"));
            }, TimeSpan.FromSeconds(10)));
            Assert.Equal(content, File.ReadAllBytes(Path.Join(destination, "large.bin")));
            Assert.Equal(content, File.ReadAllBytes(Path.Join(source, "large.bin")));
            Assert.Contains("Accounted 100%", Frame(), StringComparison.Ordinal);
            string journal = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(paths.Journals, "job-*.fcj")));
            Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
            owner.Stop();
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
