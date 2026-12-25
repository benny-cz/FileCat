using System.Collections.Concurrent;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

public sealed class TerminalMouseTests
{
    [Fact]
    public void Mouse_focus_mark_and_wheel_obey_the_rendered_panel_bounds()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        string root = Path.Join("/tmp", "filecat-terminal-mouse-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string left = Path.Join(root, "src"), right = Path.Join(root, "dst");
            Directory.CreateDirectory(left);
            Directory.CreateDirectory(right);
            for (int i = 0; i < 30; i++) File.WriteAllText(Path.Join(left, $"item-{i:D2}.txt"), i.ToString());
            File.WriteAllText(Path.Join(right, "right.bin"), "R");
            using var paths = PrototypePaths.Open(root);
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            string[] Frame(int width = 80, int height = 24)
            {
                Drain();
                return session.Render(width, height).AsMonospaceText().Split('\n');
            }
            bool WaitFor(Func<string[], bool> condition) =>
                SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));

            Assert.True(WaitFor(lines => lines[4].Contains("item-00.txt", StringComparison.Ordinal) &&
                lines[4].Contains("right.bin", StringComparison.Ordinal)));
            Assert.False(session.OnMouse(39, 4, TerminalMouseAction.Focus)); // center divider
            Assert.False(session.OnMouse(79, 4, TerminalMouseAction.Focus)); // unused edge cell
            Assert.False(session.OnMouse(3, 21, TerminalMouseAction.Focus)); // status area
            Assert.True(session.OnMouse(3, 4, TerminalMouseAction.Focus));
            Assert.Contains(">  item-00.txt", Frame()[4], StringComparison.Ordinal);
            Assert.True(session.OnMouse(3, 5, TerminalMouseAction.ToggleMark));
            Assert.Contains("* item-01.txt", Frame()[5], StringComparison.Ordinal);

            Assert.True(session.OnMouse(3, 10, TerminalMouseAction.WheelDown));
            Assert.Contains("item-02.txt", Frame()[3], StringComparison.Ordinal);
            Assert.True(session.OnMouse(45, 4, TerminalMouseAction.Focus));
            Assert.Contains("ACTIVE R", Frame()[0], StringComparison.Ordinal);
            Assert.True(session.OnMouse(3, 10, TerminalMouseAction.WheelUp));
            Assert.Contains("ACTIVE R", Frame()[0], StringComparison.Ordinal); // wheel does not swap panels

            Frame(70, 20);
            Assert.True(session.OnMouse(65, 4, TerminalMouseAction.Focus)); // one visible panel
            Assert.Contains("ACTIVE R", Frame(70, 20)[0], StringComparison.Ordinal);
            // A compact terminal's single panel takes clicks (M-46); below 40 x 12 nothing does.
            Frame(50, 15);
            Assert.True(session.OnMouse(3, 4, TerminalMouseAction.Focus));
            Frame(30, 10);
            Assert.False(session.OnMouse(3, 4, TerminalMouseAction.Focus));
            Frame();
            session.OnKey(new KeyChord("F5", KeyMods.None), null);
            Assert.True(WaitFor(lines => lines[0].Contains("Copy", StringComparison.Ordinal)));
            Assert.False(session.OnMouse(3, 4, TerminalMouseAction.Focus)); // review cannot be accepted by mouse
            session.OnKey(new KeyChord("Escape", KeyMods.None), null);
            Assert.Empty(Directory.GetFiles(paths.Journals));
            owner.Stop();
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
