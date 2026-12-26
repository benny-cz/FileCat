using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.Terminal.Tests;

/// <summary>Editor and shell handoff requests from the real session, without running a child on the test terminal.</summary>
public sealed class TerminalHandoffTests
{
    [Fact]
    public void Windows_editor_and_shell_use_checked_executables_and_structured_arguments()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows console handoff requires Windows."); return; }
        string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string command = Path.Combine(system, "cmd.exe");
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["PATH"] = system,
            ["VISUAL"] = "\"" + command + "\" /c \"exit 7\"",
            ["ComSpec"] = command,
        };
        TerminalHandoff.EnvironmentForTest.Value = name => environment.GetValueOrDefault(name);
        try
        {
            var editor = Assert.IsType<ValueTuple<string, string[]>>(TerminalHandoff.EditorCommand(out LocalizedText? problem));
            Assert.Null(problem);
            Assert.Equal(command, editor.Item1);
            Assert.Equal(["/c", "exit 7"], editor.Item2);
            Assert.Equal(command, TerminalHandoff.ShellCommand(out problem));
            Assert.Null(problem);

            environment["VISUAL"] = "cmd.exe /c exit 7";
            Assert.Equal(command, TerminalHandoff.EditorCommand(out problem)?.Executable);
            environment["VISUAL"] = "cmd.exe /c \"exit 7";
            Assert.Null(TerminalHandoff.EditorCommand(out problem));
            Assert.Contains("balanced double quotes", problem);
            environment["ComSpec"] = "cmd.exe";
            Assert.Null(TerminalHandoff.ShellCommand(out problem));
            Assert.Contains("absolute path", problem);

            using var handoff = new TerminalHandoff(command, ["/c", "exit", "7"], system,
                LocalizedText.Rendered("filecat-tui: test child"), null, null);
            Assert.Equal(7, handoff.Run());
        }
        finally { TerminalHandoff.EnvironmentForTest.Value = null; }
    }

    private static string Script(TerminalSessionFixture fixture, string name)
    {
        string bin = Path.Join(fixture.Root, "bin");
        if (OperatingSystem.IsLinux())
            Directory.CreateDirectory(bin, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string path = Path.Join(bin, name);
        File.WriteAllText(path, "#!/bin/sh\nexit 0\n");
        if (OperatingSystem.IsLinux())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        return path;
    }

    [Fact]
    public void F4_hands_the_focused_file_to_the_trusted_editor_and_holds_mutations_until_it_returns()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("editor");
        string file = Path.Join(fixture.Source, "notes.txt");
        File.WriteAllText(file, "text");
        string editor = Script(fixture, "fake-editor");
        var environment = new Dictionary<string, string> { ["VISUAL"] = editor + " --wait", ["PATH"] = "/usr/bin:/bin" };
        TerminalHandoff.EnvironmentForTest.Value = name => environment.GetValueOrDefault(name);
        try
        {
            var session = fixture.Start();
            using var peer = new AccountMutationCoordinator(fixture.Root);
            int requests = 0;
            session.HandoffRequested += () => requests++;
            Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal)));
            fixture.Key("End");
            fixture.Key("F4");
            Assert.Equal(1, requests);
            var handoff = Assert.IsType<TerminalHandoff>(session.TakeHandoff());
            Assert.Equal(editor, handoff.Executable);
            Assert.Equal(["--wait", file], handoff.Arguments);
            Assert.Equal(fixture.Source, handoff.WorkingDirectory);
            Assert.Equal(file, handoff.EditedPath);
            Assert.Null(peer.TryAcquire());
            session.HandoffFinished(handoff, 0);
            using (Assert.IsType<AccountMutationCoordinator.Lease>(peer.TryAcquire())) { }
            Assert.True(fixture.WaitFor(frame => frame.Contains("Back from fake-editor; panels rechecked.", StringComparison.Ordinal)));

            environment["VISUAL"] = "vim -c 'set nu'";
            fixture.Key("F4");
            Assert.Equal(1, requests);
            Assert.Null(session.TakeHandoff());
            Assert.True(fixture.WaitFor(frame => frame.Contains("VISUAL contains shell syntax", StringComparison.Ordinal)));

            environment["VISUAL"] = editor;
            using (var held = Assert.IsType<AccountMutationCoordinator.Lease>(peer.TryAcquire()))
            {
                fixture.Key("F4");
                Assert.Null(session.TakeHandoff());
                Assert.True(fixture.WaitFor(frame => frame.Contains("owns file changes now", StringComparison.Ordinal)));
            }
        }
        finally { TerminalHandoff.EnvironmentForTest.Value = null; }
    }

    [Fact]
    public void Ctrl_O_starts_the_trusted_shell_in_the_active_folder_without_holding_mutations()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("shell");
        string shell = Script(fixture, "fake-shell");
        var environment = new Dictionary<string, string> { ["SHELL"] = shell };
        TerminalHandoff.EnvironmentForTest.Value = name => environment.GetValueOrDefault(name);
        try
        {
            var session = fixture.Start();
            using var peer = new AccountMutationCoordinator(fixture.Root);
            Assert.True(fixture.WaitFor(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)));
            fixture.Key("O", KeyMods.Ctrl);
            var handoff = Assert.IsType<TerminalHandoff>(session.TakeHandoff());
            Assert.Equal(shell, handoff.Executable);
            Assert.Empty(handoff.Arguments);
            Assert.Equal(fixture.Source, handoff.WorkingDirectory);
            Assert.Null(handoff.EditedPath);
            using (Assert.IsType<AccountMutationCoordinator.Lease>(peer.TryAcquire())) { }
            session.HandoffFinished(handoff, 3);
            Assert.True(fixture.WaitFor(frame => frame.Contains("fake-shell exited with code 3", StringComparison.Ordinal)));

            environment["SHELL"] = "bash";
            fixture.Key("O", KeyMods.Ctrl);
            Assert.Null(session.TakeHandoff());
            Assert.True(fixture.WaitFor(frame => frame.Contains("SHELL must be an absolute path", StringComparison.Ordinal)));
        }
        finally { TerminalHandoff.EnvironmentForTest.Value = null; }
    }
}
