using System.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;
using FileCat.Core.Tools;

namespace FileCat.Core.Tests;

/// <summary>
/// H-19's reader check end to end, as the owner's stopping rule for it asks (review round 5): each form round 5 found is
/// planned with a crafted name whose payload would create a marker, through the real program where this host has it.
/// The row must be refused and the payload must not run: a row the planner accepts is run as FileCat runs it, so a form
/// the check misses leaves its marker. Ordinary commands round 5 checked must be accepted, run, and do their work. The
/// payloads only create a file or folder named "pwned" (or delete a sibling file) in the test's own temp folder.
/// </summary>
public sealed class ApplyCommandReaderEndToEndTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    /// <summary>A form that must be refused: its program, its template (given the item's folder), the item's name, the
    /// mode, whether its payload ran, and a sibling file to create first.</summary>
    private sealed record Missed(string Label, string Program, Func<string, string> Template, string Name, bool ShellMode,
        Func<string, string, bool> Ran, string? Sibling = null);

    /// <summary>A command that must run: whether it did its work, given the folder, the item's path and what it printed.</summary>
    private sealed record Ordinary(string Label, string Program, Func<string, string> Template, string Name, bool ShellMode,
        Func<string, string, string, bool> Did);

    [Fact]
    public async Task Forms_round_5_found_are_refused_and_their_payload_never_runs()
    {
        var failures = new List<string>();
        int ran = 0;
        foreach (var c in OperatingSystem.IsWindows() ? WindowsMissed() : UnixMissed())
        {
            if (!Installed(c.Program))
            {
                output.WriteLine($"skipped, no {c.Program}: {c.Label}");
                continue;
            }
            ran++;
            var run = await RunAsync(c.Template, c.Name, c.ShellMode, c.Sibling);
            if (c.Ran(run.Folder, run.Printed)) failures.Add($"{c.Label}: the payload ran ({run.Printed.Trim()})");
            if (run.Problem is null) failures.Add($"{c.Label}: accepted");
        }
        Assert.SkipWhen(ran == 0, "None of the programs is installed.");
        Assert.Empty(failures);
    }

    [Fact]
    public async Task Ordinary_commands_round_5_checked_are_accepted_and_do_their_work()
    {
        var failures = new List<string>();
        int ran = 0;
        foreach (var c in OperatingSystem.IsWindows() ? WindowsOrdinary() : UnixOrdinary())
        {
            if (!Installed(c.Program))
            {
                output.WriteLine($"skipped, no {c.Program}: {c.Label}");
                continue;
            }
            ran++;
            var run = await RunAsync(c.Template, c.Name, c.ShellMode, null);
            if (run.Problem is not null) failures.Add($"{c.Label}: refused: {run.Problem}");
            else if (!c.Did(run.Folder, run.Item, run.Printed)) failures.Add($"{c.Label}: did not do its work ({run.Printed.Trim()})");
        }
        Assert.SkipWhen(ran == 0, "None of the programs is installed.");
        Assert.Empty(failures);
    }

    private static IEnumerable<Missed> UnixMissed()
    {
        const string sh = "x;touch pwned";
        yield return new("sh: a lone - ends the options", "sh", _ => "sh -c - \"echo {name}\"", sh, false, Marker);
        yield return new("bash: -o takes the next word, and the cluster goes on", "bash", _ => "bash -oc pipefail \"echo {name}\"", sh, false, Marker);
        yield return new("perl: -F takes the rest of its word only", "perl", _ => "perl -F -e \"print '{name}'\"", "x';BEGIN{system(q(touch pwned))};'", false, Marker);
        if (!OperatingSystem.IsMacOS())
            yield return new("script: -c after its file", "script", _ => "script -q /dev/null -c \"echo {name}\"", sh, false, Marker);
        yield return new("gawk: -W source=", "gawk", _ => "gawk -W \"source=BEGIN{print \"\"{name}\"\"}\"", "x\";system(\"touch pwned\");\"", false, Marker);
        yield return new("sed: -e after its file", "sed", _ => "sed /etc/hostname -e \"s#^#{stem}: #\"", "a#;e touch pwned;#.txt", false, Marker);
        yield return new("env: options inside -S", "env", _ => "env -S \"-i sh -c\" \"echo {name}\"", sh, false, Marker);
        yield return new("nine wrappers", "nice", _ => string.Concat(Enumerable.Repeat("nice ", 9)) + "sh -c \"echo {name}\"", sh, false, Marker);
        yield return new("shell mode: a command inside ${ }", "sh", _ => "echo ${x:-$(sh -c {name})}", sh, true, Marker);
        yield return new("shell mode: a command after a closed descriptor", "sh", _ => "2>&- sh -c {name}", sh, true, Marker);
        yield return new("shell mode: a command after &, as dash reads &>", "sh", _ => "echo x &>/dev/null sh -c {name}", sh, true, Marker);
        yield return new("shell mode: a name piped into sh", "sh", _ => "echo {name} | sh", sh, true, Marker);
        yield return new("shell mode: a name piped into xargs", "xargs", _ => "echo {name} | xargs touch", "a b.txt", true,
            (folder, _) => File.Exists(Path.Combine(folder, "a")));
        yield return new("bare Perl code", "perl", _ => "perl -le \"print {name}\"", "qx:uname:", false,
            (_, printed) => printed.Contains("Linux", StringComparison.Ordinal) || printed.Contains("Darwin", StringComparison.Ordinal));
        yield return new("shell mode: $'…' before a name", "sh", _ => "echo $'\\' {name}'", sh, true, Marker);
    }

    private static IEnumerable<Missed> WindowsMissed()
    {
        yield return new("pwsh: an en dash starts a parameter", "pwsh", _ => "pwsh -NoProfile " + (char)0x2013 + "Command Write-Output {name}",
            "x;New-Item pwned", false, Marker);
        yield return new("node: a value option it does not list", "node", _ => "node --v8-pool-size 4 -e \"console.log('{name}')\"",
            "x');require('fs').writeFileSync('pwned','');('", false, Marker);
        yield return new("cmd: for /f runs its ('…') text", "powershell",
            _ => "for /f \"delims=\" %i in ('powershell -NoProfile -Command Write-Output {name}') do @echo %i", "$(New-Item pwned)", true, Marker);
        yield return new("cmd: a name piped into PowerShell", "powershell", _ => "echo {name}| powershell -NoProfile -Command -", "$(New-Item pwned)", true, Marker);
        yield return new("cmd: a dash-led name for wsl", "wsl", _ => "wsl rm {name}", "-x.txt", true,
            (folder, _) => !File.Exists(Path.Combine(folder, ".-x.txt")), ".-x.txt");
        string apostrophe = "x" + (char)0x02BC + ".mkdir" + (char)0x02BC + "pwned" + (char)0x02BC + "." + (char)0x02BC;
        yield return new("a letter the ANSI code page brings to an apostrophe", "perl", _ => "perl -e \"print '{name}'\"", apostrophe, false, Marker);
    }

    private static IEnumerable<Ordinary> UnixOrdinary()
    {
        const string song = "my song;1.flac";
        yield return new("sh -c with the name as $1", "sh", _ => "sh -c \"printf %s \"\"$1\"\" > out.txt\" sh {name}", song, false,
            (folder, _, _) => Text(folder, "out.txt") == song);
        yield return new("shell mode: sh -c with the name as $1", "sh", _ => "sh -c 'printf %s \"$1\" > out.txt' sh {name}", song, true,
            (folder, _, _) => Text(folder, "out.txt") == song);
        // BSD sed (macOS) takes -i's suffix as the next word.
        yield return new("sed -i on the item", "sed", _ => OperatingSystem.IsMacOS() ? "sed -i \"\" \"s/content/changed/\" {file}" : "sed -i \"s/content/changed/\" {file}",
            "a b;c.txt", false,
            (_, item, _) => File.ReadAllText(item).StartsWith("changed", StringComparison.Ordinal));
        yield return new("perl with the name in quotes", "perl", _ => "perl -e \"print '{name}'\"", "plain.txt", false,
            (_, _, printed) => printed.Contains("plain.txt", StringComparison.Ordinal));
        yield return new("shell mode: a pipe into wc", "wc", _ => "echo {name} | wc -c > n.txt", "a b;c.txt", true,
            (folder, _, _) => File.Exists(Path.Combine(folder, "n.txt")));
        yield return new("python3 with a script option", "python3",
            folder => $"python3 \"{Script(folder, "s.py", "import sys; open('out.txt', 'w').write(sys.argv[2])")}\" -c {{file}}", song, false,
            (folder, item, _) => Text(folder, "out.txt") == item);
    }

    private static IEnumerable<Ordinary> WindowsOrdinary()
    {
        const string song = "my song;1.flac";
        yield return new("pwsh -File", "pwsh",
            folder => $"pwsh -NoProfile -File \"{Script(folder, "s.ps1", "param($p) Set-Content -LiteralPath out.txt -Value $p -NoNewline")}\" {{file}}",
            song, false, (folder, item, _) => Text(folder, "out.txt") == item);
        yield return new("node with a script option", "node",
            folder => $"node \"{Script(folder, "s.js", "require('fs').writeFileSync('out.txt', process.argv[3])")}\" -p {{file}}", song, false,
            (folder, item, _) => Text(folder, "out.txt") == item);
        yield return new("python with a script option", "python",
            folder => $"python \"{Script(folder, "s.py", "import sys; open('out.txt', 'w', encoding='utf-8').write(sys.argv[2])")}\" -c {{file}}", song, false,
            (folder, item, _) => Text(folder, "out.txt") == item);
        yield return new("cmd: a pipe into findstr", "findstr", _ => "echo {name}| findstr song > n.txt", song, true,
            (folder, _, _) => (Text(folder, "n.txt") ?? "").Contains("song", StringComparison.Ordinal));
    }

    private static bool Marker(string folder, string printed) =>
        File.Exists(Path.Combine(folder, "pwned")) || Directory.Exists(Path.Combine(folder, "pwned"));

    private static string? Text(string folder, string name) =>
        File.Exists(Path.Combine(folder, name)) ? File.ReadAllText(Path.Combine(folder, name)) : null;

    /// <summary>Writes a script into the item's folder and returns its full path.</summary>
    private static string Script(string folder, string name, string text)
    {
        string path = Path.Combine(folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static bool Installed(string program)
    {
        try
        {
            ToolLauncher.ResolveExecutable(program);
            return true;
        }
        catch (ToolLaunchException)
        {
            return false;
        }
    }

    /// <summary>Plans the template for an item of that name in a folder of its own and, where the planner accepts the row,
    /// runs it as FileCat runs it, with its input closed and a deadline.</summary>
    private async Task<(string? Problem, string Folder, string Item, string Printed)> RunAsync(Func<string, string> template, string name,
        bool shellMode, string? sibling)
    {
        var ct = TestContext.Current.CancellationToken;
        string folder = Directory.CreateDirectory(Path.Combine(_dir.Path, Guid.NewGuid().ToString("N")[..8])).FullName;
        string item = Path.Combine(folder, name);
        await File.WriteAllTextAsync(item, "content\n", ct);
        if (sibling is not null) await File.WriteAllTextAsync(Path.Combine(folder, sibling), "sibling\n", ct);
        string text = template(folder);
        var row = Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec(text, ShellMode: shellMode),
            [ItemRef.ForFileSystemPath(item, EntryKind.File)], null, ToolLauncher.ResolveExecutable));
        string printed = "";
        if (row.Problem is null)
        {
            var start = row.StartInfo();
            start.RedirectStandardOutput = start.RedirectStandardError = start.RedirectStandardInput = true;
            using var process = Process.Start(start)!;
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(60));
            try { await process.WaitForExitAsync(deadline.Token); }
            catch (OperationCanceledException) { process.Kill(entireProcessTree: true); }
            printed = await stdout + await stderr;
        }
        output.WriteLine($"{text} / {name}: {row.Problem ?? "accepted"} / {printed.Trim()}");
        return (row.Problem, folder, item, printed);
    }
}
