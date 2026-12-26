using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The private terminal host in a PTY of the given size, through the platform's script command, for tests of what the real host
/// writes: its output is kept byte for byte (as Latin-1 text), and keys are written as a terminal sends them. DISPLAY,
/// WAYLAND_DISPLAY, SSH variables and FILECAT_OSC52 are removed unless the test gives them, so no real clipboard is
/// reachable.
/// </summary>
internal sealed class PrivateHostPty : IDisposable
{
    /// <summary>The test collection of every class that starts the real host: one at a time, none beside other tests.</summary>
    internal const string Collection = "Real terminal host in a PTY";

    // F3 as CSI 13~: the toolkit takes ESC O R for the reply to its startup cursor query, which a test PTY never answers.
    internal const string End = "\u001b[F", Up = "\u001b[A", Down = "\u001b[B", F3 = "\u001b[13~", Enter = "\r";

    private readonly Process _process;
    private readonly MemoryStream _output = new();
    private readonly Task _reading;
    private readonly string _home;

    /// <summary>Existing PTY suites qualified for the Linux util-linux script route.</summary>
    internal static bool Available => OperatingSystem.IsLinux() && File.Exists("/usr/bin/script");

    /// <summary>The reviewed-command suite can use either Linux or macOS script.</summary>
    internal static bool CommandAvailable => (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) &&
        File.Exists("/usr/bin/script");

    /// <param name="jobControlShell">Start an interactive bash in the PTY and the host from it, as a job a suspend can stop
    /// and fg resume; the test then waits for the host as usual.</param>
    internal PrivateHostPty(int columns, int rows, Action<string> populate, IReadOnlyDictionary<string, string>? environment = null,
        IReadOnlyList<string>? arguments = null, bool jobControlShell = false)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The private PTY fixture requires Linux or macOS.");
        Fixture = Path.Join("/tmp", "filecat-terminal-pty-" + Guid.NewGuid().ToString("N"));
        _home = Directory.CreateTempSubdirectory("filecat-pty-home-").FullName;
        Directory.CreateDirectory(Fixture, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.CreateDirectory(Source);
        Directory.CreateDirectory(Path.Join(Fixture, "dst"));
        populate(Source);
        string dotnet = Path.Join(new DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory()).Parent!.Parent!.Parent!.FullName, "dotnet");
        var start = new ProcessStartInfo("/usr/bin/script")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // The host's own options follow the fixture, each in single quotes for the shell script starts.
        string extra = string.Concat((arguments ?? []).Select(argument => " '" + argument.Replace("'", "'\\''", StringComparison.Ordinal) + "'"));
        string host = $"'{dotnet}' '{HostDll()}' --fixture '{Fixture}'{extra}";
        string command = jobControlShell ? $"stty cols {columns} rows {rows}; exec bash --norc --noprofile -i" :
            $"stty cols {columns} rows {rows}; exec {host}";
        if (OperatingSystem.IsMacOS())
        {
            // BSD script takes the transcript path before a command and uses -F for flushing.
            foreach (string argument in new[] { "-qF", "/dev/null", "/bin/sh", "-c", command })
                start.ArgumentList.Add(argument);
        }
        else
        {
            foreach (string argument in new[] { "-q", "-f", "-e", "-c", command, "/dev/null" })
                start.ArgumentList.Add(argument);
        }
        foreach (string name in new[] { "DISPLAY", "WAYLAND_DISPLAY", "SSH_CONNECTION", "SSH_TTY", "SSH_CLIENT", "FILECAT_OSC52",
                     "FILECAT_TITLE", "TMUX", "STY", "COLORTERM", "WT_SESSION", "TERM_PROGRAM" })
            start.Environment.Remove(name);
        start.Environment["TERM"] = "xterm-256color";
        start.Environment["HOME"] = _home;
        start.Environment["SHELL"] = "/bin/sh";
        foreach (var (name, value) in environment ?? new Dictionary<string, string>()) start.Environment[name] = value;
        _process = Process.Start(start)!;
        if (jobControlShell)
        {
            Thread.Sleep(500);
            _process.StandardInput.Write(host + "\r");
            _process.StandardInput.Flush();
        }
        _reading = Task.Run(async () =>
        {
            var buffer = new byte[16384];
            int read;
            while ((read = await _process.StandardOutput.BaseStream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                lock (_output) _output.Write(buffer, 0, read);
        });
    }

    internal string Fixture { get; }

    internal string Source => Path.Join(Fixture, "src");

    /// <summary>Everything the host wrote so far, one character per byte.</summary>
    internal string Output
    {
        get { lock (_output) return Encoding.Latin1.GetString(_output.GetBuffer(), 0, (int)_output.Length); }
    }

    /// <summary>The output with controls shown as ^, for failure messages.</summary>
    internal string Printable => new(Output.Select(c => c < 0x20 && c != '\n' ? '^' : c).ToArray());

    /// <summary>The last characters of <see cref="Printable"/>. The host may still write, so the output is read once.</summary>
    internal string LastPrinted(int characters)
    {
        string all = Printable;
        return all[^Math.Min(characters, all.Length)..];
    }

    internal void Keys(params string[] keys)
    {
        foreach (string key in keys)
        {
            _process.StandardInput.Write(key);
            _process.StandardInput.Flush();
            Thread.Sleep(300);
        }
    }

    internal bool WaitFor(Func<string, bool> condition, TimeSpan timeout) => SpinWait.SpinUntil(() => condition(Output), timeout);

    /// <summary>Whether the host (and script around it) exited within the time.</summary>
    internal bool WaitForExit(TimeSpan timeout) => _process.WaitForExit(timeout);

    public void Dispose()
    {
        try { _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        _process.WaitForExit(10_000);
        _reading.Wait(TimeSpan.FromSeconds(5));
        _process.Dispose();
        Directory.Delete(_home, recursive: true);
        Directory.Delete(Fixture, recursive: true);
    }

    /// <summary>A host built beside these tests (a build-only reference of this project), without other names the private one.</summary>
    internal static string HostDll(string project = "FileCat.Terminal.PrivateHost", string assembly = "filecat-tui.dll")
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        string host;
        if (output.Parent?.Name == "FileCat.Terminal.Tests" && output.Parent.Parent?.Name == "bin")
            host = Path.Join(output.Parent.Parent.FullName, project, output.Name, assembly);
        else
        {
            var checkout = output;
            while (checkout is not null && !File.Exists(Path.Join(checkout.FullName, "FileCat.slnx"))) checkout = checkout.Parent;
            if (checkout is null) throw new IOException("The checkout was not found.");
            host = Path.Join(checkout.FullName, "src", project, "bin", output.Parent!.Name, "net10.0", assembly);
        }
        if (!File.Exists(host)) throw new IOException("The terminal host is not built: " + host);
        return host;
    }
}

/// <summary>Each test that starts the real host runs alone: several hosts beside the session tests slowed their waits.</summary>
[CollectionDefinition(PrivateHostPty.Collection, DisableParallelization = true)]
public sealed class PrivateHostPtyCollection;
