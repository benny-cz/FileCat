using System.Text.RegularExpressions;

namespace FileCat.Terminal.Tests;

/// <summary>
/// M-50 at the real terminal host, in a PTY: over SSH with FILECAT_OSC52=1, Copy path and Copy name from the Actions menu
/// write exactly the OSC 52 sequences for the path and the name; without the opt-in the terminal receives no OSC 52 byte.
/// </summary>
[Collection(PrivateHostPty.Collection)]
public sealed partial class TerminalOsc52PtyTests
{
    private const string Name = "report one.txt";

    [Fact]
    public void Over_ssh_the_host_writes_the_exact_osc52_sequences_only_with_the_opt_in()
    {
        if (!PrivateHostPty.Available)
        {
            Assert.Skip("The PTY tests use util-linux script.");
            return;
        }
        var (allowed, path) = RunCopies(osc52: true);
        var sequences = Osc52Sequence().Matches(allowed).Select(match => match.Value).ToArray();
        Assert.True(sequences.Length == 2, "Expected two OSC 52 sequences in: " + allowed.Replace((char)0x1B, '^'));
        Assert.Equal(TerminalClipboard.Osc52(path), sequences[0]);
        Assert.Equal(TerminalClipboard.Osc52(Name), sequences[1]);
        var (refused, _) = RunCopies(osc52: false);
        Assert.Contains("Nothing copied over SSH", refused, StringComparison.Ordinal);
        Assert.DoesNotContain("]52;", refused, StringComparison.Ordinal);
    }

    /// <summary>Starts the host on a one-file fixture, runs Copy path and Copy name, and returns what it wrote.</summary>
    private static (string Output, string Path) RunCopies(bool osc52)
    {
        var environment = new Dictionary<string, string> { ["SSH_CONNECTION"] = "192.0.2.1 50000 192.0.2.2 22" };
        if (osc52) environment["FILECAT_OSC52"] = "1";
        using var pty = new PrivateHostPty(80, 24, source => File.WriteAllText(Path.Join(source, Name), "x"), environment);
        Assert.True(pty.WaitFor(output => output.Contains(Name, StringComparison.Ordinal), TimeSpan.FromSeconds(30)), pty.Printable);
        pty.Keys(PrivateHostPty.End);
        // Actions (C): the filter finds each entry wherever the menu lists it.
        pty.Keys("c", "copy the path", PrivateHostPty.Enter);
        pty.Keys("c", "copy the name", PrivateHostPty.Enter);
        Func<string, bool> done = osc52
            ? output => Osc52Sequence().Matches(output).Count >= 2
            : output => output.Contains("Nothing copied over SSH", StringComparison.Ordinal);
        Assert.True(pty.WaitFor(done, TimeSpan.FromSeconds(15)), pty.Printable);
        Thread.Sleep(500);
        return (pty.Output, Path.Join(pty.Source, Name));
    }

    [GeneratedRegex("\u001b\\]52;[^\u0007\u001b]*(\u0007|\u001b\\\\)")]
    private static partial Regex Osc52Sequence();
}
